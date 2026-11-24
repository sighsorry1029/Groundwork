using System;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

// A piece always publishes a single ordinary building bill. The other rows are
// display/selection data and never reach ConsumeResources as additional costs.
internal sealed class TerrainAlternativeCost(Piece piece)
{
    internal sealed class Candidate(Piece.Requirement requirement)
    {
        internal readonly Piece.Requirement[] Bill = [requirement];
        internal readonly string Name = requirement.m_resItem.m_itemData.m_shared.m_name;
        internal int Stock, Needed;
    }

    internal Candidate[] Rows { get; private set; } = [];
    internal int Selected { get; private set; } = -1;
    internal int Revision { get; private set; }
    private Player? lastPlayer;
    private float nextQuote;
    private bool querying;
    private static TerrainAlternativeCost? placing;

    internal void SetPrices(Piece.Requirement[] rows)
    {
        Rows = Array.ConvertAll(rows, row => new Candidate(row) { Needed = row.m_amount });
        Selected = -1;
        Revision++;
        lastPlayer = null;
        Publish();
    }

    private void Publish() => piece.m_resources = Rows.Length == 0 ? Array.Empty<Piece.Requirement>() : Rows[Math.Max(0, Selected)].Bill;

    internal void Refresh(Player player, bool force = false)
    {
        if (!player || querying || placing == this || (!force && lastPlayer == player && Time.unscaledTime < nextQuote)) return;
        querying = true;
        try
        {
            int firstPayable = -1, firstBag = -1;
            var inventory = player.GetInventory();
            int earliest = int.MaxValue;
            for (int i = 0; i < Rows.Length; i++)
            {
                var row = Rows[i];
                int bag = 0, firstSlot = int.MaxValue;
                foreach (var item in inventory.GetAllItems())
                {
                    if (item.m_shared.m_name != row.Name || item.m_stack <= 0 || item.m_worldLevel < Game.m_worldLevel ||
                        TerrainCostProviders.Locked(item)) continue;
                    bag += item.m_stack;
                    firstSlot = Math.Min(firstSlot, item.m_gridPos.y * inventory.GetWidth() + item.m_gridPos.x);
                }
                bool payable = TerrainCostProviders.Quote(player, piece, row.Bill, bag, out int stock, out int needed);
                if (row.Stock != stock || row.Needed != needed) Revision++;
                row.Stock = stock;
                row.Needed = needed;
                if (row.Needed <= 0 || !payable) continue;
                if (firstPayable < 0) firstPayable = i;
                if (bag >= row.Needed && firstSlot < earliest)
                {
                    earliest = firstSlot;
                    firstBag = i;
                }
            }
            int selected = firstBag >= 0 ? firstBag : firstPayable;
            if (Selected != selected) Revision++;
            Selected = selected;
            Publish();
            lastPlayer = player;
            nextQuote = Time.unscaledTime + 0.2f;
        }
        finally { querying = false; }
    }

    internal static bool Free(Player player, Piece piece) =>
        player.NoCostCheat() || (ZoneSystem.instance && ZoneSystem.instance.GetGlobalKey(piece.FreeBuildKey()));

    // Keep the projected bill stable through the whole native placement, including
    // inventory notifications from a provider's debit and the final vanilla Consume call.
    [HarmonyPatch(typeof(Player), "UpdatePlacement")]
    private static class Placement
    {
        [HarmonyBefore("sighsorry.CraftFrom.Building")]
        private static void Prefix(Player __instance, out TerrainAlternativeCost? __state)
        {
            __state = placing;
            if (placing != null || __instance != Player.m_localPlayer || !__instance.GetBuildTool()) return;
            var cost = TerrainToolRangeSystem.AlternativesFor(__instance.GetSelectedPiece());
            if (cost == null) return;
            bool click = ZInput.GetButtonDown("Attack") || ZInput.GetButtonDown("JoyPlace");
            cost.Refresh(__instance, click);
            placing = cost;
        }

        private static void Finalizer(TerrainAlternativeCost? __state) => placing = __state;
    }

    [HarmonyPatch(typeof(Player), nameof(Player.HaveRequirements), typeof(Piece), typeof(Player.RequirementMode))]
    private static class Requirements
    {
        [HarmonyAfter("sighsorry.CraftFrom.Building")]
        [HarmonyBefore(PathOfValheimanCompatSystem.PluginGuid)]
        private static void Prefix(Player __instance, Piece piece, Player.RequirementMode mode, out Piece.Requirement[]? __state)
        {
            __state = null;
            var cost = TerrainToolRangeSystem.AlternativesFor(piece);
            if (cost == null || __instance != Player.m_localPlayer || cost.querying) return;
            if (mode == Player.RequirementMode.CanBuild)
            {
                cost.Refresh(__instance);
                return;
            }
            // Discovery uses learned materials; the "almost" check only needs one unit.
            // Preserve the original station/DLC checks and restore the actively selected bill.
            foreach (var row in cost.Rows)
            {
                bool matches = mode == Player.RequirementMode.IsKnown ? __instance.IsKnownMaterial(row.Name) :
                    __instance.GetInventory().HaveItem(row.Name);
                if (!matches) continue;
                __state = piece.m_resources;
                piece.m_resources = row.Bill;
                break;
            }
        }

        [HarmonyAfter(TerrainCostProviders.AzuGuid)]
        private static void Postfix(Player __instance, Piece piece, Player.RequirementMode mode, ref bool __result)
        {
            if (!__result || __instance != Player.m_localPlayer) return;
            var cost = TerrainToolRangeSystem.AlternativesFor(piece);
            if (cost == null || cost.querying) return;
            if (cost.Rows.Length == 0 || (mode == Player.RequirementMode.CanBuild && cost.Selected < 0 && !Free(__instance, piece)))
                __result = false;
        }

        [HarmonyAfter(PathOfValheimanCompatSystem.PluginGuid)]
        private static void Finalizer(Piece piece, Piece.Requirement[]? __state)
        {
            if (__state != null) piece.m_resources = __state;
        }
    }
}
