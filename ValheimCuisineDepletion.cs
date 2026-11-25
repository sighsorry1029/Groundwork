using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

internal static partial class ValheimCuisineCompat
{
    private static Func<string, bool>? isOrdinaryCultivate;
    private static IList? activeSoilMarkers;
    private static Retill? retill;

    internal static bool CanDepleteCuisine => isOrdinaryCultivate != null &&
        GroundworkPlugin.Settings.Farming.DepleteCuisineSoil.Value == GroundworkPlugin.Toggle.On;

    private static void BindDepletion(Harmony harmony, Type? soils)
    {
        var installed = new List<(MethodInfo Target, MethodInfo Hook)>();
        void Hook(MethodInfo target, string name, bool finalizer = false)
        {
            var callback = AccessTools.DeclaredMethod(typeof(ValheimCuisineCompat), name);
            var descriptor = new HarmonyMethod(callback);
            if (finalizer) harmony.Patch(target, finalizer: descriptor);
            else harmony.Patch(target, prefix: descriptor);
            installed.Add((target, callback));
        }
        try
        {
            if (soils == null || soilRadius == null) throw new MissingMemberException("soil marker radius");
            var assembly = soils.Assembly;
            var marker = assembly.GetType("ValheimCuisine.SoilMarker", true);
            var definition = assembly.GetType("ValheimCuisine.SoilDefinition", true);
            var list = AccessTools.DeclaredField(marker, "Active")?.GetValue(null) as IList;
            var plain = AccessTools.DeclaredMethod(soils, "IsVanillaCultivate", [typeof(string)]);
            var life = AccessTools.DeclaredMethod(marker, "CheckStillCultivated", Type.EmptyTypes);
            var remove = AccessTools.DeclaredMethod(marker, "Remove", Type.EmptyTypes);
            var covered = AccessTools.DeclaredMethod(marker, "RemoveCovered", [typeof(Vector3), typeof(float)]);
            var create = AccessTools.DeclaredMethod(marker, "Create", [definition!, typeof(Vector3), typeof(float)]);
            var find = AccessTools.DeclaredMethod(marker, "FindAt", [typeof(Vector3)]);
            var cultivate = AccessTools.DeclaredMethod(typeof(Heightmap), nameof(Heightmap.IsCultivated), [typeof(Vector3)]);
            var destroy = AccessTools.DeclaredMethod(typeof(ZNetScene), nameof(ZNetScene.Destroy), [typeof(GameObject)]);
            var place = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.PlacePiece),
                [typeof(Piece), typeof(Vector3), typeof(Quaternion), typeof(bool), typeof(bool)]);
            var placement = Harmony.GetPatchInfo(place);
            if (list == null || plain == null || !plain.IsStatic || plain.ReturnType != typeof(bool) ||
                AccessTools.DeclaredField(marker, "_notCultivatedChecks")?.FieldType != typeof(int) ||
                life == null || remove == null || covered == null || create == null || find == null ||
                !Calls(life, assembly, cultivate) || !Calls(life, assembly, destroy) || !Calls(remove, assembly, destroy) ||
                !Calls(covered, assembly, remove) || !Calls(create, assembly, covered) || !Calls(find, assembly, cultivate) ||
                placement?.Postfixes.Any(p => Calls(p.PatchMethod, assembly, plain) &&
                    Calls(p.PatchMethod, assembly, covered) && Calls(p.PatchMethod, assembly, create)) != true)
                throw new MissingMethodException("Cuisine soil depletion lifecycle");

            var vanilla = (Func<string, bool>)plain.CreateDelegate(typeof(Func<string, bool>));
            Hook(life, nameof(PreserveSpentCenter));
            Hook(remove, nameof(PreserveRetilledMarker));
            // A new special soil still replaces nearby markers, even in a nested placement.
            Hook(create, nameof(BeginSoilReplacement));
            Hook(create, nameof(EndRetill), finalizer: true);
            Hook(place, nameof(BeginRetill));
            Hook(place, nameof(EndRetill), finalizer: true);
            activeSoilMarkers = list;
            isOrdinaryCultivate = vanilla;
        }
        catch (Exception e)
        {
            foreach (var hook in installed) harmony.Unpatch(hook.Target, hook.Hook);
            ClearDepletion();
            GroundworkPlugin.ModLogger.LogWarning($"Keeping Cuisine soil protected: {e.GetBaseException().Message}");
        }
    }

    // The tiny blue-channel tag survives TerrainComp.Save/Load and the byte paint
    // texture. Ordinary DarkGrass has blue zero. Alpha is unrelated vegetation data.
    internal static Color SpentCuisineColor(float alpha) => new(0.6f, 127f / 255f, 1f / 255f, alpha);

    private static bool SpentAt(Vector3 position)
    {
        var map = Heightmap.FindHeightmap(position);
        return map && map.GetPaintMask() && IsSpent(map.GetPaintMask(position));
    }

    private static bool IsSpent(Color32 mask) => mask.r == 153 && mask.g == 127 && mask.b == 1;

    private static bool PreserveSpentCenter(Component __instance, ref int ____notCultivatedChecks)
    {
        var view = __instance.GetComponent<ZNetView>();
        if (!view || !view.IsValid() || !view.IsOwner() || !SpentAt(__instance.transform.position)) return true;
        ____notCultivatedChecks = 0;
        return false;
    }

    private sealed class Retill(string prefab, Vector3 position)
    {
        internal readonly string Prefab = prefab;
        internal readonly Vector3 Position = position;
        internal HashSet<ZDOID>? Keep;
    }

    private static void BeginRetill(Piece piece, Vector3 pos, out Retill? __state)
    {
        __state = retill;
        retill = null;
        if (CuisineCells.Active || isOrdinaryCultivate == null || !piece || !isOrdinaryCultivate(piece.gameObject.name) ||
            activeSoilMarkers == null || activeSoilMarkers.Count == 0) return;
        retill = new Retill(piece.gameObject.name, pos);
        // Cuisine also recognizes the old TerrainModifier cultivate piece. This one
        // has no TerrainOp.Awake, and keeps the direct restoration behavior.
        if (!piece.GetComponent<TerrainOp>())
            CaptureRetill(null);
    }

    // Invoked immediately after Groundwork finalizes the brush and snapped position
    // and before TerrainOp.Awake sends the operation to the terrain owner.
    internal static void CaptureRetill(TerrainOp? stroke)
    {
        var current = retill;
        if (current == null || activeSoilMarkers == null) return;
        if (stroke && (TerrainOp.m_forceDisableTerrainOps || Utils.GetPrefabName(stroke.gameObject) != current.Prefab ||
            !stroke.m_settings.m_paintCleared || stroke.m_settings.m_paintType != TerrainModifier.PaintType.Cultivate ||
            !(stroke.m_settings.m_paintRadius > 0f) || float.IsInfinity(stroke.m_settings.m_paintRadius))) return;
        Vector3 sample = current.Position;
        if (stroke)
        {
            sample = stroke.transform.position;
            if (stroke.m_settings.m_halfOffset) sample -= new Vector3(0.5f, 0f, 0.5f);
        }
        float reach = soilRadius!() * 0.5f;
        List<Heightmap>? maps = null;
        for (int i = 0; i < activeSoilMarkers.Count; i++)
        {
            if (activeSoilMarkers[i] is not Component marker || !marker) continue;
            var at = marker.transform.position;
            float dx = current.Position.x - at.x, dz = current.Position.z - at.z;
            float distance = dx * dx + dz * dz;
            if (distance > reach * reach) continue; // Cuisine would keep this marker anyway.
            var view = marker.GetComponent<ZNetView>();
            if (!view || !view.IsValid()) continue;
            var state = view.GetZDO();
            float radius = state.GetFloat(RadiusKey, 3f);
            if (!stroke)
            {
                if (!SpentAt(at) && (distance > radius * radius || !SpentAt(current.Position))) continue;
            }
            else
            {
                if (maps == null)
                {
                    maps = new List<Heightmap>();
                    Heightmap.FindHeightmap(stroke.transform.position, stroke.m_settings.m_paintRadius, maps);
                }
                if (!TouchesSpentSoil(stroke, sample, maps, at, radius)) continue;
            }
            (current.Keep ??= new()).Add(state.m_uid);
        }
    }

    private static bool TouchesSpentSoil(TerrainOp stroke, Vector3 sample, List<Heightmap> maps, Vector3 marker, float radius)
    {
        var brush = stroke.m_settings;
        var extent = new Vector3(radius, 0f, radius);
        foreach (var map in maps)
        {
            if (!map || map.IsDistantLod || !map.GetPaintMask()) continue;
            map.WorldToVertexMask(sample, out int cx, out int cz);
            map.WorldToVertexMask(marker - extent, out int left, out int bottom);
            map.WorldToVertexMask(marker + extent, out int right, out int top);
            float cells = brush.m_paintRadius / map.m_scale;
            int reach = Mathf.CeilToInt(cells);
            left = Math.Max(Math.Max(0, cx - reach), left - 1);
            right = Math.Min(Math.Min(map.m_width, cx + reach), right + 1);
            bottom = Math.Max(Math.Max(0, cz - reach), bottom - 1);
            top = Math.Min(Math.Min(map.m_width, cz + reach), top + 1);
            for (int z = bottom; z <= top; z++)
            for (int x = left; x <= right; x++)
            {
                if (!IsSpent(map.GetPaintMask(x, z))) continue;
                var corner = map.VertexMaskToWorld(x, z);
                float dx = marker.x - Mathf.Clamp(marker.x, corner.x, corner.x + map.m_scale);
                float dz = marker.z - Mathf.Clamp(marker.z, corner.z, corner.z + map.m_scale);
                if (dx * dx + dz * dz > radius * radius ||
                    (brush.m_paintHeightCheck && map.GetHeight(x, z) > sample.y - map.transform.position.y)) continue;
                float fraction = Mathf.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz)) / cells;
                float weight = brush.m_paintCurve != null && brush.m_paintCurve.length != 0
                    ? brush.m_paintCurve.Evaluate(fraction)
                    : Mathf.Pow(1f - Mathf.Clamp01(fraction), brush.m_paintExp);
                if (brush.m_sides && brush.m_rotation)
                {
                    var direction = new Vector3(x - cx, 0f, z - cz).normalized;
                    weight *= 1f - Mathf.Abs(Vector3.Dot(stroke.transform.forward, direction));
                }
                if (weight * brush.m_paintStrength > 0f) return true;
            }
        }
        return false;
    }

    private static void BeginSoilReplacement(out Retill? __state)
    {
        __state = retill;
        retill = null;
    }

    private static bool PreserveRetilledMarker(Component __instance)
    {
        if (retill?.Keep == null) return true;
        var view = __instance.GetComponent<ZNetView>();
        return !view || !view.IsValid() || !retill.Keep.Contains(view.GetZDO().m_uid);
    }

    private static void EndRetill(Retill? __state) => retill = __state;
    private static void ClearDepletion()
    {
        retill = null;
        activeSoilMarkers = null;
        isOrdinaryCultivate = null;
    }
}
