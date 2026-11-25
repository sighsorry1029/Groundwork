using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Groundwork;

internal static class CuisineCellRenderer
{
    internal readonly struct Region(Heightmap tile, byte[] cells, byte kind, RectInt quads)
    {
        internal readonly Heightmap Tile = tile;
        internal readonly RectInt Quads = quads;
        // Each corner owns the nearest quarter of the terrain quad. Use all active
        // soils for the outside contour, but only this material's corners for drawing.
        internal int CornerMasks(int x, int z, out int bed)
        {
            bed = 0;
            int layer = 0;
            for (int dz = 0; dz < 2; dz++)
            for (int dx = 0; dx < 2; dx++)
            {
                byte soil = cells[x + dx + (z + dz) * (Tile.m_width + 1)];
                if (soil == 0 || soil >= CuisineCells.Spent || Tile.GetPaintMask(x + dx, z + dz).g <= .5f) continue;
                int bit = 1 << (dx + 2 * dz);
                bed |= bit;
                if (soil == kind) layer |= bit;
            }
            return layer;
        }
    }
    private sealed class Layer
    {
        private readonly GameObject surface;
        private readonly Mesh flat;
        private readonly MeshFilter filter;
        private readonly MeshRenderer renderer;
        private CuisineTessellatedSoil? tess;
        internal Layer(Heightmap tile, byte kind)
        {
            surface = new GameObject("Groundwork Cuisine soil " + kind);
            surface.transform.SetParent(tile.transform, false);
            surface.layer = tile.gameObject.layer;
            flat = new Mesh { name = surface.name };
            filter = surface.AddComponent<MeshFilter>();
            filter.sharedMesh = flat;
            renderer = surface.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.enabled = false;
        }
        internal void Draw(Region region, Material source, bool useTess)
        {
            var tile = region.Tile;
            var center = tile.transform.position;
            float radius = tile.m_width * tile.m_scale;
            renderer.receiveShadows = source.HasProperty("_BumpMap");
            if (useTess && CuisineTessellatedSoil.Knows(source))
            {
                tess ??= new CuisineTessellatedSoil();
                if (tess.Apply(filter, renderer, source, center, radius, region)) { renderer.enabled = true; return; }
            }
            tess?.Restore(filter, renderer, flat, source);
            tess = null;
            renderer.sharedMaterial = source;
            renderer.enabled = CuisineSoilOverlay.FitRegion(flat, center, radius, region);
        }
        internal void Dispose()
        {
            if (renderer) renderer.enabled = false;
            tess?.Release();
            if (surface) UnityEngine.Object.Destroy(surface);
            if (flat) UnityEngine.Object.Destroy(flat);
        }
    }
    private static readonly Dictionary<Heightmap, Dictionary<byte, Layer>> Layers = new();
    private static bool dirty = true, lastTessellation;
    private static void Invalidate() => dirty = true;
    internal static bool TakeGlobalRefresh()
    {
        if (!CuisineCells.HasGraphics) return false;
        bool tessellation = CuisineTessellatedSoil.Enabled;
        bool refresh = dirty || tessellation != lastTessellation;
        lastTessellation = tessellation;
        dirty = false;
        return refresh;
    }
    internal static void ValidateAndPatch(Assembly assembly, Action<MethodInfo, MethodInfo, HarmonyPatchType> hook)
    {
        var marker = assembly.GetType("ValheimCuisine.SoilMarker", true)!;
        var textures = assembly.GetType("ValheimCuisine.SoilTextures", true)!;
        var callback = AccessTools.DeclaredMethod(typeof(CuisineCellRenderer), nameof(Invalidate));
        void On(Type type, string name)
        {
            var target = AccessTools.DeclaredMethod(type, name, Type.EmptyTypes);
            if (target == null || !target.IsStatic || target.ReturnType != typeof(void)) throw new MissingMethodException(type.FullName, name);
            hook(target, callback, HarmonyPatchType.Postfix);
        }
        On(marker, "RebuildAllOverlays");
        foreach (string name in new[] { "OnTileSettingsChanged", "OnLitSettingsChanged", "OnReliefStrengthChanged", "OnEmissionStrengthChanged" }) On(textures, name);
    }
    internal static void Refresh(Heightmap tile, byte[]? cells)
    {
        int width = tile.m_width, pitch = width + 1;
        if (!CuisineCells.ShowOverlay || tile.IsDistantLod || !tile.GetPaintMask() || cells == null || cells.Length != pitch * pitch)
        {
            Clear(tile);
            return;
        }
        var bounds = new Dictionary<byte, RectInt>();
        for (int z = 0; z < pitch; z++)
            for (int x = 0; x < pitch; x++)
            {
                byte kind = cells[z * pitch + x];
                if (kind == 0 || (kind & CuisineCells.Spent) != 0) continue;
                int left = Math.Max(0, x - 1), bottom = Math.Max(0, z - 1);
                int right = Math.Min(width, x + 1), top = Math.Min(width, z + 1);
                if (bounds.TryGetValue(kind, out var previous))
                {
                    left = Math.Min(left, previous.xMin); bottom = Math.Min(bottom, previous.yMin);
                    right = Math.Max(right, previous.xMax); top = Math.Max(top, previous.yMax);
                }
                bounds[kind] = new RectInt(left, bottom, right - left, top - bottom);
            }
        if (!Layers.TryGetValue(tile, out var layers)) Layers.Add(tile, layers = new Dictionary<byte, Layer>());
        foreach (var old in layers.Keys.Where(id => !bounds.ContainsKey(id)).ToArray())
        {
            layers[old].Dispose(); layers.Remove(old);
        }
        bool tess = CuisineTessellatedSoil.Enabled;
        foreach (var pair in bounds)
        {
            var material = CuisineCells.MaterialFor(pair.Key);
            if (!material)
            {
                if (layers.TryGetValue(pair.Key, out var stale)) { stale.Dispose(); layers.Remove(pair.Key); }
                continue;
            }
            if (!layers.TryGetValue(pair.Key, out var layer)) layers.Add(pair.Key, layer = new Layer(tile, pair.Key));
            layer.Draw(new Region(tile, cells, pair.Key, pair.Value), material!, tess);
        }
        if (layers.Count == 0) Layers.Remove(tile);
    }
    internal static void Clear(Heightmap tile)
    {
        if (!Layers.TryGetValue(tile, out var layers)) return;
        foreach (var layer in layers.Values) layer.Dispose();
        Layers.Remove(tile);
    }
    internal static void Clear()
    {
        foreach (var layers in Layers.Values) foreach (var layer in layers.Values) layer.Dispose();
        Layers.Clear(); dirty = true; lastTessellation = false;
    }
}
