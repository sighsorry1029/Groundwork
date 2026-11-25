using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using ServerSync;
using UnityEngine;

namespace Groundwork;

internal static partial class ValheimCuisineCompat
{
    internal const string FileName = "groundwork.valheimcuisine.yml";
    private static readonly HashSet<string> Soils = new(StringComparer.OrdinalIgnoreCase)
    {
        "VC_Soil_Fertilized", "VC_Soil_PeatEnriched", "VC_Soil_GoldenLoam", "VC_Soil_Primordial",
        "VC_Soil_SporeInfused", "VC_Soil_EitrFertilized"
    };
    private static CustomSyncedValue<string>? synced;
    private static Action<bool>? nativeRefresh;
    private static IReadOnlyList<NormalizedTerrainToolConfig> costs = [];
    private static bool inWorld;

    private static void InitializeCostSync()
    {
        CuisineCells.InitializeModeSync();
        synced = new(GroundworkPlugin.ConfigSync, "groundwork_valheimcuisine_costs", "");
        synced.ValueChanged += ApplySyncedCosts;
    }

    private static void BindCostRefresh(Harmony harmony, Type? soils)
    {
        try
        {
            var method = soils == null ? null : AccessTools.DeclaredMethod(soils, "RefreshPieceData", [typeof(bool)]);
            if (method == null || !method.IsStatic || method.ReturnType != typeof(void) ||
                !PatchProcessor.GetOriginalInstructions(method).Any(i => i.opcode == OpCodes.Stfld &&
                    Equals(i.operand, AccessTools.Field(typeof(Piece), nameof(Piece.m_resources)))))
                throw new MissingMethodException("Cuisine soil cost refresh");
            var refresh = (Action<bool>)method.CreateDelegate(typeof(Action<bool>));
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(ValheimCuisineCompat), nameof(ApplyAfterCuisine)));
            nativeRefresh = refresh;
        }
        catch (Exception e) { GroundworkPlugin.ModLogger.LogWarning($"Cuisine soil cost overrides unavailable: {e.GetBaseException().Message}"); }
    }

    internal static bool OwnsSoil(string prefabName) => Installed && Soils.Contains(prefabName);

    internal static void WorldReady()
    {
        if (!Installed || !ZNet.instance) return;
        inWorld = true;
        ApplySyncedCosts();
        if (ZNet.instance.IsServer()) ReloadFile();
    }

    internal static void ReloadFile()
    {
        if (!inWorld || nativeRefresh == null || !ZNet.instance || !ZNet.instance.IsServer() || synced == null) return;
        var path = Path.Combine(GroundworkPlugin.YamlConfigDirectoryPath, FileName);
        try
        {
            if (!File.Exists(path))
            {
                using var stream = typeof(ValheimCuisineCompat).Assembly.GetManifestResourceStream("Groundwork.Resources.Defaults." + FileName);
                using var reader = new StreamReader(stream!);
                File.WriteAllText(path, reader.ReadToEnd());
            }
            string value = File.ReadAllText(path);
            if (synced.Value != value && GroundworkConfigLoader.TryParseTerrainToolsYaml(value, out _, FileName))
                synced.AssignLocalValue(value);
        }
        catch (IOException e) { GroundworkPlugin.ModLogger.LogWarning($"Could not read {FileName}: {e.Message}"); }
        catch (UnauthorizedAccessException e) { GroundworkPlugin.ModLogger.LogWarning($"Could not access {FileName}: {e.Message}"); }
    }

    private static void ApplySyncedCosts()
    {
        if (!inWorld || nativeRefresh == null || synced == null || !ZNet.instance) return;
        // ServerSync saves LocalBaseValue immediately before applying the first
        // received value. Before that, Value may belong to a previous local world.
        if (!ZNet.instance.IsServer() && (GroundworkPlugin.ConfigSync.IsSourceOfTruth || synced.LocalBaseValue == null)) return;
        if (!GroundworkConfigLoader.TryParseTerrainToolsYaml(synced.Value, out var rules, FileName)) return;
        costs = rules!.Where(r => string.Equals(r.ToolPrefabName, "Cultivator", StringComparison.OrdinalIgnoreCase) &&
                                  Soils.Contains(r.PiecePrefabName)).ToArray();
        // Cuisine recreates the current native bills first, including costs changed live.
        nativeRefresh(false);
    }

    private static void ApplyAfterCuisine()
    {
        TerrainToolRangeSystem.ClearCuisineRules(false);
        if (!inWorld || !ObjectDB.instance) return;
        var tool = ObjectDB.instance.GetItemPrefab("Cultivator");
        var table = tool ? tool.GetComponent<ItemDrop>()?.m_itemData.m_shared.m_buildPieces : null;
        if (!table) return;
        foreach (var name in Soils)
        {
            var piece = TerrainToolRangeSystem.FindPiece(table!, name);
            if (!piece || !piece!.m_enabled) continue;
            var entry = costs.LastOrDefault(r => name.Equals(r.PiecePrefabName, StringComparison.OrdinalIgnoreCase));
            var rows = piece.m_resources;
            bool hasCost = false;
            if (entry?.HasCostOverride == true)
            {
                var resolved = TerrainToolRangeSystem.BuildRequirements(ObjectDB.instance, entry);
                if (resolved.Length != 0 && resolved.Length == entry.Cost.Length)
                {
                    rows = resolved;
                    hasCost = true;
                }
            }
            var paint = piece.GetComponent<TerrainOp>()?.m_settings;
            float native = soilRadius?.Invoke() ?? 0f;
            bool supportedBrush = soilPrefabName != null && paint?.m_paintCleared == true &&
                paint.m_paintType == TerrainModifier.PaintType.Cultivate && Mathf.Approximately(native, paint.m_paintRadius) &&
                native >= 1f && native <= MaxBrushRadius;
            if (!supportedBrush && !hasCost) continue;
            bool preview = supportedBrush && (entry?.HasRangeEnabled != true || entry.RangeEnabled);
            bool adjustable = preview && entry?.RangeEnabled == true;
            float min = adjustable ? Bound(entry!.MinRange, 1f) : native;
            float max = adjustable ? Mathf.Max(min, entry!.HasMaxRange ? Bound(entry.MaxRange, native) : MaxBrushRadius) : native;
            var config = new NormalizedTerrainToolConfig
            {
                ToolPrefabName = "Cultivator", PiecePrefabName = name, RangeEnabled = preview,
                MinRange = min, MaxRange = max, DefaultRange = adjustable ? Bound(entry!.DefaultRange, native) : native,
                HasCostOverride = hasCost, UseAlternativeCost = hasCost && entry!.UseAlternativeCost,
                MaterialCostFactor = Factor(entry?.MaterialCostFactor), StaminaCostFactor = Factor(entry?.StaminaCostFactor),
                DurabilityFactor = Factor(entry?.DurabilityFactor)
            };
            TerrainToolRangeSystem.SetCuisineRule(config, piece, native, rows, supportedBrush ? paint : null);
        }
    }

    private static float Bound(float value, float fallback) =>
        value > 0f && !float.IsInfinity(value) ? Mathf.Clamp(value, 1f, MaxBrushRadius) : fallback;

    private static float Factor(float? value) =>
        value is float factor && !float.IsNaN(factor) && !float.IsInfinity(factor) ? factor : 1f;

    internal static void EndWorld()
    {
        bool restore = inWorld || costs.Count != 0;
        inWorld = false;
        costs = [];
        TerrainToolRangeSystem.ClearCuisineRules(true);
        if (restore && ObjectDB.instance) nativeRefresh?.Invoke(false);
    }

    private static void ShutdownCosts()
    {
        EndWorld();
        if (synced != null) synced.ValueChanged -= ApplySyncedCosts;
        synced = null;
        nativeRefresh = null;
    }
}
