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
    private static readonly Dictionary<Piece, TerrainAlternativeCost> Alternatives = new();
    private static CustomSyncedValue<string>? synced;
    private static Action<bool>? nativeRefresh;
    private static IReadOnlyList<NormalizedTerrainToolConfig> costs = [];
    private static bool inWorld;

    private static void InitializeCostSync()
    {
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
    internal static TerrainAlternativeCost? GetAlternatives(Piece piece) =>
        Alternatives.TryGetValue(piece, out var cost) ? cost : null;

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
        bool hadCosts = costs.Count != 0;
        costs = rules!.Where(r => string.Equals(r.ToolPrefabName, "Cultivator", StringComparison.OrdinalIgnoreCase) &&
                                  Soils.Contains(r.PiecePrefabName) && r.HasCostOverride).ToArray();
        // Cuisine recreates the current native bills first, including costs changed live.
        if (hadCosts || costs.Count != 0) nativeRefresh(false);
    }

    private static void ApplyAfterCuisine()
    {
        Alternatives.Clear();
        if (!inWorld || costs.Count == 0 || !ObjectDB.instance) return;
        var tool = ObjectDB.instance.GetItemPrefab("Cultivator");
        var table = tool ? tool.GetComponent<ItemDrop>()?.m_itemData.m_shared.m_buildPieces : null;
        if (!table) return;
        foreach (var config in costs)
        {
            var piece = TerrainToolRangeSystem.FindPiece(table!, config.PiecePrefabName);
            if (!piece || !piece!.m_enabled) continue;
            var rows = TerrainToolRangeSystem.BuildRequirements(ObjectDB.instance, config);
            // A typo or a missing optional item must not make a soil free or cheaper.
            if (rows.Length == 0 || rows.Length != config.Cost.Length) continue;
            if (config.UseAlternativeCost)
            {
                var cost = new TerrainAlternativeCost(piece);
                cost.SetPrices(rows);
                Alternatives[piece] = cost;
            }
            else piece.m_resources = rows;
        }
    }

    internal static void EndWorld()
    {
        inWorld = false;
        bool restore = costs.Count != 0;
        costs = [];
        Alternatives.Clear();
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
