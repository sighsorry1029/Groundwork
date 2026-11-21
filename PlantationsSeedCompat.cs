using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace Groundwork;

// Plantations owns its seedlings and adult plants. On shared vanilla prefabs its server-synced
// per-species setting decides who provides seeds. Read the same live delegate as its harvest hook.
internal static class PlantationsSeedCompat
{
    internal const string PluginGuid = "radamanto.Plantations";
    private static Action<string>? _warn;
    private sealed class Species(string seed, Func<bool> enabled)
    {
        internal readonly string Seed = seed;
        private bool _unavailable;

        internal bool Enabled()
        {
            if (_unavailable) return true;
            try { return enabled(); }
            catch (Exception ex)
            {
                _unavailable = true;
                _warn?.Invoke($"Plantations setting for {Seed} became unavailable. Keeping its seed drops: {ex.GetBaseException().Message}");
                return true;
            }
        }
    }
    private static readonly Dictionary<string, Species> Vanilla = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Exclusive = new(StringComparer.OrdinalIgnoreCase);
    private static bool _unknown;

    internal static void Initialize()
    {
        if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var plugin)) return;
        _warn = GroundworkPlugin.ModLogger.LogWarning;
        try { Bind(plugin.Instance.GetType().Assembly); }
        catch (Exception ex)
        {
            Shutdown();
            _unknown = true;
            GroundworkPlugin.ModLogger.LogWarning($"Plantations seed settings unavailable. Groundwork yields seed drops: {ex.GetBaseException().Message}");
        }
    }

    internal static void Bind(Assembly assembly)
    {
        Type catalog = assembly.GetType("Plantations.PlantDefinitions", true)!;
        Type definition = assembly.GetType("Plantations.PlantDefinition", true)!;
        FieldInfo Field(string name, Type type)
        {
            var field = AccessTools.DeclaredField(definition, name);
            return field != null && field.FieldType == type && !field.IsStatic ? field :
                throw new MissingFieldException(definition.FullName, name);
        }
        var enabled = Field("VanillaSeedDropEnabled", typeof(Func<bool>));
        var source = Field("VanillaPickable", typeof(string));
        var seed = Field("SeedPrefab", typeof(string));
        var adult = Field("PiecePrefab", typeof(string));
        var seedling = Field("SeedlingPrefab", typeof(string));
        var all = AccessTools.DeclaredField(catalog, "All");
        if (all?.FieldType != definition.MakeArrayType() || !all.IsStatic || all.GetValue(null) is not Array entries || entries.Length == 0)
            throw new MissingFieldException(catalog.FullName, "All");
        foreach (object entry in entries)
        {
            var setting = (Func<bool>)enabled.GetValue(entry);
            _ = setting(); // Settings must already be bound by the optional dependency.
            Vanilla.Add((string)source.GetValue(entry), new Species((string)seed.GetValue(entry), setting));
            Exclusive.Add((string)adult.GetValue(entry));
            Exclusive.Add((string)seedling.GetValue(entry));
        }
    }

    internal static bool TryGetVanillaSetting(string plant, out Func<bool>? enabled)
    {
        enabled = Vanilla.TryGetValue(plant, out var species) ? species.Enabled : null;
        return !_unknown && !Exclusive.Contains(plant);
    }

    // Only used when generating a new file. Its explicit resource rows remain administrator-owned.
    internal static string DefaultSeedCost(string plant, string groundworkSeed)
    {
        if (_unknown) return "";
        string seed = groundworkSeed;
        if (Vanilla.TryGetValue(plant, out var species) && species.Enabled()) seed = species.Seed;
        else if (PathOfValheimanCompatSystem.IsPresent && !PathOfValheimanCompatSystem.CanCoordinateSeedDrops) return "";
        return $"    - {seed}, 1\n";
    }

    internal static void Shutdown()
    {
        Vanilla.Clear();
        Exclusive.Clear();
        _unknown = false;
        _warn = null;
    }
}
