using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Groundwork;

internal static class ForageSeedRefund
{
    private static readonly int SeedKey = "Groundwork.Cultivation.PaidSeed".GetStableHashCode();
    private static readonly List<ZDOID> AwaitingPayment = [];
    private static Piece.Requirement[]? _cost;
    private static Player? _payer;

    internal static void TrackPlacement(Player player, Piece placed, ZDO state, Piece.Requirement[] cost)
    {
        if (!MassPlantingSystem.HasCultivationPlacement(placed.gameObject, out bool materialCommitted) ||
            cost.Length != 1 || cost[0].m_resItem == null || cost[0].m_amount != 1 ||
            player.NoCostCheat() || ZoneSystem.instance.GetGlobalKey(placed.FreeBuildKey())) return;

        if (materialCommitted)
        {
            // CraftFrom's exact-creation receipt already committed the bag or chest seed.
            state.Set(SeedKey, cost[0].m_resItem.name.GetStableHashCode());
            return;
        }
        // A batch charges its extra plants first. Player.Update then pays for the first plant.
        if (_payer != player || !ReferenceEquals(_cost, cost)) ClearPayments();
        _payer = player;
        _cost = cost;
        AwaitingPayment.Add(state.m_uid);
    }

    internal static void ClearPayments()
    {
        AwaitingPayment.Clear();
        _payer = null;
        _cost = null;
    }

    internal static void EndPlayerUpdate(Player player)
    {
        if (ReferenceEquals(player, _payer)) ClearPayments();
    }

    [HarmonyPatch(typeof(Player), nameof(Player.ConsumeResources))]
    private static class BagPayment
    {
        private static void Prefix(Player __instance, Piece.Requirement[] requirements, out int __state)
        {
            __state = ReferenceEquals(requirements, _cost) && __instance == _payer
                ? __instance.GetInventory().CountItems(requirements[0].m_resItem.m_itemData.m_shared.m_name) : -1;
        }

        // Inventory.Changed listeners can throw after removal. Count the actual payment on either exit.
        private static void Finalizer(Player __instance, Piece.Requirement[] requirements, int multiplier, int __state)
        {
            if (__state < 0 || !ReferenceEquals(requirements, _cost) || __instance != _payer) return;
            ItemDrop seed = requirements[0].m_resItem;
            int removed = __state - __instance.GetInventory().CountItems(seed.m_itemData.m_shared.m_name);
            int paid = Math.Min(Math.Min(removed, multiplier), AwaitingPayment.Count);
            for (int i = 0; i < paid; i++)
            {
                int last = AwaitingPayment.Count - 1;
                ZDO? state = ZDOMan.instance.GetZDO(AwaitingPayment[last]);
                if (state != null && state.IsOwner()) state.Set(SeedKey, seed.name.GetStableHashCode());
                AwaitingPayment.RemoveAt(last);
            }
            if (AwaitingPayment.Count == 0) ClearPayments();
        }
    }

    [HarmonyPatch(typeof(ZDOMan), "FlushClientObjects")]
    private static class SendRemovalOnLogout
    {
        private static readonly Action<ZDOMan> SendDestroyed = AccessTools.MethodDelegate<Action<ZDOMan>>(
            AccessTools.DeclaredMethod(typeof(ZDOMan), "SendDestroyed"));

        private static void Postfix(ZDOMan __instance, List<ZDOID> ___m_destroySendList, HashSet<ZDOID> ___m_clientChangeQueue)
        {
            // Shutdown clears the peer list immediately after this final state flush.
            foreach (ZDOID id in ___m_destroySendList)
                if (!___m_clientChangeQueue.Contains(id) && (__instance.GetZDO(id)?.GetInt(SeedKey) ?? 0) != 0)
                {
                    SendDestroyed(__instance);
                    return;
                }
        }
    }

    // SendDestroyed runs even on frames when vanilla skips ZDO replication. Keep a paid plant's
    // deletion behind its last state update on the same connection. Other deletions proceed normally.
    [HarmonyPatch(typeof(ZDOMan), "SendDestroyed")]
    private static class SendPlantBeforeRemoval
    {
        private static void Prefix(ZDOMan __instance, List<ZDOID> ___m_destroySendList,
            HashSet<ZDOID> ___m_clientChangeQueue, out List<ZDOID>? __state)
        {
            __state = null;
            if (___m_destroySendList.Count == 0 || ___m_clientChangeQueue.Count == 0 || ZNet.instance.IsServer()) return;
            for (int i = ___m_destroySendList.Count - 1; i >= 0; i--)
            {
                ZDOID id = ___m_destroySendList[i];
                if (!___m_clientChangeQueue.Contains(id) || (__instance.GetZDO(id)?.GetInt(SeedKey) ?? 0) == 0) continue;
                __instance.ForceSendZDO(id);
                (__state ??= []).Add(id);
                ___m_destroySendList.RemoveAt(i);
            }
        }

        private static void Finalizer(List<ZDOID> ___m_destroySendList, List<ZDOID>? __state)
        {
            if (__state != null) ___m_destroySendList.AddRange(__state);
        }
    }

    private readonly struct Refund(GameObject seed, Vector3 position, bool cheated)
    {
        internal readonly GameObject Seed = seed;
        internal readonly Vector3 Position = position;
        internal readonly bool Cheated = cheated;
    }

    // Both ordinary uprooting and lethal damage end here. Unloading an area leaves the ZDO alive.
    [HarmonyPatch(typeof(ZDOMan), "HandleDestroyedZDO")]
    private static class WorldRemoval
    {
        private static readonly Func<ZDO, bool> IsCheated = AccessTools.MethodDelegate<Func<ZDO, bool>>(
            AccessTools.DeclaredMethod(typeof(Player).Assembly.GetType("CheatUtils", true), "IsCheated", [typeof(ZDO)]));

        private static void Prefix(ZDOMan __instance, ZDOID uid, Dictionary<ZDOID, long> ___m_deadZDOs, out Refund __state)
        {
            __state = default;
            if (!ZNet.instance.IsServer() || PlantEverythingCompatSystem.IsActive ||
                GroundworkPlugin.Settings.Farming.ReturnForageSeed.Value != GroundworkPlugin.Toggle.On) return;
            ZDO? state = __instance.GetZDO(uid);
            int seedHash = state?.GetInt(SeedKey) ?? 0;
            if (seedHash == 0 || !state!.Persistent || state.GetLong(ZDOVars.s_creator) == 0L ||
                !state.GetBool(CultivationSystem.PlantedKey) || ___m_deadZDOs.ContainsKey(uid) ||
                ObjectDB.instance == null || ZNetScene.instance == null) return;
            try
            {
                GameObject? seed = CultivationSystem.ResolveRefundSeed(state.GetPrefab(), seedHash, ObjectDB.instance, ZNetScene.instance);
                if (seed != null)
                    __state = new Refund(seed, state.GetPosition() + Vector3.up * 0.3f, !GameAccess.BypassCheatChecks && IsCheated(state));
            }
            catch (Exception error)
            {
                GroundworkPlugin.ModLogger.LogWarning($"Could not resolve forage seed for {uid}: {error.GetBaseException().Message}");
            }
        }

        private static void Postfix(ZDOMan __instance, ZDOID uid, Refund __state)
        {
            if (__state.Seed == null || __instance.GetZDO(uid) != null) return;
            try
            {
                var drop = Object.Instantiate(__state.Seed, __state.Position, Quaternion.identity).GetComponent<ItemDrop>();
                ItemDrop.OnCreateNew(drop, __state.Cheated);
                drop.SetStack(1); // Saves the stack and cheat provenance to the new network item.
            }
            catch (Exception error)
            {
                // A spawn callback may already have created the item. Never retry the deletion.
                GroundworkPlugin.ModLogger.LogWarning($"Could not return forage seed for {uid}: {error.GetBaseException().Message}");
            }
        }
    }
}
