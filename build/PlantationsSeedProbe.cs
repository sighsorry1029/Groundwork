using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace Groundwork.Tests;

internal static class PlantationsSeedProbe
{
    private delegate bool Lookup(string plant, out Func<bool> enabled);

    internal static void Run(Assembly mod, Action<bool, string> check)
    {
        const BindingFlags methods = BindingFlags.NonPublic | BindingFlags.Static;
        Type bridge = mod.GetType("Groundwork.PlantationsSeedCompat", true);
        var lookup = (Lookup)Delegate.CreateDelegate(typeof(Lookup), bridge.GetMethod("TryGetVanillaSetting", methods));
        var cost = (Func<string, string, string>)Delegate.CreateDelegate(typeof(Func<string, string, string>),
            bridge.GetMethod("PlantingSeed", methods));
        var shutdown = (Action)Delegate.CreateDelegate(typeof(Action), bridge.GetMethod("Shutdown", methods));
        var bind = (Action<Assembly>)Delegate.CreateDelegate(typeof(Action<Assembly>), bridge.GetMethod("Bind", methods));
        var dirty = mod.GetType("Groundwork.CultivationSystem", true).GetField("_seedProvidersChanged", methods);
        bool wasDirty = (bool)dirty.GetValue(null);
        const string plant = "LingonberryBush";
        const string ownSeed = "GW_TestLingonberrySeed";
        check(lookup(plant, out var absent) && absent == null && cost(plant, ownSeed) == ownSeed,
            "Standalone cultivation uses its own seed and has no Plantations drop provider");
        var unknown = bridge.GetField("_unknown", methods);
        unknown.SetValue(null, true);
        try
        {
            string template = (string)mod.GetType("Groundwork.CultivationSystem").GetMethod("DefaultTemplate", methods).Invoke(null, null);
            check(cost(plant, ownSeed) == null && template.Contains("- prefab: LingonberryBush") &&
                  !template.Contains("resources:"),
                "A missing seed provider withholds the runtime recipe without changing the server's species list");
        }
        finally { unknown.SetValue(null, false); }

        string directory = Path.GetDirectoryName(mod.Location);
        string path = Path.Combine(directory, "Plantations.dll");
        if (!File.Exists(path))
        {
            System.Console.WriteLine("Plantations DLL not supplied; actual seed handoff was not exercised.");
            return;
        }

        Assembly plantations = Assembly.LoadFrom(path);
        Type plugin = plantations.GetType("Plantations.PlantationsPlugin", true);
        AccessTools.Method(typeof(BepInEx.Paths), "SetExecutablePath").Invoke(null,
            new object[] { Path.Combine(directory, "probe.exe"), null, null, null });
        var config = new ConfigFile(Path.Combine(directory, "plantations-probe.cfg"), false) { SaveOnConfigSet = false };
        var settings = new Dictionary<string, ConfigEntry<bool>>();
        var originals = new Dictionary<FieldInfo, object>();
        const string prefix = "CE_";
        const string suffix = "_VanillaSeedDropEnabled";
        try
        {
            // The catalog retains delegates to Plantations' static ConfigEntry fields. Supply those
            // entries without running Awake (which would load assets and start Unity components).
            foreach (FieldInfo field in plugin.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!field.Name.StartsWith(prefix, StringComparison.Ordinal) ||
                    !field.Name.EndsWith(suffix, StringComparison.Ordinal) || field.FieldType != typeof(ConfigEntry<bool>))
                    continue;
                string species = field.Name.Substring(prefix.Length, field.Name.Length - prefix.Length - suffix.Length);
                ConfigEntry<bool> enabled = config.Bind(species, "Vanilla Seed Drop Enabled", true);
                settings.Add(species, enabled);
                originals.Add(field, field.GetValue(null));
                field.SetValue(null, enabled);
            }
            bind(plantations);
            check(lookup(plant, out var lingonberry) && lingonberry != null && lingonberry() &&
                  cost(plant, ownSeed) == "RD_seed_lingonberry",
                "Actual Plantations catalog supplies the active vanilla lingonberry drop and its matching recipe ingredient");
            check(!lookup("RD_LingonberryBush", out _) && !lookup("RD_LingonberryBush_seedling", out _),
                "Plantations-grown seedlings and adults are excluded independently of vanilla settings");
            check(lookup("Pickable_Fiddlehead", out var fern) && fern != null && fern(),
                "Actual Plantations catalog has an independent Fiddlehead provider");
            settings["RD_LingonberryBush"].Value = false;
            check(!lingonberry() && fern() && cost(plant, ownSeed) == ownSeed && (bool)dirty.GetValue(null),
                "A per-species settings change invalidates the planting cost and hands only lingonberry to Groundwork");
            check(!lookup("RD_LingonberryBush", out _) && !lookup("RD_LingonberryBush_seedling", out _),
                "Disabling Plantations vanilla drops never hands its planted adults or seedlings to Groundwork");
            settings["RD_LingonberryBush"].Value = true;
            check(lingonberry() && cost(plant, ownSeed) == "RD_seed_lingonberry",
                "Re-enabling Plantations vanilla drops returns the same provider immediately");
            check(lookup("ExampleCustomForage", out var custom) && custom == null &&
                  cost("ExampleCustomForage", ownSeed) == ownSeed,
                "Species outside the Plantations catalog can use configured Groundwork seeds");
        }
        finally
        {
            shutdown();
            dirty.SetValue(null, wasDirty);
            foreach (var field in originals)
                field.Key.SetValue(null, field.Value);
        }
        check(lookup(plant, out var afterShutdown) && afterShutdown == null &&
              cost(plant, ownSeed) == ownSeed,
            "Plantations handoff releases its live settings at shutdown");
    }
}
