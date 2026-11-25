using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

// Cuisine owns the marker and its original renderer. Groundwork only changes its visual surface.
internal static class CuisineSoilOverlay
{
    private sealed class View(Component marker, MeshFilter filter, MeshRenderer renderer, float radius, long placed)
    {
        internal readonly Component Marker = marker;
        internal readonly Mesh Mesh = filter.sharedMesh;
        internal readonly MeshFilter Filter = filter;
        internal readonly MeshRenderer Renderer = renderer;
        internal readonly Material Material = renderer.sharedMaterial;
        internal readonly float Radius = radius;
        internal readonly long Placed = placed;
        internal CuisineTessellatedSoil? Tessellation;

        internal void UpdateSurface(bool enabled)
        {
            if (enabled && CuisineTessellatedSoil.Knows(Material))
            {
                Tessellation ??= new CuisineTessellatedSoil();
                try { if (Tessellation.Apply(Filter, Renderer, Material, Marker.transform.position, Radius)) return; }
                catch (Exception e) { Warn(e); }
            }
            Restore();
        }

        internal void Restore()
        {
            Tessellation?.Restore(Filter, Renderer, Mesh, Material);
            Tessellation = null;
        }
    }

    private static readonly Dictionary<Component, View> Views = new();
    private static readonly HashSet<Component> Scheduled = new();
    private static readonly List<Component> Pending = new();
    private static int nextPending;
    private static readonly List<View> Ordered = new();
    private static PropertyInfo? radiusProperty, timeProperty;
    private static MethodInfo? nativeRebuild;
    private static bool orderDirty;
    private static bool lastTessellation;
    private static float nextWarning;

    internal static void Install(Harmony harmony, Assembly assembly)
    {
        try
        {
            var type = assembly.GetType("ValheimCuisine.SoilMarker", true)!;
            var disc = AccessTools.DeclaredMethod(type, "BuildDiscMesh", [typeof(Vector3), typeof(float)]);
            var rebuild = AccessTools.DeclaredMethod(type, "RebuildOverlay", Type.EmptyTypes);
            var destroy = AccessTools.DeclaredMethod(type, "DestroyOverlay", Type.EmptyTypes);
            var overlayField = AccessTools.DeclaredField(type, "_overlay");
            radiusProperty = AccessTools.DeclaredProperty(type, "Radius");
            timeProperty = AccessTools.DeclaredProperty(type, "PlacedTicks");
            if (disc == null || disc.ReturnType != typeof(Mesh) || !disc.IsStatic || rebuild == null || destroy == null ||
                overlayField?.FieldType != typeof(GameObject) || radiusProperty?.PropertyType != typeof(float) ||
                timeProperty?.PropertyType != typeof(long) || !PatchProcessor.GetOriginalInstructions(rebuild).Any(i => i.Calls(disc)) ||
                !PatchProcessor.GetOriginalInstructions(rebuild).Any(i => i.Calls(destroy)))
                throw new MissingMethodException("Cuisine marker overlay creation");
            // Install tracking first. A failed contract leaves native mesh generation intact.
            harmony.Patch(destroy, prefix: Hook(nameof(Forget)));
            harmony.Patch(rebuild, postfix: Hook(nameof(Track)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Heightmap), nameof(Heightmap.Regenerate)),
                postfix: Hook(nameof(TerrainChanged)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Heightmap), "OnDestroy"), prefix: Hook(nameof(TerrainChanged)));
            harmony.Patch(disc, prefix: Hook(nameof(CreateDisc)));
            nativeRebuild = rebuild;
            var textures = assembly.GetType("ValheimCuisine.SoilTextures");
            if (textures != null)
                foreach (string name in new[] { "OnReliefStrengthChanged", "OnEmissionStrengthChanged" })
                    if (AccessTools.DeclaredMethod(textures, name, Type.EmptyTypes) is { } refresh)
                        harmony.Patch(refresh, postfix: Hook(nameof(RefreshMaterials)));
        }
        catch (Exception e) { GroundworkPlugin.ModLogger.LogWarning($"Cuisine soil visuals unavailable: {e.GetBaseException().Message}"); }
    }

    private static HarmonyMethod Hook(string name) => new(typeof(CuisineSoilOverlay), name);

    private static bool CreateDisc(Vector3 __0, float __1, ref Mesh __result)
    {
        if (nativeRebuild == null || !Supported(__1)) return true;
        Mesh? mesh = null;
        try
        {
            mesh = new Mesh { name = "VC_SoilDisc" };
            if (Fit(mesh, __0, __1)) { __result = mesh; return false; }
        }
        catch (Exception e) { Warn(e); }
        if (mesh) UnityEngine.Object.Destroy(mesh);
        return true;
    }

    // Fall back to Cuisine's own disc for foreign/corrupt radii outside our mesh budget.
    private static bool Supported(float radius) => radius >= 1f && radius <= 8f;

    private static void Track(Component __instance, GameObject? ____overlay)
    {
        if (nativeRebuild == null || !____overlay || !____overlay!.TryGetComponent<MeshFilter>(out var filter) ||
            !filter.sharedMesh || !____overlay.TryGetComponent<MeshRenderer>(out var renderer)) return;
        var radius = (float)radiusProperty!.GetValue(__instance)!;
        if (!Supported(radius)) return;
        var view = new View(__instance, filter, renderer, radius, (long)timeProperty!.GetValue(__instance)!);
        Views[__instance] = view;
        view.UpdateSurface(CuisineTessellatedSoil.Enabled);
        orderDirty = true;
    }

    private static void Forget(Component __instance)
    {
        if (Views.TryGetValue(__instance, out var view))
        {
            view.Restore(); // Cuisine destroys its own mesh immediately after this prefix.
            Views.Remove(__instance);
            orderDirty = true;
        }
    }

    private static void RefreshMaterials()
    {
        foreach (var view in Views.Values)
            if (view.Marker) view.Tessellation?.RefreshProperties(view.Renderer, view.Material, view.Marker.transform.position, view.Radius);
    }

    private static void TerrainChanged(Heightmap __instance)
    {
        CuisineTessellatedSoil.InvalidateTerrainData();
        if (Views.Count == 0 || __instance.IsDistantLod) return;
        foreach (var view in Views.Values)
            if (view.Marker && __instance.IsPointInside(view.Marker.transform.position, view.Radius) && Scheduled.Add(view.Marker))
                Pending.Add(view.Marker);
    }

    internal static void Flush()
    {
        bool tessellation = Views.Count > 0 && CuisineTessellatedSoil.Enabled;
        if (lastTessellation != tessellation)
        {
            lastTessellation = tessellation;
            foreach (var view in Views.Values)
            {
                if (!tessellation) view.Restore();
                else if (view.Tessellation == null && Scheduled.Add(view.Marker)) Pending.Add(view.Marker);
            }
        }
        if (orderDirty)
        {
            orderDirty = false;
            Ordered.AddRange(Views.Values);
            // Cuisine's FindAt chooses the newest overlapping marker.
            Ordered.Sort((a, b) => a.Placed != b.Placed ? a.Placed.CompareTo(b.Placed) :
                b.Marker.GetInstanceID().CompareTo(a.Marker.GetInstanceID()));
            for (int i = 0; i < Ordered.Count; i++)
                if (Ordered[i].Renderer) Ordered[i].Renderer.sortingOrder = Math.Min(i, short.MaxValue);
            Ordered.Clear();
        }
        for (int i = 0; i < 6 && nextPending < Pending.Count; i++)
        {
            var marker = Pending[nextPending++];
            Scheduled.Remove(marker);
            if (!marker || !Views.TryGetValue(marker, out var view) || !view.Mesh) continue;
            try
            {
                Fit(view.Mesh, marker.transform.position, view.Radius);
                view.UpdateSurface(tessellation);
            }
            catch (Exception e) { Warn(e); }
        }
        if (nextPending != 0 && nextPending * 2 >= Pending.Count)
        {
            Pending.RemoveRange(0, nextPending);
            nextPending = 0;
        }
    }

    internal static void Clear()
    {
        var rebuild = nativeRebuild;
        nativeRebuild = null;
        var markers = Views.Keys.ToArray();
        foreach (var view in Views.Values) view.Restore();
        Views.Clear();
        Maps.Clear();
        Pending.Clear();
        nextPending = 0;
        Scheduled.Clear();
        Ordered.Clear();
        orderDirty = false;
        lastTessellation = false;
        CuisineTessellatedSoil.Shutdown();
        // The plugin unpatches first. Give a still-live Cuisine client its original visuals back.
        if (rebuild != null)
            foreach (var marker in markers)
                if (marker) try { rebuild.Invoke(marker, null); } catch (Exception e) { Warn(e); }
        radiusProperty = timeProperty = null;
    }

    private static void Warn(Exception e)
    {
        if (Time.realtimeSinceStartup < nextWarning) return;
        nextWarning = Time.realtimeSinceStartup + 30f;
        GroundworkPlugin.ModLogger.LogWarning($"Could not fit Cuisine soil texture: {e.GetBaseException().Message}");
    }

    private const int Sides = 48;
    private static readonly Vector2[] Normals = Enumerable.Range(0, Sides).Select(i =>
    {
        float angle = (i + 0.5f) * (2f * Mathf.PI / Sides);
        return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
    }).ToArray();
    private static readonly float Apothem = Mathf.Cos(Mathf.PI / Sides);
    private static readonly List<Heightmap> Maps = new();
    private static readonly List<Vector3> Vertices = new(), PolyA = new(), PolyB = new();
    private static readonly Dictionary<Vector3, int> Indices = new();
    private static readonly List<int> Triangles = new();
    private static readonly List<Vector2> UV = new();
    private static readonly List<Color32> Colors = new();

    // Build on the main thread at placement/load and on changes in the affected zone.
    // A texel spans the four adjacent half-quads around a HEIGHT vertex.
    internal static bool Fit(Mesh mesh, Vector3 center, float radius) => FitRegion(mesh, center, radius, null);

    internal static bool FitRegion(Mesh mesh, Vector3 center, float radius, CuisineCellRenderer.Region? grid)
    {
        if (grid == null && !Supported(radius)) return false;
        Maps.Clear();
        if (grid is { } region) Maps.Add(region.Tile);
        else Heightmap.FindHeightmap(center, radius, Maps);
        Vertices.Clear(); Indices.Clear(); Triangles.Clear(); UV.Clear(); Colors.Clear();
        bool loaded = false;
        foreach (var map in Maps)
        {
            if (!map || map.IsDistantLod || !map.GetPaintMask()) continue;
            float step = map.m_scale;
            if (!(step > 0f) || (grid == null && radius / step > 64f)) return false;
            loaded = true;
            Vector3 origin = map.transform.position - center - new Vector3(map.m_width * step * 0.5f, 0f, map.m_width * step * 0.5f);
            int x0 = Math.Max(0, Mathf.FloorToInt((-radius - origin.x) / step));
            int z0 = Math.Max(0, Mathf.FloorToInt((-radius - origin.z) / step));
            int x1 = Math.Min(map.m_width, Mathf.CeilToInt((radius - origin.x) / step));
            int z1 = Math.Min(map.m_width, Mathf.CeilToInt((radius - origin.z) / step));
            if (grid is { Quads: var rect }) { x0 = rect.xMin; x1 = rect.xMax; z0 = rect.yMin; z1 = rect.yMax; }
            for (int z = z0; z < z1; z++)
            for (int x = x0; x < x1; x++)
            {
                int bed = 0;
                int layer = grid is { } cells ? cells.CornerMasks(x, z, out bed) : 15;
                if (layer == 0) continue;
                float sw = map.GetHeight(x, z), se = map.GetHeight(x + 1, z);
                float nw = map.GetHeight(x, z + 1), ne = map.GetHeight(x + 1, z + 1);
                Vector3 At(float u, float v)
                {
                    float h = u + v <= 1f ? sw + u * (se - sw) + v * (nw - sw) :
                        ne + (1f - u) * (nw - ne) + (1f - v) * (se - ne);
                    return new Vector3(origin.x + (x + u) * step, origin.y + h + 0.025f, origin.z + (z + v) * step);
                }
                for (int dz = 0; dz < 2; dz++)
                for (int dx = 0; dx < 2; dx++)
                {
                    float u = dx * 0.5f, v = dz * 0.5f;
                    if (grid.HasValue)
                    {
                        int corner = dx + 2 * dz;
                        if ((layer & (1 << corner)) == 0) continue;
                        int GridVertex(float s, float t)
                        {
                            var p = At(s, t);
                            if (Indices.TryGetValue(p, out int index)) return index;
                            return AddVertex(p, center, BedAlpha(bed, corner, s, t, p + center));
                        }
                        // Keep both the terrain diagonal and the original interior mesh density.
                        int divisions = bed == 15 ? 1 : 4;
                        float delta = .5f / divisions;
                        for (int j = 0; j < divisions; j++)
                        for (int i = 0; i < divisions; i++)
                        {
                            float s = u + i * delta, t = v + j * delta;
                            int swIndex = GridVertex(s, t), seIndex = GridVertex(s + delta, t);
                            int nwIndex = GridVertex(s, t + delta), neIndex = GridVertex(s + delta, t + delta);
                            Triangles.Add(swIndex); Triangles.Add(nwIndex); Triangles.Add(seIndex);
                            Triangles.Add(seIndex); Triangles.Add(nwIndex); Triangles.Add(neIndex);
                        }
                        continue;
                    }
                    var sample = center + origin + new Vector3((x + u + 0.25f) * step, 0f, (z + v + 0.25f) * step);
                    if (!map.IsCultivated(sample)) continue;
                    var a = At(u, v);
                    var b = At(u + 0.5f, v);
                    var c = At(u, v + 0.5f);
                    var d = At(u + 0.5f, v + 0.5f);
                    float nearX = Mathf.Clamp(0f, a.x, d.x), nearZ = Mathf.Clamp(0f, a.z, d.z);
                    if (nearX * nearX + nearZ * nearZ >= radius * radius) continue;
                    AddTriangle(a, c, b, center, radius);
                    AddTriangle(b, c, d, center, radius);
                }
            }
        }
        if (!loaded) return false;
        mesh.Clear();
        if (Vertices.Count > ushort.MaxValue) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(Vertices); mesh.SetUVs(0, UV); mesh.SetColors(Colors);
        mesh.SetTriangles(Triangles, 0);
        if (Triangles.Count != 0) { mesh.RecalculateNormals(); mesh.RecalculateTangents(); }
        mesh.RecalculateBounds();
        return true;
    }

    // Clip only boundary triangles. Using the same polygon for every terrain cell
    // avoids stair-stepping the gameplay circle while retaining its feathered rim.
    private static void AddTriangle(Vector3 a, Vector3 b, Vector3 c, Vector3 center, float radius)
    {
        float plane = radius * Apothem;
        float inside = plane * plane;
        if (a.x * a.x + a.z * a.z <= inside && b.x * b.x + b.z * b.z <= inside && c.x * c.x + c.z * c.z <= inside)
        {
            Triangles.Add(Vertex(a, center, radius)); Triangles.Add(Vertex(b, center, radius)); Triangles.Add(Vertex(c, center, radius));
            return;
        }
        var input = PolyA;
        var output = PolyB;
        input.Clear(); input.Add(a); input.Add(b); input.Add(c);
        foreach (var normal in Normals)
        {
            output.Clear();
            Vector3 previous = input[input.Count - 1];
            float from = plane - (normal.x * previous.x + normal.y * previous.z);
            foreach (var next in input)
            {
                float to = plane - (normal.x * next.x + normal.y * next.z);
                if ((from < 0f) != (to < 0f)) output.Add(Vector3.LerpUnclamped(previous, next, from / (from - to)));
                if (to >= 0f) output.Add(next);
                previous = next;
                from = to;
            }
            if (output.Count < 3) return;
            (input, output) = (output, input);
        }
        int first = Vertex(input[0], center, radius);
        int previousIndex = Vertex(input[1], center, radius);
        for (int i = 2; i < input.Count; i++)
        {
            int next = Vertex(input[i], center, radius);
            if (first != previousIndex && previousIndex != next && next != first)
            {
                Triangles.Add(first); Triangles.Add(previousIndex); Triangles.Add(next);
            }
            previousIndex = next;
        }
    }

    private static int Vertex(Vector3 p, Vector3 center, float radius)
    {
        if (Indices.TryGetValue(p, out int index)) return index;
        float edge = Mathf.InverseLerp(radius * 0.9f, radius, Mathf.Sqrt(p.x * p.x + p.z * p.z));
        return AddVertex(p, center, 1f - Mathf.SmoothStep(0f, 1f, edge));
    }

    // Distance inside the bed, in cells. Match bedAlpha in CuisineSoil.shader.
    private static float BedAlpha(int bed, int corner, float u, float v, Vector3 world)
    {
        if (bed == 15) return 1f;
        float dx = Mathf.Abs(u - .5f), dz = Mathf.Abs(v - .5f);
        bool acrossX = (bed & (1 << (corner ^ 1))) != 0;
        bool acrossZ = (bed & (1 << (corner ^ 2))) != 0;
        float inset;
        if (!acrossX && !acrossZ)
            inset = .32f - new Vector2(Mathf.Max(.32f - dx, 0f), Mathf.Max(.32f - dz, 0f)).magnitude;
        else if (!acrossX) inset = dx;
        else if (!acrossZ) inset = dz;
        else inset = new Vector2(dx, dz).magnitude;
        if (inset >= .24f) return 1f;
        float variation = .5f + .25f * (Mathf.Sin(8.3f * world.x + 2.1f * world.z) + Mathf.Sin(4.2f * world.x - 10.7f * world.z));
        return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.01f + .06f * variation, .16f + .08f * variation, inset));
    }

    private static int AddVertex(Vector3 p, Vector3 center, float opacity)
    {
        int index = Vertices.Count;
        Indices.Add(p, index);
        Vertices.Add(p);
        UV.Add(new Vector2((center.x + p.x) / 3f, (center.z + p.z) / 3f));
        Colors.Add(new Color32(255, 255, 255, (byte)Mathf.RoundToInt(255f * opacity)));
        return index;
    }
}
