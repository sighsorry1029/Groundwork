using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

// PoV's standalone PT_Regrow message contains minutes, but no identity for the harvest.
// Sample its own ability on the picker and carry it with Groundwork's revision-checked RPC_Pick.
internal sealed class RoutedWildRegrowth
{
    private const string ReviewedCallback = "610BF1CD24178DC02598300D27004BE6AF9ED45901F8C52E3C6F7F417ADF2DFA";
    internal readonly Func<Pickable, bool> Standing;
    private readonly Func<Pickable, bool> _harvested;
    private readonly Func<Pickable, bool> _offering;
    private readonly Func<GameObject, bool> _crop;
    private readonly Func<float> _localRate;
    private readonly MethodInfo _local, _send;

    internal RoutedWildRegrowth(MethodInfo wild)
    {
        Assembly pov = wild.Module.Assembly;
        MethodInfo Find(string type, string name, params Type[] args) =>
            AccessTools.DeclaredMethod(pov.GetType("PassiveTree." + type, true), name, args)
            ?? throw new MissingMethodException(type, name);
        var prefix = Find("Farming+Pickable_Interact_Wild", "Prefix", typeof(Pickable), typeof(bool).MakeByRefType());
        var standing = Find("Gathering", "Standing", typeof(Pickable));
        var hooks = Harmony.GetPatchInfo(AccessTools.DeclaredMethod(typeof(Pickable), nameof(Pickable.Interact)));
        var capture = PatchProcessor.GetCurrentInstructions(prefix).Where(c => c.opcode != OpCodes.Nop).ToList();
        if (hooks == null || !hooks.Prefixes.Any(p => p.owner == PathOfValheimanCompatSystem.PluginGuid && p.PatchMethod == prefix) ||
            !hooks.Postfixes.Any(p => p.owner == PathOfValheimanCompatSystem.PluginGuid && p.PatchMethod == wild) ||
            !capture.Select(c => c.opcode).SequenceEqual(new[] { OpCodes.Ldarg_1, OpCodes.Ldarg_0, OpCodes.Call, OpCodes.Stind_I1, OpCodes.Ret }) ||
            !capture[2].Calls(standing))
            throw new InvalidOperationException("PoV wild regrowth requires the standing and reward callbacks on Pickable.Interact.");

        Standing = AccessTools.MethodDelegate<Func<Pickable, bool>>(standing);
        _harvested = AccessTools.MethodDelegate<Func<Pickable, bool>>(Find("Gathering", "Harvested", typeof(Pickable)));
        _crop = AccessTools.MethodDelegate<Func<GameObject, bool>>(Find("Farming", "IsCrop", typeof(GameObject)));
        _offering = AccessTools.MethodDelegate<Func<Pickable, bool>>(Find("OfferingRegrowth", "Is", typeof(Pickable)));
        Type stat = pov.GetType("PassiveTree.Stat", true)!;
        object wildStat = Enum.Parse(stat, "PlantWild");
        var readStats = Find("Farming", "get_S");
        var apply = Find("StatSet", "Apply", stat, typeof(float));
        var stats = Expression.Variable(readStats.ReturnType);
        _localRate = Expression.Lambda<Func<float>>(Expression.Block(new[] { stats },
            Expression.Assign(stats, Expression.Call(readStats)),
            Expression.Condition(Expression.ReferenceEqual(stats, Expression.Constant(null, stats.Type)), Expression.Constant(1f),
                Expression.Call(stats, apply, Expression.Constant(wildStat, stat), Expression.Constant(1f))))).Compile();
        _local = Find("Farming+Regrowth", "Apply", typeof(ZDO), typeof(double));
        _send = Find("Farming+Regrowth", "Send", typeof(ZDO), typeof(double));
    }

    internal bool Eligible(Pickable target) => target.m_respawnTimeMinutes > 0f && !_crop(target.gameObject) && !_offering(target);

    internal static bool HasBonus(float rate) => rate > 1.001f && !float.IsInfinity(rate);

    internal float HarvestRate(Pickable target) => _harvested(target) && Eligible(target) ? _localRate() : 1f;

    internal IEnumerable<CodeInstruction> ReplaceDispatch(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        // Groundwork samples these eligibility conditions before the RPC. A change to a
        // branch, its destination, or the minutes formula matters even with identical calls.
        string signature = CallbackSignature(code);
        if (signature != ReviewedCallback || code.Any(c => c.blocks.Count != 0) ||
            code.Count(c => c.Calls(_local)) != 1 || code.Count(c => c.Calls(_send)) != 1)
            throw new InvalidOperationException($"PoV wild regrowth eligibility, multiplier or delivery changed ({signature}).");

        foreach (var instruction in code)
        {
            if (instruction.Calls(_local) || instruction.Calls(_send))
            {
                yield return new CodeInstruction(OpCodes.Pop).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
                yield return new CodeInstruction(OpCodes.Pop);
            }
            else yield return instruction;
        }
    }

    // Fingerprint only Pickable_Interact_Wild.Postfix. Number branch targets by operation,
    // so offsets, metadata tokens, assembly versions and debug nops do not affect the match.
    private static string CallbackSignature(List<CodeInstruction> code)
    {
        var targets = new Dictionary<Label, int>();
        int index = 0;
        foreach (var c in code)
        {
            foreach (var label in c.labels) targets[label] = index;
            if (c.opcode != OpCodes.Nop) index++;
        }
        var body = new StringBuilder();
        foreach (var c in code.Where(c => c.opcode != OpCodes.Nop))
        {
            string op = c.opcode.Name;
            if (op.EndsWith(".s", StringComparison.Ordinal)) op = op.Substring(0, op.Length - 2);
            string operand = c.operand switch
            {
                Label target => targets[target].ToString(CultureInfo.InvariantCulture),
                MemberInfo member => member.DeclaringType?.FullName + "::" + member,
                LocalBuilder local => local.LocalIndex.ToString(CultureInfo.InvariantCulture),
                float number => number.ToString("R", CultureInfo.InvariantCulture),
                double number => number.ToString("R", CultureInfo.InvariantCulture),
                _ => Convert.ToString(c.operand, CultureInfo.InvariantCulture)
            };
            body.Append(op);
            if (operand.Length > 0) body.Append('.').Append(operand);
            body.Append('|');
        }
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(body.ToString()))).Replace("-", "");
    }
}
