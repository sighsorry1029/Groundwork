using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;

namespace Groundwork;

// Quotes only. The provider's ordinary building path still validates access and owns payment.
internal static class TerrainCostProviders
{
    internal const string AzuGuid = "Azumatt.AzuCraftyBoxes";
    private delegate bool BuildingQuote(Player player, Piece piece, int index, out int available, out int needed, out bool affordable);
    private static BuildingQuote? craftFrom;
    private static Func<Player, ItemDrop, int>? azuStock;
    private static Func<Player, float>? reduction;
    private static Func<Piece.Requirement[], float, Piece.Requirement[]>? discounted;
    private static Func<ItemDrop.ItemData, bool>? lockedSlot;

    internal static void Initialize()
    {
        Clear();
        try
        {
            if (Chainloader.PluginInfos.TryGetValue(CraftFromCompatSystem.PluginGuid, out var cfc))
            {
                var api = cfc.Instance.GetType().Assembly.GetType("CraftFrom.API", true)!;
                craftFrom = Bind<BuildingQuote>(api, "TryGetBuildingRequirement");
            }
            else if (Chainloader.PluginInfos.TryGetValue(AzuGuid, out var azu))
            {
                var assembly = azu.Instance.GetType().Assembly;
                var containers = assembly.GetType("AzuCraftyBoxes.IContainers.IContainer", true)!;
                azuStock = (Func<Player, ItemDrop, int>)typeof(TerrainCostProviders)
                    .GetMethod(nameof(BindAzu), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(containers).Invoke(null, new object[] { assembly })!;
            }
        }
        catch (Exception ex) { Disable(ex); }
        if (Chainloader.PluginInfos.TryGetValue(PathOfValheimanCompatSystem.PluginGuid, out var pov))
        {
            var economy = pov.Instance.GetType().Assembly.GetType("PassiveTree.BuildingEconomy");
            if (economy == null) return;
            try
            {
                // CraftFrom excludes PoV's locked throwing slots from the backpack.
                if (craftFrom != null && pov.Instance.GetType().Assembly.GetType("PassiveTree.ThrownSlots") is { } slots)
                    lockedSlot = Bind<Func<ItemDrop.ItemData, bool>>(slots, "Locked");
                var have = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.HaveRequirements), [typeof(Piece), typeof(Player.RequirementMode)]);
                var hook = economy.GetNestedType("Have", BindingFlags.Public | BindingFlags.NonPublic);
                if (Harmony.GetPatchInfo(have)?.Prefixes.Any(p => p.owner == PathOfValheimanCompatSystem.PluginGuid &&
                    p.PatchMethod.DeclaringType == hook) != true) return;
                reduction = Bind<Func<Player, float>>(economy, "Reduction");
                discounted = Bind<Func<Piece.Requirement[], float, Piece.Requirement[]>>(economy, "Requirements");
            }
            catch (Exception ex) { GroundworkPlugin.ModLogger.LogWarning("Terrain alternative discounts unavailable: " + ex.GetBaseException().Message); }
        }
    }

    private static T Bind<T>(Type type, string method) where T : Delegate =>
        (T)Delegate.CreateDelegate(typeof(T), type.GetMethod(method, BindingFlags.Static | BindingFlags.Instance |
            BindingFlags.Public | BindingFlags.NonPublic) ?? throw new MissingMethodException(type.FullName, method));

    private static Func<Player, ItemDrop, int> BindAzu<T>(Assembly assembly) where T : class
    {
        var api = assembly.GetType("AzuCraftyBoxes.API", true)!;
        var nearby = (Func<Player, float, List<T>>)api.GetMethod("GetNearbyContainers")!.MakeGenericMethod(typeof(Player))
            .CreateDelegate(typeof(Func<Player, float, List<T>>));
        var range = (ConfigEntry<float>)assembly.GetType("AzuCraftyBoxes.AzuCraftyBoxesPlugin", true)!
            .GetField("mRange")!.GetValue(null)!;
        var prevent = Bind<Func<bool>>(assembly.GetType("AzuCraftyBoxes.Util.Functions.MiscFunctions", true)!, "ShouldPrevent");
        var takeable = Bind<Func<int, int>>(assembly.GetType("AzuCraftyBoxes.Util.Functions.Boxes", true)!, "CheckAndDecrement");
        var allowed = Bind<Func<string, string, bool>>(api, "CanItemBePulled");
        var name = Bind<Func<T, string>>(typeof(T), "GetPrefabName");
        var count = Bind<Func<T, string, int>>(typeof(T), "ItemCount");
        return (player, item) =>
        {
            if (prevent()) return 0;
            long total = 0;
            foreach (var box in nearby(player, range.Value))
                if (box != null && allowed(name(box), item.name))
                    total += Math.Max(0, takeable(count(box, item.m_itemData.m_shared.m_name)));
            return (int)Math.Min(int.MaxValue, total);
        };
    }

    // CraftFrom's building quote evaluates the effective bill (including any PoV discount)
    // by index. Present exactly one candidate for this synchronous read, then restore it.
    internal static bool Quote(Player player, Piece piece, Piece.Requirement[] bill, int bag, out int stock, out int needed)
    {
        stock = bag;
        needed = bill[0].m_amount;
        var previous = piece.m_resources;
        try
        {
            if (craftFrom != null)
            {
                piece.m_resources = bill;
                if (craftFrom(player, piece, 0, out int available, out int price, out bool affordable))
                {
                    stock = available;
                    needed = price;
                    return affordable;
                }
            }
            float fraction = reduction?.Invoke(player) ?? 0f;
            if (discounted != null && fraction > 0f)
                needed = discounted(bill, fraction)[0].GetAmount(0);
            if (azuStock != null)
            {
                stock = (int)Math.Min(int.MaxValue, (long)bag + azuStock(player, bill[0].m_resItem));
                // A piece-scoped bridge can further restrict Azu's pull permission.
                // Let its normal CanBuild check vet a candidate that needs chest stock.
                if (bag < needed && stock >= needed)
                {
                    piece.m_resources = bill;
                    if (!player.HaveRequirements(piece, Player.RequirementMode.CanBuild)) stock = bag;
                }
            }
        }
        catch (Exception ex) { Disable(ex); stock = bag; }
        finally { piece.m_resources = previous; }
        return stock >= needed;
    }

    private static void Disable(Exception error)
    {
        Clear();
        GroundworkPlugin.ModLogger.LogWarning("Using inventory-only quotes for terrain alternatives: " + error.GetBaseException().Message);
    }

    internal static bool Locked(ItemDrop.ItemData item) => lockedSlot?.Invoke(item) == true;

    internal static void Clear() { craftFrom = null; azuStock = null; reduction = null; discounted = null; lockedSlot = null; }
}
