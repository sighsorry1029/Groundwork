using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

// CFC owns source selection, chest authority and material payment. Groundwork owns
// the planting effect and reports each created crop before any later callbacks run.
internal static class CraftFromCompatSystem
{
    internal const string PluginGuid = "sighsorry.CraftFrom";
    private delegate int CountMaterials(Player player, string[] names, int[] amounts, int maximum,
        Func<ItemDrop.ItemData, bool> inventoryFilter);
    private delegate IDisposable RequestMaterials(Player player, string[] names, int[] amounts, int maximum,
        Func<ItemDrop.ItemData, bool> inventoryFilter, Func<bool> validate, Action<int, Action> apply,
        Action<int> rollback, Action<int, string> completed);
    private static CountMaterials? _count;
    private static RequestMaterials? _request;
    private static Func<int>? _contract;
    private static Func<bool>? _currentCheated;
    private static Harmony? _harmony;
    private static readonly Func<ItemDrop.ItemData, bool> IncludeInventoryItem = _ => true;
    private static readonly MethodInfo Requirements = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.HaveRequirements),
        new[] { typeof(Piece), typeof(Player.RequirementMode) });
    private static readonly MethodInfo PlacePiece = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.PlacePiece));
    private static readonly MethodInfo InventoryChanged = AccessTools.DeclaredMethod(typeof(Player), "OnInventoryChanged", Type.EmptyTypes);
    private static readonly MethodInfo SetupGhost = AccessTools.DeclaredMethod(typeof(Player), "SetupPlacementGhost", Type.EmptyTypes);
    [ThreadStatic] private static Player? _inventoryChangePlayer;
    private static readonly MethodInfo InventoryCount = AccessTools.DeclaredMethod(typeof(Inventory), nameof(Inventory.CountItems),
        new[] { typeof(string), typeof(int), typeof(bool) });

    internal static bool IsActive => _count != null && _request != null && _contract != null && _currentCheated != null;
    internal static bool CurrentMaterialCheated => _currentCheated?.Invoke() == true;

    internal static void Initialize(Harmony harmony)
    {
        if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var plugin)) return;
        try
        {
            Bind(plugin.Instance.GetType().Assembly.GetType("CraftFrom.API", true)!);
            _harmony = harmony;
            harmony.Patch(Requirements, transpiler: new HarmonyMethod(typeof(CraftFromCompatSystem), nameof(RequirementsTranspiler)));
            harmony.Patch(PlacePiece, transpiler: new HarmonyMethod(typeof(CraftFromCompatSystem), nameof(PlacePieceTranspiler)));
            harmony.Patch(InventoryChanged, prefix: new HarmonyMethod(typeof(CraftFromCompatSystem), nameof(BeginInventoryChange)),
                finalizer: new HarmonyMethod(typeof(CraftFromCompatSystem), nameof(EndInventoryChange)));
            harmony.Patch(SetupGhost, prefix: new HarmonyMethod(typeof(CraftFromCompatSystem), nameof(AllowGhostSetup)));
            GroundworkPlugin.ModLogger.LogInfo("CraftFrom material contract 1 active for Groundwork planting.");
        }
        catch (Exception exception)
        {
            Shutdown();
            GroundworkPlugin.ModLogger.LogWarning("CraftFrom planting integration unavailable: " + exception.GetBaseException().Message);
        }
    }

    // Signature and semantic contract version are the compatibility boundary;
    // unrelated mod version, MVID and whole-file hash changes do not disable it.
    internal static void Bind(Type api)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
        MethodInfo Find(string name, Type result, params Type[] args)
        {
            MethodInfo? method = api.GetMethod(name, flags, null, args, null);
            if (method == null || method.ReturnType != result) throw new MissingMethodException(api.FullName, name);
            return method;
        }
        MethodInfo? getter = api.GetProperty("MaterialContractVersion", flags)?.GetGetMethod();
        if (getter == null || getter.ReturnType != typeof(int) || getter.GetParameters().Length != 0)
            throw new MissingMethodException(api.FullName, "MaterialContractVersion");
        var contract = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), getter);
        if (contract() != 1) throw new NotSupportedException("Unsupported material transaction contract.");
        var count = (CountMaterials)Delegate.CreateDelegate(typeof(CountMaterials), Find("GetAvailableMaterialUnits", typeof(int),
            typeof(Player), typeof(string[]), typeof(int[]), typeof(int), typeof(Func<ItemDrop.ItemData, bool>)));
        var request = (RequestMaterials)Delegate.CreateDelegate(typeof(RequestMaterials), Find("RequestMaterialUse", typeof(IDisposable),
            typeof(Player), typeof(string[]), typeof(int[]), typeof(int), typeof(Func<ItemDrop.ItemData, bool>),
            typeof(Func<bool>), typeof(Action<int, Action>), typeof(Action<int>), typeof(Action<int, string>)));
        var currentCheated = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), Find("GetCurrentMaterialCheated", typeof(bool)));
        _contract = contract;
        _count = count;
        _request = request;
        _currentCheated = currentCheated;
    }

    internal static bool ValidateContract()
    {
        if (!IsActive) return false;
        try { return _contract!() == 1; }
        catch { return false; }
    }

    // Paying from the player's bag rebuilds the piece list and, in vanilla, also
    // rerolls the placement ghost. Only defer that cosmetic part of the notification.
    private static void BeginInventoryChange(Player __instance, out Player? __state)
    {
        __state = _inventoryChangePlayer;
        _inventoryChangePlayer = __instance;
    }

    private static void EndInventoryChange(Player? __state) => _inventoryChangePlayer = __state;

    private static bool AllowGhostSetup(Player __instance) =>
        !ReferenceEquals(__instance, _inventoryChangePlayer) || !MassPlantingSystem.DeferInventoryPreview(__instance);

    internal static void RefreshPlacementGhost(Player player)
    {
        // Vanilla temporarily disables network and terrain initialization while it
        // clones the selected prefab. Another mod's callback can throw during cloning.
        bool networkDisabled = ZNetView.m_forceDisableInit;
        bool terrainDisabled = TerrainOp.m_forceDisableTerrainOps;
        var previousGhost = GameAccess.PlacementGhost(player);
        var modifier = player.GetSelectedPiece().GetComponentInChildren<TerrainModifier>();
        bool modifierEnabled = modifier && modifier.enabled;
        try { SetupGhost.Invoke(player, null); }
        catch (Exception error)
        {
            var partialGhost = GameAccess.PlacementGhost(player);
            if (partialGhost && !ReferenceEquals(partialGhost, previousGhost))
            {
                UnityEngine.Object.Destroy(partialGhost);
                GameAccess.PlacementGhost(player) = null!;
            }
            GroundworkPlugin.ModLogger.LogWarning("Could not refresh planting preview: " + error.GetBaseException().Message);
        }
        finally
        {
            ZNetView.m_forceDisableInit = networkDisabled;
            TerrainOp.m_forceDisableTerrainOps = terrainDisabled;
            if (modifier) modifier.enabled = modifierEnabled;
        }
    }

    internal static void ExecutePlacement(Action place, Func<bool> created, Action commit)
    {
        bool committed = false;
        bool attempted = false;
        void Confirm()
        {
            if (attempted || !created()) return;
            attempted = true;
            commit();
            committed = true;
        }
        try
        {
            place();
            Confirm();
            if (!committed) throw new InvalidOperationException("The planting call returned without a verified created crop.");
        }
        catch
        {
            Confirm();
            throw;
        }
    }

    internal static bool TryCosts(Piece piece, out string[] names, out int[] amounts)
    {
        var costs = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Piece.Requirement requirement in piece.m_resources)
        {
            if (requirement == null || requirement.m_resItem == null || requirement.m_amount <= 0) continue;
            string name = Utils.GetPrefabName(requirement.m_resItem.gameObject);
            if (string.IsNullOrEmpty(name)) { names = Array.Empty<string>(); amounts = Array.Empty<int>(); return false; }
            costs.TryGetValue(name, out int amount);
            costs[name] = checked(amount + requirement.m_amount);
        }
        names = costs.Keys.ToArray();
        amounts = costs.Values.ToArray();
        return names.Length != 0;
    }

    internal static int Available(Player player, Piece piece, int maximum)
    {
        if (!ValidateContract() || !TryCosts(piece, out string[] names, out int[] amounts)) return 0;
        return Math.Max(0, Math.Min(maximum, _count!(player, names, amounts, maximum, IncludeInventoryItem)));
    }

    internal static IDisposable Request(Player player, Piece piece, int maximum, Func<bool> validate,
        Action<int, Action> apply, Action<int> rollback, Action<int, string> completed)
    {
        if (!ValidateContract() || !TryCosts(piece, out string[] names, out int[] amounts))
            throw new InvalidOperationException("Material contract or planting requirements changed.");
        bool Installed(IEnumerable<Patch>? patches, string name)
        {
            var method = AccessTools.DeclaredMethod(typeof(CraftFromCompatSystem), name);
            return patches?.Any(patch => patch.PatchMethod == method) == true;
        }
        var inventoryHooks = Harmony.GetPatchInfo(InventoryChanged);
        if (!Installed(Harmony.GetPatchInfo(Requirements)?.Transpilers, nameof(RequirementsTranspiler)) ||
            !Installed(Harmony.GetPatchInfo(PlacePiece)?.Transpilers, nameof(PlacePieceTranspiler)) ||
            !Installed(inventoryHooks?.Prefixes, nameof(BeginInventoryChange)) ||
            !Installed(inventoryHooks?.Finalizers, nameof(EndInventoryChange)) ||
            !Installed(Harmony.GetPatchInfo(SetupGhost)?.Prefixes, nameof(AllowGhostSetup)))
        {
            Shutdown();
            throw new InvalidOperationException("The required planting integration patches are no longer installed.");
        }
        return _request!(player, names, amounts, maximum, IncludeInventoryItem, validate, apply, rollback, completed);
    }

    private static int CountForPlanting(Inventory inventory, string name, int quality, bool matchWorldLevel, Player player, Piece piece)
    {
        if (!MassPlantingSystem.UsesSharedMaterials(player, piece)) return inventory.CountItems(name, quality, matchWorldLevel);
        // The original station, DLC, discovery, and mode checks still run. This
        // replaces only the CanBuild material count for the intercepted operation.
        try { return Available(player, piece, 1) > 0 ? int.MaxValue : 0; }
        catch (Exception exception)
        {
            GroundworkPlugin.ModLogger.LogWarning("Shared planting availability failed: " + exception.GetBaseException().Message);
            return 0;
        }
    }

    private static IEnumerable<CodeInstruction> RequirementsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        if (code.Count(instruction => instruction.Calls(InventoryCount)) != 1)
            throw new NotSupportedException("Player.HaveRequirements material count contract changed.");
        foreach (CodeInstruction instruction in code)
        {
            if (!instruction.Calls(InventoryCount)) { yield return instruction; continue; }
            yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(CraftFromCompatSystem), nameof(CountForPlanting)));
        }
    }

    private static IEnumerable<CodeInstruction> PlacePieceTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        bool IsCreation(CodeInstruction instruction) => instruction.operand is MethodInfo method &&
            method.DeclaringType == typeof(UnityEngine.Object) && method.Name == nameof(UnityEngine.Object.Instantiate) &&
            method.IsGenericMethod && method.GetGenericArguments().SequenceEqual(new[] { typeof(GameObject) }) &&
            method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { typeof(GameObject), typeof(Vector3), typeof(Quaternion) });
        if (code.Count(IsCreation) != 1) throw new NotSupportedException("Player.PlacePiece creation contract changed.");
        foreach (CodeInstruction instruction in code)
        {
            yield return instruction;
            if (IsCreation(instruction))
                yield return new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(MassPlantingSystem), nameof(MassPlantingSystem.RecordMaterialPlacement)));
        }
    }

    internal static void Shutdown()
    {
        _count = null;
        _request = null;
        _contract = null;
        _currentCheated = null;
        if (_harmony != null)
        {
            _harmony.Unpatch(Requirements, AccessTools.DeclaredMethod(typeof(CraftFromCompatSystem), nameof(RequirementsTranspiler)));
            _harmony.Unpatch(PlacePiece, AccessTools.DeclaredMethod(typeof(CraftFromCompatSystem), nameof(PlacePieceTranspiler)));
            if (InventoryChanged != null)
            {
                _harmony.Unpatch(InventoryChanged, AccessTools.DeclaredMethod(typeof(CraftFromCompatSystem), nameof(BeginInventoryChange)));
                _harmony.Unpatch(InventoryChanged, AccessTools.DeclaredMethod(typeof(CraftFromCompatSystem), nameof(EndInventoryChange)));
            }
            if (SetupGhost != null)
                _harmony.Unpatch(SetupGhost, AccessTools.DeclaredMethod(typeof(CraftFromCompatSystem), nameof(AllowGhostSetup)));
            _harmony = null;
        }
    }
}
