using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

// Observe the native brush after its height, curve and directional tests. In particular,
// an unchanged green sample can still be an intentional replacement of special soil.
internal static class CuisineCellPaint
{
    private sealed class Operation(TerrainComp compiler, ZPackage packet)
    {
        internal readonly TerrainComp Compiler = compiler;
        internal readonly ZPackage Packet = packet;
        internal int Hash;
        internal byte Kind;
        internal CuisineCells.Stroke? Stroke;
        internal bool PlainCultivate;
    }
    [ThreadStatic] private static Operation? current;
    private static readonly int Cultivate = "cultivate".GetStableHashCode(), CultivateV2 = "cultivate_v2".GetStableHashCode();

    internal static void ValidateAndPatch(Action<MethodInfo, MethodInfo, HarmonyPatchType> hook)
    {
        var rpc = AccessTools.DeclaredMethod(typeof(TerrainComp), "RPC_ApplyOperation", [typeof(long), typeof(ZPackage)]);
        var deserialize = AccessTools.DeclaredMethod(typeof(TerrainOp.Settings), nameof(TerrainOp.Settings.Deserialize), [typeof(ZPackage)]);
        var apply = AccessTools.DeclaredMethod(typeof(TerrainComp), "DoOperation");
        var execute = AccessTools.DeclaredMethod(typeof(TerrainComp), "InternalDoOperation");
        var paint = AccessTools.DeclaredMethod(typeof(TerrainComp), "PaintCleared");
        static bool Calls(MethodInfo m, MethodInfo target) => PatchProcessor.GetOriginalInstructions(m).Any(i => i.Calls(target));
        if (!Calls(rpc, deserialize) || !Calls(rpc, apply) || !Calls(apply, execute) || !Calls(execute, paint) ||
            !Calls(deserialize, AccessTools.DeclaredMethod(typeof(ZPackage), nameof(ZPackage.ReadInt), Type.EmptyTypes)))
            throw new MissingMethodException("terrain owner paint dispatch");
        void Attach(MethodInfo target, string name, HarmonyPatchType type) =>
            hook(target, AccessTools.DeclaredMethod(typeof(CuisineCellPaint), name), type);
        Attach(rpc, nameof(Enter), HarmonyPatchType.Prefix);
        Attach(rpc, nameof(Exit), HarmonyPatchType.Finalizer);
        Attach(deserialize, nameof(ReadPrefab), HarmonyPatchType.Prefix);
        Attach(paint, nameof(StartPaint), HarmonyPatchType.Prefix);
        Attach(paint, nameof(Instrument), HarmonyPatchType.Transpiler);
        Attach(AccessTools.DeclaredMethod(typeof(TerrainOp), "Awake"), nameof(IncludePaintEdges), HarmonyPatchType.Transpiler);
    }

    // Awake normally chooses tiles before PaintCleared applies the half offset and
    // rounds the brush center. A shared border texel can be painted on both maps
    // while only one owner receives an operation. Include the other affected owner
    // in the original dispatch. Never replay a height change or a placement effect.
    private static IEnumerable<CodeInstruction> IncludePaintEdges(IEnumerable<CodeInstruction> source)
    {
        var find = AccessTools.DeclaredMethod(typeof(Heightmap), nameof(Heightmap.FindHeightmap),
            [typeof(Vector3), typeof(float), typeof(List<Heightmap>)]);
        var code = source.ToList();
        if (code.Count(i => i.Calls(find)) != 1) throw new MissingMethodException("TerrainOp affected heightmaps");
        foreach (var i in code)
        {
            if (i.Calls(find))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(i);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(CuisineCellPaint), nameof(FindMaps)));
            }
            else yield return i;
        }
    }
    private static void FindMaps(Vector3 at, float radius, List<Heightmap> maps, TerrainOp op)
    {
        Heightmap.FindHeightmap(at, radius, maps);
        var brush = op.m_settings;
        if (!CuisineCells.Active || !brush.m_paintCleared || brush.m_level || brush.m_raise || brush.m_smooth || maps.Count == 0) return;
        var map = maps[0];
        float step = map.m_scale;
        var sample = brush.m_halfOffset ? at - new Vector3(.5f, 0, .5f) : at;
        map.WorldToVertexMask(sample, out int x, out int z);
        var center = map.VertexMaskToWorld(x, z) + new Vector3(step * .5f, 0, step * .5f);
        if (maps.Count == 1 &&
            Mathf.Abs(center.x - map.transform.position.x) + radius < map.m_width * step * .5f &&
            Mathf.Abs(center.z - map.transform.position.z) + radius < map.m_width * step * .5f) return;
        bool special = CuisineCells.KindForPrefab(Utils.GetPrefabName(op.gameObject).GetStableHashCode()) != 0;
        foreach (var other in Heightmap.GetAllHeightmaps())
        {
            if (other.IsDistantLod || maps.Contains(other) || (!special && CuisineCells.CellsFor(other) == null) ||
                !other.IsPointInside(center, radius)) continue;
            maps.Add(other);
        }
    }
    private static void Enter(TerrainComp __instance, ZPackage pkg, out Operation? __state)
    {
        __state = current;
        current = CuisineCells.Active && __instance.IsOwner() ? new Operation(__instance, pkg) : null;
    }
    private static void Exit(Operation? __state, Exception? __exception)
    {
        try { if (__exception == null) current?.Stroke?.Commit(); }
        finally { current = __state; }
    }
    private static void ReadPrefab(ZPackage pkg)
    {
        if (current == null || !ReferenceEquals(current.Packet, pkg) || pkg.Size() - pkg.GetPos() < 4) return;
        int position = pkg.GetPos();
        try { current.Hash = pkg.ReadInt(); }
        finally { pkg.SetPos(position); }
    }
    private static void StartPaint(TerrainComp __instance, TerrainOp.Settings settings)
    {
        var op = current;
        if (op == null || op.Compiler != __instance || !settings.m_paintCleared || op.Hash == 0) return;
        op.Kind = (byte)CuisineCells.KindForPrefab(op.Hash);
        op.PlainCultivate = (op.Hash == Cultivate || op.Hash == CultivateV2) && settings.m_paintType == TerrainModifier.PaintType.Cultivate;
        op.Stroke = CuisineCells.Stroke.Begin(__instance, op.Kind != 0);
    }
    private static void Observe(int x, int z, float weight, Color before, Color after)
    {
        var op = current;
        if (op?.Stroke == null || !(weight > 0f) || (op.Kind != 0 && ((Color32)after).g <= 127)) return;
        Color32 old = before;
        op.Stroke.Paint(x, z, op.Kind, op.PlainCultivate, old.r == 153 && old.g == 127 && old.b == 1);
    }
    private static IEnumerable<CodeInstruction> Instrument(IEnumerable<CodeInstruction> source, ILGenerator generator)
    {
        var code = source.ToList();
        static bool Helper(CodeInstruction i, string name) => i.opcode == OpCodes.Call && i.operand is MethodInfo m &&
            m.DeclaringType == typeof(TerrainComp) && m.Name.StartsWith("<PaintCleared>g__" + name + "|", StringComparison.Ordinal);
        static bool Coordinate(CodeInstruction i, string name) => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo f &&
            f.DeclaringType?.DeclaringType == typeof(TerrainComp) && f.FieldType == typeof(int) && f.Name == name;
        static bool Local(CodeInstruction i) => i.IsLdloc();
        static CodeInstruction Copy(CodeInstruction i) => new(i.opcode, i.operand);
        int read = Enumerable.Range(5, code.Count - 6).Single(i => Helper(code[i], "getMask") && code[i + 1].opcode == OpCodes.Stfld &&
            code[i + 1].operand is FieldInfo f && f.FieldType == typeof(Color) && Local(code[i - 5]) && Coordinate(code[i - 4], "x") &&
            Local(code[i - 3]) && Coordinate(code[i - 2], "y") && Local(code[i - 1]));
        var channels = Enumerable.Range(read + 1, code.Count - read - 2).Where(i => Helper(code[i], "modifyTerrainValue")).ToArray();
        if (channels.Length != 3 || channels.Any(i => !Local(code[i - 5]) || code[i - 5].opcode != code[channels[0] - 5].opcode ||
            !Equals(code[i - 5].operand, code[channels[0] - 5].operand))) throw new InvalidOperationException("Unknown terrain paint weight");
        int write = Enumerable.Range(channels[2] + 1, code.Count - channels[2] - 1).Single(i => code[i].opcode == OpCodes.Stelem &&
            Equals(code[i].operand, typeof(Color)) && code[i - 4].LoadsField(AccessTools.DeclaredField(typeof(TerrainComp), "m_paintMask")));
        var oldColor = generator.DeclareLocal(typeof(Color));
        var newColor = generator.DeclareLocal(typeof(Color));
        var observe = AccessTools.DeclaredMethod(typeof(CuisineCellPaint), nameof(Observe));
        for (int i = 0; i < code.Count; i++)
        {
            if (i == write)
            {
                if (code[i].labels.Count != 0 || code[i].blocks.Count != 0) throw new InvalidOperationException("Branch into paint cell store");
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Stloc, newColor);
            }
            yield return code[i];
            if (i == read)
            {
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Stloc, oldColor);
            }
            if (i != write) continue;
            yield return Copy(code[read - 5]); yield return Copy(code[read - 4]);
            yield return Copy(code[read - 3]); yield return Copy(code[read - 2]);
            yield return Copy(code[channels[0] - 5]);
            yield return new CodeInstruction(OpCodes.Ldloc, oldColor);
            yield return new CodeInstruction(OpCodes.Ldloc, newColor);
            yield return new CodeInstruction(OpCodes.Call, observe);
        }
    }
}
