using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Groundwork.Tests;

internal static class CraftFromProbe
{
    internal static void Run(Assembly mod, Action<bool, string> check)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        Type compatibility = mod.GetType("Groundwork.CraftFromCompatSystem", true);
        MethodInfo bind = compatibility.GetMethod("Bind", flags);
        MethodInfo shutdown = compatibility.GetMethod("Shutdown", flags);
        var validate = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), compatibility.GetMethod("ValidateContract", flags));
        var execute = (Action<Action, Func<bool>, Action>)Delegate.CreateDelegate(typeof(Action<Action, Func<bool>, Action>),
            compatibility.GetMethod("ExecutePlacement", flags));
        bool Throws(Action action)
        {
            try { action(); return false; }
            catch { return true; }
        }

        check(!validate(), "CFC absent leaves optional material integration inactive");
        try
        {
            bind.Invoke(null, new object[] { typeof(CompatibleMaterialApi) });
            check(validate(), "CFC binds explicit material contract and exact callback signatures without binary-version gating");
            CompatibleMaterialApi.Version = 2;
            check(!validate(), "CFC live semantic contract change rejected at operation boundary");
            check(Throws(() => bind.Invoke(null, new object[] { typeof(CompatibleMaterialApi) })), "CFC unsupported contract rejected on binding");
            CompatibleMaterialApi.Version = 1;
            check(Throws(() => bind.Invoke(null, new object[] { typeof(IncompleteMaterialApi) })), "CFC partial API contract rejected before use");
        }
        finally
        {
            CompatibleMaterialApi.Version = 1;
            shutdown.Invoke(null, null);
        }
        check(!validate(), "CFC shutdown drops bound callbacks");

        int paid = 0;
        bool created = false;
        execute(() => created = true, () => created, () => paid++);
        check(paid == 1, "Confirmed first crop commits once");
        created = false;
        check(Throws(() => execute(() => throw new InvalidOperationException("before create"), () => created, () => paid++)) && paid == 1,
            "Second crop failure before creation preserves only first payment");
        check(Throws(() => execute(() => { created = true; throw new InvalidOperationException("after create"); }, () => created, () => paid++)) && paid == 2,
            "Created crop followed by callback exception retains its payment");
        created = false;
        check(Throws(() => execute(() => { }, () => created, () => paid++)) && paid == 2,
            "Suppressed PlacePiece without a created object cannot report success");
        int attempts = 0;
        check(Throws(() => execute(() => created = true, () => created, () => { attempts++; throw new InvalidOperationException("receipt"); })) && attempts == 1,
            "Failed receipt is never retried by exception cleanup");

        MethodInfo requirements = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.HaveRequirements),
            new[] { typeof(Piece), typeof(Player.RequirementMode) });
        MethodInfo placePiece = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.PlacePiece));
        List<CodeInstruction> Transform(string name, MethodInfo original)
        {
            return ((IEnumerable<CodeInstruction>)compatibility.GetMethod(name, flags).Invoke(null,
                new object[] { PatchProcessor.GetOriginalInstructions(original) })).ToList();
        }
        check(Transform("RequirementsTranspiler", requirements).Count(instruction => instruction.operand is MethodInfo method && method.Name == "CountForPlanting") == 1,
            "Original HaveRequirements receives one scoped count hook");
        List<CodeInstruction> placement = Transform("PlacePieceTranspiler", placePiece);
        int record = placement.FindIndex(instruction => instruction.operand is MethodInfo method && method.Name == "RecordMaterialPlacement");
        check(record > 0 && placement[record - 1].operand is MethodInfo instantiate && instantiate.Name == "Instantiate",
            "Original PlacePiece records the exact created object immediately after Instantiate");
        foreach (string name in new[] { "RequirementsTranspiler", "PlacePieceTranspiler" })
        {
            check(Throws(() => ((IEnumerable<CodeInstruction>)compatibility.GetMethod(name, flags).Invoke(null,
                new object[] { Array.Empty<CodeInstruction>() })).ToList()), "Changed vanilla call structure rejects " + name);
        }
        // Installing Player detours executes Player.cctor -> Animator native calls.
        // That check belongs in the actual Unity-hosted integration run, not this
        // standalone Mono process; the original IL transformation is checked here.
    }

    public static class CompatibleMaterialApi
    {
        public static int Version = 1;
        public static int MaterialContractVersion => Version;
        public static bool GetCurrentMaterialCheated() => false;
        public static int GetAvailableMaterialUnits(Player player, string[] names, int[] amounts, int maximum,
            Func<ItemDrop.ItemData, bool> filter) => maximum;
        public static IDisposable RequestMaterialUse(Player player, string[] names, int[] amounts, int maximum,
            Func<ItemDrop.ItemData, bool> filter, Func<bool> validate, Action<int, Action> apply,
            Action<int> rollback, Action<int, string> completed) => null;
    }
    public static class IncompleteMaterialApi
    {
        public static int MaterialContractVersion => 1;
        public static int GetAvailableMaterialUnits(Player player, string[] names, int[] amounts, int maximum,
            Func<ItemDrop.ItemData, bool> filter) => maximum;
    }
}
