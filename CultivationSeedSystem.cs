using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

internal static class CultivationSeedSystem
{
    internal sealed class SeedRule(string item, float wildChance, float plantedChance)
    {
        internal readonly string Item = item;
        internal readonly float WildChance = wildChance;
        internal readonly float PlantedChance = plantedChance;

        internal string ChancePair => FormattableString.Invariant($"{WildChance:R}, {PlantedChance:R}");

        internal static SeedRule Parse(string plant, string item, string pair)
        {
            string[] values = pair.Split(',');
            if (values.Length != 2 || !TryChance(values[0], out float wild) || !TryChance(values[1], out float planted))
                throw new InvalidDataException($"Cultivation '{plant}': seedDropChance requires two probabilities from 0 to 1 in wild, planted order.");
            return new SeedRule(item, wild, planted);
        }

        private static bool TryChance(string text, out float chance) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out chance) && chance >= 0f && chance <= 1f;
    }

    private sealed class Drop(Pickable source, SeedRule rule, GameObject item, Func<bool>? plantationsDrops)
    {
        internal readonly Pickable Source = source;
        internal readonly string PlantName = source.name;
        internal readonly SeedRule Rule = rule;
        internal readonly GameObject Item = item;
        internal readonly int ItemHash = item.name.GetStableHashCode();

        internal bool AvailableFor(Pickable target) => Item != null && plantationsDrops?.Invoke() != true &&
            (target.m_itemPrefab == null || !string.Equals(target.m_itemPrefab.name, "RoyalJelly", StringComparison.OrdinalIgnoreCase));
    }

    private static readonly Dictionary<int, Drop> ByPlant = new();
    // Use the game's normal networked spawn, stack initialization and drop position.
    private static readonly Action<Pickable, GameObject, int, int>? DropItem = FindDropMethod();

    private static Action<Pickable, GameObject, int, int>? FindDropMethod()
    {
        try
        {
            var method = AccessTools.DeclaredMethod(typeof(Pickable), "Drop", [typeof(GameObject), typeof(int), typeof(int)]);
            if (method?.ReturnType == typeof(void) && !method.IsStatic)
                return AccessTools.MethodDelegate<Action<Pickable, GameObject, int, int>>(method);
        }
        catch (Exception)
        {
            // Registration reports the unavailable contract once the plugin has finished binding.
        }
        return null;
    }

    internal static void ClearRules() => ByPlant.Clear();

    internal static bool IsRoyalJelly(string plant, string? produce) =>
        string.Equals(produce, "RoyalJelly", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(plant, "Pickable_RoyalJelly", StringComparison.OrdinalIgnoreCase) ||
        plant.StartsWith("Pickable_RoyalJelly_", StringComparison.OrdinalIgnoreCase);

    internal static void Register(CultivationSystem.Entry entry, GameObject? plant, ObjectDB db, ZNetScene scene)
    {
        SeedRule rule = entry.SeedDrop!;
        if (DropItem == null)
        {
            GroundworkPlugin.ModLogger.LogWarning($"Skipping seed drop for {entry.Prefab}: Pickable.Drop is unavailable.");
            return;
        }
        Pickable? pickable = plant != null ? plant.GetComponent<Pickable>() : null;
        if (plant == null || pickable == null ||
            IsRoyalJelly(plant.name, pickable.m_itemPrefab != null ? pickable.m_itemPrefab.name : null) || plant.GetComponent<Plant>() != null ||
            plant.GetComponent<ZNetView>() == null || plant.GetComponent<WearNTear>() != null ||
            plant.GetComponent<Character>() != null || !FarmingSkillSystem.TryGetPickableRespawnTiming(pickable, out _) ||
            pickable.m_respawnTimeMinutes <= 0f ||
            !PlantationsSeedCompat.TryGetVanillaSetting(plant.name, out var plantationsDrops)) return;

        GameObject? item = GroundworkSeedItems.Resolve(rule.Item, db, scene);
        if (item == null || item.name != rule.Item || scene.GetPrefab(rule.Item) != item ||
            item.GetComponent<ZNetView>() == null || item.GetComponent<ItemDrop>() == null || item.GetComponent<Rigidbody>() == null)
        {
            GroundworkPlugin.ModLogger.LogWarning($"Skipping seed drop for {entry.Prefab}: '{rule.Item}' is not a registered networked item.");
            return;
        }
        ByPlant[plant.name.GetStableHashCode()] = new Drop(pickable, rule, item, plantationsDrops);
    }

    private static bool HasActiveRules => ByPlant.Count != 0 && GrowthOverrideSystem.UsesCultivationYaml &&
        (!PathOfValheimanCompatSystem.IsPresent || PathOfValheimanCompatSystem.CanCoordinateSeedDrops);

    private static bool TryGet(Pickable target, out Drop drop)
    {
        drop = null!;
        if (target == null || !HasActiveRules) return false;
        ZNetView? view = GameAccess.PickableView(target);
        return view != null && view.IsValid() && ByPlant.TryGetValue(view.GetZDO().GetPrefab(), out drop) &&
               drop.AvailableFor(target);
    }

    internal static void CollectHarvestSeeds(Action<string, string, float, float, float, bool> collect)
    {
        if (!HasActiveRules) return;
        bool cuttings = PathOfValheimanCompatSystem.RequiresCuttings;
        if (PathOfValheimanCompatSystem.IsPresent && !PathOfValheimanCompatSystem.CuttingsRewardAvailable()) return;
        float multiplier = GroundworkPlugin.Settings.Farming.SeedChanceMultiplier.Value;
        foreach (Drop drop in ByPlant.Values)
        {
            var rule = drop.Rule;
            if ((rule.WildChance > 0f || rule.PlantedChance > 0f) && drop.Source && drop.AvailableFor(drop.Source))
                collect(drop.PlantName, rule.Item, rule.WildChance, rule.PlantedChance, multiplier, cuttings);
        }
    }

    internal static bool ClaimsPickable(Pickable target) => TryGet(target, out _);

    // Bind the requested seed to this harvest. A config reload cannot change the item in flight.
    internal static int RequestedSeed(ZNetView view)
    {
        if (ByPlant.Count == 0 || !ByPlant.ContainsKey(view.GetZDO().GetPrefab())) return 0;
        if (!TryGet(view.GetComponent<Pickable>(), out Drop drop)) return 0;
        return !PathOfValheimanCompatSystem.IsPresent || PathOfValheimanCompatSystem.LocalCuttingsUnlocked
            ? drop.ItemHash : 0;
    }

    internal static float Chance(float baseChance, float level, float maxMultiplier) =>
        Mathf.Clamp01(baseChance * Mathf.Lerp(1f, maxMultiplier, level / 100f));

    internal static void OnHarvest(Pickable target, int requestedSeed, bool fromCuttings, float level)
    {
        if (requestedSeed == 0 || fromCuttings != PathOfValheimanCompatSystem.RequiresCuttings ||
            (PathOfValheimanCompatSystem.IsPresent && !PathOfValheimanCompatSystem.CuttingsRewardAvailable()) ||
            !TryGet(target, out Drop drop) || drop.ItemHash != requestedSeed) return;
        float baseChance = CultivationSystem.IsPlantedPickable(target) ? drop.Rule.PlantedChance : drop.Rule.WildChance;
        float chance = Chance(baseChance, level, GroundworkPlugin.Settings.Farming.SeedChanceMultiplier.Value);
        if (!(chance > 0f) || (chance < 1f && UnityEngine.Random.value >= chance)) return;
        try
        {
            DropItem!(target, drop.Item, target.m_amount + 1, 1);
        }
        catch (Exception ex)
        {
            // Vanilla may have already created the networked item. Never retry this request.
            GroundworkPlugin.ModLogger.LogWarning($"Seed drop '{drop.Rule.Item}' failed: {ex.GetBaseException().Message}");
        }
    }
}
