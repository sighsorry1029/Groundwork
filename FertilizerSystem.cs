using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;
using YamlDotNet.Serialization;

namespace Groundwork;

internal static class FertilizerSystem
{
    internal const string FileName = "fertilizer.yml";
    internal const string DefaultYaml =
        "# Seconds of growth or regrowth advanced per item from the selected hotbar stack.\n" +
        "Pukeberries: 1000\n" +
        "RottenMeat: 500\n" +
        "# Optional FineDining items\n" +
        "FineDining_RottenProduce: 500\n" +
        "FineDining_RottenFood: 1000\n";
    private static readonly IDeserializer Parser = new DeserializerBuilder().WithDuplicateKeyChecking().Build();
    private static Dictionary<string, int> rules = new(StringComparer.Ordinal);
    internal static bool Enabled => GroundworkPlugin.Settings.Farming.EnableFertilizer?.Value == GroundworkPlugin.Toggle.On;

    private static readonly Action<Humanoid, GameObject> Animate = AccessTools.MethodDelegate<Action<Humanoid, GameObject>>(
        AccessTools.DeclaredMethod(typeof(Humanoid), "DoInteractAnimation", new[] { typeof(GameObject) }));
    private static readonly Action<Pickable> UpdateRespawn = AccessTools.MethodDelegate<Action<Pickable>>(
        AccessTools.DeclaredMethod(typeof(Pickable), "UpdateRespawn", Type.EmptyTypes));
    private static readonly AccessTools.FieldRef<Pickable, long> PickedTime = AccessTools.FieldRefAccess<Pickable, long>("m_pickedTime");
    private static readonly AccessTools.FieldRef<Plant, float> SpawnTime = AccessTools.FieldRefAccess<Plant, float>("m_spawnTime");
    private static bool applying;

    internal static void ClearRules() => rules.Clear();

    internal static bool TryApplyRules(string yaml)
    {
        try
        {
            var entries = Parser.Deserialize<Dictionary<string, int>>(yaml) ?? throw new InvalidDataException("Expected a mapping. Use {} for no fertilizers.");
            foreach (var entry in entries)
                if (string.IsNullOrWhiteSpace(entry.Key) || entry.Key != entry.Key.Trim() || entry.Value <= 0)
                    throw new InvalidDataException($"Expected an exact item prefab and positive whole seconds at '{entry.Key}'.");
            rules = entries;
            return true;
        }
        catch (Exception error)
        {
            GroundworkPlugin.ModLogger.LogWarning($"Invalid {FileName}. {error.GetBaseException().Message}");
            return false;
        }
    }

    internal static bool TryGetSeconds(ItemDrop.ItemData? item, out int seconds)
    {
        seconds = 0;
        if (!Enabled || item == null || rules.Count == 0) return false;
        var prefab = item.m_dropPrefab;
        if (!prefab && (!ObjectDB.instance || item.m_shared == null || !ObjectDB.instance.TryGetItemPrefab(item.m_shared, out prefab)))
            return false;
        return prefab && rules.TryGetValue(prefab.name, out seconds);
    }

    internal static Component? HoverTarget(Player player)
    {
        var hovered = player.GetHoverObject();
        if (!hovered) return null;
        var plant = hovered.GetComponentInParent<Plant>();
        if (plant) return plant;
        var pickable = hovered.GetComponentInParent<PickedPickableRespawnHoverProxy>()?.Target ?? hovered.GetComponentInParent<Pickable>();
        return FarmingSkillSystem.IsForagingTarget(pickable) || ScytheHarvestSystem.IsCultivatedPickable(pickable) ? pickable : null;
    }

    internal static bool CanReach(Player player, Component target) =>
        !player.IsDead() && !player.IsTeleporting() && !player.InCutscene() &&
        Vector3.Distance(player.transform.position, target.transform.position) <= player.m_maxInteractDistance &&
        PrivateArea.CheckAccess(target.transform.position, flash: false);

    private static bool TryGetRemaining(Component target, ZDO zdo, out float remaining, out bool waitingForPlant)
    {
        remaining = 0f;
        waitingForPlant = false;
        if (target is Plant plant)
        {
            if (plant.m_grownPrefabs == null || plant.m_grownPrefabs.Length == 0) return false;
            double age = GameAccess.TimeSincePlanted(plant);
            if (age < 10d || Time.time - SpawnTime(plant) <= 10f)
            {
                waitingForPlant = true;
                return false;
            }
            plant.UpdateHealth(age);
            return plant.GetStatus() == Plant.Status.Healthy && FarmingSkillSystem.TryGetPlantRemainingGrowthSeconds(plant, out remaining);
        }
        var forage = (Pickable)target;
        if (!FarmingSkillSystem.IsForagingTarget(forage) || !forage.GetPicked() || forage.GetEnabled != 1 ||
            SoilDepletion.NeedsCultivation(forage) ||
            !forage.IsInvoking("UpdateRespawn") ||
            !zdo.GetBool(ZDOVars.s_picked, forage.m_defaultPicked) || !zdo.GetBool(ZDOVars.s_enabled, true) ||
            // A custom spawn gate may mutate the cycle even when it rejects it
            // (Vine.CheckBerryBlocker calls SetPicked). It cannot be polled to price a use.
            forage.m_spawnCheck != null ||
            !FarmingSkillSystem.TryGetPickableRespawnTiming(forage, out var timing) || !timing.HasPickedTime)
            return false;
        remaining = timing.RemainingSeconds;
        return true;
    }

    internal static void Unavailable(Player player, bool waitingForPlant = false) => player.Message(MessageHud.MessageType.Center,
        waitingForPlant
            ? GroundworkLocalization.Text("groundwork_fertilizer_wait_for_plant", "Wait a moment for the plant's health check, then try fertilizing again.")
            : GroundworkLocalization.Text("groundwork_fertilizer_unavailable", "This target cannot be fertilized right now."));

    internal static bool UseHotbar(Player player, int index)
    {
        if (!Enabled || player != Player.m_localPlayer || index < 1 || index > 8) return true;
        var item = player.GetInventory().GetItemAt(index - 1, 0);
        if (!TryGetSeconds(item, out _)) return true;
        var target = HoverTarget(player);
        if (!target) return true;
        var view = target!.GetComponent<ZNetView>();
        if (applying || FertilizerOwnership.Waiting) return false;
        bool waitingForPlant = false;
        if (!view || !view.IsValid())
            Unavailable(player);
        else if (view.IsOwner())
            Apply(player, target, view, item, index);
        else if (CanReach(player, target) && TryGetRemaining(target, view.GetZDO(), out float remaining, out waitingForPlant) &&
            remaining > 0f && !float.IsInfinity(remaining))
            FertilizerOwnership.Request(player, target, view, item, index);
        else
            Unavailable(player, waitingForPlant);
        return false;
    }

    internal static void Apply(Player player, Component target, ZNetView view, ItemDrop.ItemData item, int index)
    {
        var bag = player.GetInventory();
        if (applying || !view.IsValid() || !view.IsOwner() || !ReferenceEquals(bag.GetItemAt(index - 1, 0), item) ||
            !TryGetSeconds(item, out int seconds) || item.m_stack <= 0 || !CanReach(player, target))
        {
            Unavailable(player);
            return;
        }

        applying = true;
        try
        {
            var state = view.GetZDO();
            if (!TryGetRemaining(target, state, out float remaining, out bool waitingForPlant) || !(remaining > 0f) || float.IsInfinity(remaining))
            {
                Unavailable(player, waitingForPlant);
                return;
            }
            int before = item.m_stack;
            int used = (int)Math.Min(before, Math.Ceiling((double)remaining / seconds));
            double credit = Math.Min(remaining, (double)seconds * used);
            bool finishes = credit >= remaining;
            var grant = FarmingSkillSystem.PrepareFertilizerCredit(target, state, credit, finishes);
            try
            {
                if (!bag.RemoveItem(item, used)) return;
            }
            catch (Exception error)
            {
                // Inventory.Changed invokes external listeners after the native deduction.
                if (used == before ? bag.ContainsItem(item) : item.m_stack != before - used) throw;
                GroundworkPlugin.ModLogger.LogWarning($"Fertilizer inventory listener failed after payment. {error.GetBaseException().Message}");
            }
            grant();
            if (item.m_cheated && !GameAccess.BypassCheatChecks) GameAccess.SetCheated(state, true);
            var position = target.transform.position;
            Animate(player, target.gameObject);
            if (target is Pickable forage)
            {
                // A newly elected owner can still have a zero private cache from before harvest.
                PickedTime(forage) = state.GetLong(ZDOVars.s_pickedTime);
                if (finishes) UpdateRespawn(forage);
            }
            else if (finishes && target is Plant plant && GameAccess.TimeSincePlanted(plant) > GameAccess.GrowTime(plant))
                plant.Grow();
            SpawnEffect("vfx_GuckSackHit", position);
            SpawnEffect("sfx_GuckSackHit", position);
        }
        finally { applying = false; }
    }

    private static void SpawnEffect(string name, Vector3 position)
    {
        var prefab = ZNetScene.instance.GetPrefab(name);
        if (prefab) UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity);
    }
}

[HarmonyPatch(typeof(Player), nameof(Player.UseHotbarItem), typeof(int))]
internal static class FertilizerHotbarPatch
{
    private static bool Prefix(Player __instance, int index) => FertilizerSystem.UseHotbar(__instance, index);
}

[HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip), typeof(ItemDrop.ItemData),
    typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool))]
internal static class FertilizerTooltipPatch
{
    private static void Postfix(ItemDrop.ItemData item, bool appending, ref string __result)
    {
        if (!appending && FertilizerSystem.TryGetSeconds(item, out int seconds))
            __result += "\n\n" + GroundworkLocalization.Format("groundwork_fertilizer_tooltip",
                "Fertilizer · {0} per item\nAim at a growing plant or regrowing forage and press this item's hotbar key. Uses only what is needed from this stack.",
                GroundworkLocalization.FormatDuration(seconds));
    }
}
