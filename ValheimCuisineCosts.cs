using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using ServerSync;
using UnityEngine;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Groundwork;

internal static partial class ValheimCuisineCompat
{
    internal const string FileName = "groundwork.valheimcuisine.yml";
    private static readonly string[] Soils = [
        "VC_Soil_Fertilized", "VC_Soil_PeatEnriched", "VC_Soil_GoldenLoam", "VC_Soil_Primordial",
        "VC_Soil_SporeInfused", "VC_Soil_EitrFertilized"
    ];
    private delegate bool ParseCost(string spec, out Piece.Requirement[] rows, out string problem);
    private static ParseCost? nativeParse;
    private static readonly Dictionary<string, ConfigEntry<string>> CostSettings = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<ConfigEntry<string>, NormalizedTerrainToolConfig> Rules = new();
    private static readonly HashSet<ConfigEntry<string>> AppliedCosts = new();
    private static CustomSyncedValue<string>? synced;
    private static Action<bool>? nativeRefresh;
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
            if (soils == null) throw new MissingMemberException("CultivatorSoils");
            var method = AccessTools.DeclaredMethod(soils, "RefreshPieceData", [typeof(bool)]);
            var parse = AccessTools.DeclaredMethod(soils, "TryParseCost", [typeof(string),
                typeof(Piece.Requirement[]).MakeByRefType(), typeof(string).MakeByRefType()]);
            var lookup = AccessTools.DeclaredMethod(soils, "GetByPrefabName", [typeof(string)]);
            var cost = lookup == null ? null : AccessTools.DeclaredField(lookup.ReturnType, "Cost");
            if (method?.IsStatic != true || method.ReturnType != typeof(void) || parse?.IsStatic != true ||
                parse.ReturnType != typeof(bool) || lookup?.IsStatic != true || cost?.FieldType != typeof(ConfigEntry<string>))
                throw new MissingMethodException("Cuisine soil cost refresh");
            foreach (var name in Soils)
            {
                var soil = lookup.Invoke(null, [name]);
                if (soil == null || cost.GetValue(soil) is not ConfigEntry<string> setting)
                    throw new MissingMemberException("Cuisine cost setting for " + name);
                CostSettings.Add(name, setting);
            }
            var refresh = (Action<bool>)method.CreateDelegate(typeof(Action<bool>));
            nativeParse = (ParseCost)parse.CreateDelegate(typeof(ParseCost));
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(ValheimCuisineCompat), nameof(UseYamlCost)),
                postfix: new HarmonyMethod(typeof(ValheimCuisineCompat), nameof(ApplyAfterCuisine)));
            nativeRefresh = refresh;
        }
        catch (Exception e) { GroundworkPlugin.ModLogger.LogWarning($"Cuisine soil cost overrides unavailable: {e.GetBaseException().Message}"); }
    }

    // Replace only the bill supplied to Cuisine's own enable check and diagnostic.
    // The piece still follows Cuisine's Enabled setting and all its other conditions.
    private static IEnumerable<CodeInstruction> UseYamlCost(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        var parse = nativeParse!.Method;
        var costField = AccessTools.DeclaredField(AccessTools.DeclaredMethod(original.DeclaringType, "GetByPrefabName").ReturnType, "Cost");
        int i = code.FindIndex(op => op.Calls(parse));
        static bool Address(CodeInstruction op) => op.opcode == OpCodes.Ldloca || op.opcode == OpCodes.Ldloca_S;
        if (i < 4 || code.Skip(i + 1).Any(op => op.Calls(parse)) || !code[i - 4].LoadsField(costField) ||
            !code[i - 3].Calls(AccessTools.PropertyGetter(typeof(ConfigEntry<string>), "Value")) ||
            !Address(code[i - 2]) || !Address(code[i - 1]) ||
            !code.Any(op => op.StoresField(AccessTools.Field(typeof(Piece), nameof(Piece.m_resources)))))
            throw new MissingMethodException("Cuisine's soil recipe parsing call");
        code[i - 3].opcode = OpCodes.Nop;
        code[i - 3].operand = null;
        code[i].operand = AccessTools.DeclaredMethod(typeof(ValheimCuisineCompat), nameof(GetPieceCost));
        return code;
    }

    private static bool GetPieceCost(ConfigEntry<string> setting, out Piece.Requirement[] rows, out string problem)
    {
        if (inWorld && Rules.TryGetValue(setting, out var rule) && rule.HasCostOverride)
        {
            rows = TerrainToolRangeSystem.BuildRequirements(ObjectDB.instance, rule);
            if (rows.Length == rule.Cost.Length && (rows.Length > 0 || !rule.UseAlternativeCost))
            {
                AppliedCosts.Add(setting);
                problem = "";
                return true;
            }
        }
        AppliedCosts.Remove(setting);
        return nativeParse!(setting.Value, out rows, out problem);
    }

    internal static bool OwnsSoil(string prefabName) => Installed && Soils.Contains(prefabName, StringComparer.OrdinalIgnoreCase);

    internal static void WorldReady()
    {
        // A dedicated server can initialize its world scene before its item database.
        if (inWorld || nativeRefresh == null || !ZNet.instance || !ZNetScene.instance || !ObjectDB.instance ||
            !ObjectDB.instance.GetItemPrefab("Cultivator")) return;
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
                if (!ObjectDB.instance) return;
                WriteInitialFile(path);
            }
            string value = File.ReadAllText(path);
            if (synced.Value != value && GroundworkConfigLoader.TryParseTerrainToolsYaml(value, out _, FileName))
                synced.AssignLocalValue(value);
        }
        catch (IOException e) { GroundworkPlugin.ModLogger.LogWarning($"Could not read {FileName}: {e.Message}"); }
        catch (UnauthorizedAccessException e) { GroundworkPlugin.ModLogger.LogWarning($"Could not access {FileName}: {e.Message}"); }
    }

    private static void WriteInitialFile(string path)
    {
        var pieces = new YamlMappingNode();
        foreach (var name in Soils)
        {
            var piece = new YamlMappingNode();
            pieces.Add(name, piece);
            if (nativeParse!(CostSettings[name].Value, out var rows, out string problem))
            {
                var cost = new YamlMappingNode();
                var items = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows)
                {
                    string item = row.m_resItem.gameObject.name;
                    if (item == "or")
                    {
                        problem = "the item name 'or' is reserved in a YAML cost";
                        break;
                    }
                    if (!items.Add(item))
                    {
                        problem = $"duplicate cost item '{item}'";
                        break;
                    }
                    cost.Add(item, row.m_amount.ToString(CultureInfo.InvariantCulture));
                }
                if (cost.Children.Count == rows.Length) piece.Add("cost", cost);
            }
            if (!piece.Children.ContainsKey("cost"))
                GroundworkPlugin.ModLogger.LogWarning($"{FileName}: keeping Cuisine's live cost for {name}: {problem}");
            piece.Add("range", new YamlMappingNode("enabled", "true", "min", "1", "max", "8") { Style = MappingStyle.Flow });
        }
        using var header = new StreamReader(typeof(ValheimCuisineCompat).Assembly.GetManifestResourceStream("Groundwork.Resources.Defaults." + FileName)!);
        string temporary = path + "." + System.Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new StreamWriter(temporary))
            {
                writer.WriteLine(header.ReadToEnd().TrimEnd());
                new YamlStream(new YamlDocument(new YamlMappingNode { { "Cultivator", pieces } })).Save(writer, false);
            }
            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path)) { }
        }
        finally { File.Delete(temporary); }
    }

    private static void ApplySyncedCosts()
    {
        if (!inWorld || nativeRefresh == null || synced == null || !ZNet.instance) return;
        // ServerSync saves LocalBaseValue immediately before applying the first
        // received value. Before that, Value may belong to a previous local world.
        if (!ZNet.instance.IsServer() && (GroundworkPlugin.ConfigSync.IsSourceOfTruth || synced.LocalBaseValue == null)) return;
        if (!GroundworkConfigLoader.TryParseTerrainToolsYaml(synced.Value, out var rules, FileName)) return;
        Rules.Clear();
        foreach (var rule in rules!)
        {
            if (string.Equals(rule.ToolPrefabName, "Cultivator", StringComparison.OrdinalIgnoreCase) &&
                CostSettings.TryGetValue(rule.PiecePrefabName, out var setting))
                Rules[setting] = rule;
        }
        AppliedCosts.Clear();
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
            var setting = CostSettings[name];
            Rules.TryGetValue(setting, out var entry);
            bool hasCost = entry?.HasCostOverride == true && AppliedCosts.Contains(setting);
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
            TerrainToolRangeSystem.SetCuisineRule(config, piece, native, piece.m_resources, supportedBrush ? paint : null);
        }
    }

    private static float Bound(float value, float fallback) =>
        value > 0f && !float.IsInfinity(value) ? Mathf.Clamp(value, 1f, MaxBrushRadius) : fallback;

    private static float Factor(float? value) =>
        value is float factor && !float.IsNaN(factor) && !float.IsInfinity(factor) ? factor : 1f;

    internal static void EndWorld()
    {
        bool restore = inWorld || Rules.Count != 0;
        inWorld = false;
        Rules.Clear();
        AppliedCosts.Clear();
        TerrainToolRangeSystem.ClearCuisineRules(true);
        if (restore && ObjectDB.instance) nativeRefresh?.Invoke(false);
    }

    private static void ShutdownCosts()
    {
        EndWorld();
        if (synced != null) synced.ValueChanged -= ApplySyncedCosts;
        synced = null;
        nativeRefresh = null;
        nativeParse = null;
        CostSettings.Clear();
    }
}
