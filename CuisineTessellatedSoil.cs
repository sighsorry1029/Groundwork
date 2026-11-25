using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Groundwork;

// One cropped set of native terrain triangles per marker. Keep the original
// readable mesh and Cuisine material available for fallback and teardown.
internal sealed class CuisineTessellatedSoil
{
    private static Material? surface;
    private static bool loadAttempted;
    private static readonly List<Heightmap> Maps = new();
    private static readonly List<Color32> TileColors = new(), Colors = new();
    private static readonly List<Vector3> TileNormals = new(), Vertices = new(), Normals = new();
    private static readonly List<Vector4> TileTangents = new(), Tangents = new();
    private static readonly List<Vector2> Uv = new(), Coverage = new();
    private static readonly List<int> Triangles = new();
    private static readonly MaterialPropertyBlock Properties = new();
    private static Mesh? sampledGeometry;
    private static int sampledFrame;
    private readonly List<Heightmap> tiles = new();
    private readonly List<int> indexEnds = new();
    private readonly Mesh mesh = new() { name = "Groundwork tessellated Cuisine soil" };
    private int assignedSlots;

    internal static bool Enabled => SystemInfo.supportsTessellationShaders &&
        Shader.IsKeywordEnabled("TESSELATION_ON") && GetSurface();

    private static Material? GetSurface()
    {
        if (loadAttempted) return surface;
        loadAttempted = true;
        string target;
        switch (Application.platform)
        {
            case RuntimePlatform.WindowsPlayer: target = "StandaloneWindows64"; break;
            case RuntimePlatform.LinuxPlayer: target = "StandaloneLinux64"; break;
            default: return null;
        }
        AssetBundle? bundle = null;
        try
        {
            using var stream = typeof(CuisineTessellatedSoil).Assembly.GetManifestResourceStream("Groundwork.Shaders." + target + ".bundle");
            if (stream == null) throw new FileNotFoundException(target);
            bundle = AssetBundle.LoadFromStream(stream);
            var shader = bundle ? bundle.LoadAsset<Shader>("assets/cuisinesoil.shader") : null;
            if (shader && shader!.isSupported)
                surface = new Material(shader) { name = "Groundwork Cuisine soil", hideFlags = HideFlags.DontSave };
            else throw new InvalidOperationException("No supported soil shader for " + SystemInfo.graphicsDeviceType);
        }
        catch (Exception e) { GroundworkPlugin.ModLogger.LogWarning("Cuisine tessellated soil unavailable: " + e.Message); }
        finally { if (bundle) bundle!.Unload(false); }
        return surface;
    }

    internal static void Shutdown()
    {
        if (surface)
        {
            var shader = surface!.shader;
            UnityEngine.Object.Destroy(surface);
            UnityEngine.Object.Destroy(shader);
        }
        surface = null;
        loadAttempted = false;
        sampledGeometry = null;
        Maps.Clear();
    }

    internal static void InvalidateTerrainData() => sampledGeometry = null;

    internal static bool Knows(Material source) => source && source.shader &&
        source.shader.name is "ValheimCuisine/SoilOverlay" or "Sprites/Default" or "UI/Default" or "Legacy Shaders/Particles/Alpha Blended";

    internal bool Apply(MeshFilter filter, MeshRenderer renderer, Material source, Vector3 center, float radius,
        CuisineCellRenderer.Region? grid = null)
    {
        Maps.Clear();
        if (grid is { } region) Maps.Add(region.Tile);
        else Heightmap.FindHeightmap(center, radius, Maps);
        tiles.Clear();
        indexEnds.Clear();
        Vertices.Clear(); Normals.Clear(); Tangents.Clear(); Colors.Clear(); Uv.Clear(); Coverage.Clear();
        Triangles.Clear();
        foreach (var tile in Maps)
        {
            if (!tile || tile.IsDistantLod || !tile.GetPaintMask()) continue;
            if (!(tile.m_scale > 0) || (grid == null && radius / tile.m_scale > 64)) return false;
            var terrain = tile.GetComponent<MeshRenderer>()?.sharedMaterial;
            var geometry = tile.GetComponent<MeshFilter>()?.sharedMesh;
            if (!terrain || !terrain!.shader || terrain.shader.name != "Custom/Heightmap" ||
                !terrain.HasProperty("_Tess") || !terrain.HasProperty("_ClearedMaskTex") || !terrain.HasProperty("_WaterLevel") ||
                terrain.shader.maximumLOD is > 0 and < 250 || Shader.globalMaximumLOD is > 0 and < 250 || !geometry ||
                geometry!.vertexCount != (tile.m_width + 1) * (tile.m_width + 1) || !geometry.isReadable)
                return false;
            if (sampledGeometry != geometry || sampledFrame != Time.frameCount)
            {
                geometry.GetColors(TileColors); geometry.GetNormals(TileNormals); geometry.GetTangents(TileTangents);
                sampledGeometry = geometry; sampledFrame = Time.frameCount;
            }
            if (TileColors.Count != geometry.vertexCount || TileNormals.Count != geometry.vertexCount ||
                TileTangents.Count != geometry.vertexCount) return false;
            AddTile(tile, center, radius, grid);
            tiles.Add(tile);
            indexEnds.Add(Triangles.Count);
        }
        if (tiles.Count == 0) return false;
        mesh.Clear();
        if (Vertices.Count > ushort.MaxValue) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(Vertices);
        mesh.SetNormals(Normals); mesh.SetTangents(Tangents); mesh.SetColors(Colors);
        mesh.SetUVs(0, Uv); mesh.SetUVs(1, Coverage);
        mesh.subMeshCount = tiles.Count;
        int start = 0;
        for (int i = 0; i < tiles.Count; i++)
        {
            mesh.SetTriangles(Triangles, start, indexEnds[i] - start, i, false);
            start = indexEnds[i];
        }
        mesh.RecalculateBounds();
        var bounds = mesh.bounds;
        bounds.Expand(new Vector3(0, 10, 0)); // Shader displacement, including the northern snow surface.
        mesh.bounds = bounds;
        var materials = new Material[tiles.Count];
        for (int i = 0; i < materials.Length; i++) materials[i] = surface!;
        filter.sharedMesh = mesh;
        renderer.sharedMaterials = materials;
        assignedSlots = materials.Length;
        RefreshProperties(renderer, source, center, radius);
        return true;
    }

    internal void Release() => UnityEngine.Object.Destroy(mesh);

    private static void AddTile(Heightmap tile, Vector3 center, float radius, CuisineCellRenderer.Region? grid)
    {
        int width = tile.m_width;
        float step = tile.m_scale;
        var origin = tile.transform.position - new Vector3(width * step * .5f, 0, width * step * .5f);
        int x0 = Mathf.Max(0, Mathf.FloorToInt((center.x - radius - origin.x) / step));
        int z0 = Mathf.Max(0, Mathf.FloorToInt((center.z - radius - origin.z) / step));
        int x1 = Mathf.Min(width, Mathf.CeilToInt((center.x + radius - origin.x) / step));
        int z1 = Mathf.Min(width, Mathf.CeilToInt((center.z + radius - origin.z) / step));
        if (grid is { Quads: var rect }) { x0 = rect.xMin; x1 = rect.xMax; z0 = rect.yMin; z1 = rect.yMax; }
        for (int z = z0; z < z1; z++)
        for (int x = x0; x < x1; x++)
        {
            int bits = 0, bed = 0;
            if (grid is { } cells) bits = cells.CornerMasks(x, z, out bed);
            else
            {
                for (int dz = 0; dz < 2; dz++)
                for (int dx = 0; dx < 2; dx++)
                    if (tile.IsCultivated(origin + new Vector3((x + .25f + dx * .5f) * step, 0, (z + .25f + dz * .5f) * step)))
                        bits |= 1 << (dx + 2 * dz);
            }
            if (bits == 0) continue;
            int first = Vertices.Count;
            for (int dz = 0; dz < 2; dz++)
            for (int dx = 0; dx < 2; dx++)
            {
                int gx = x + dx, gz = z + dz, index = gx + gz * (width + 1);
                Vertices.Add(origin - center + new Vector3(gx * step, tile.GetHeight(gx, gz), gz * step));
                Normals.Add(TileNormals[index]); Tangents.Add(TileTangents[index]); Colors.Add(TileColors[index]);
                Uv.Add(new Vector2((float)gx / width, (float)gz / width)); Coverage.Add(new Vector2(bits, bed));
            }
            // Preserve the original index order as well as the diagonal for the hardware tessellator.
            Triangles.Add(first); Triangles.Add(first + 2); Triangles.Add(first + 1);
            Triangles.Add(first + 1); Triangles.Add(first + 2); Triangles.Add(first + 3);
        }
    }

    internal void RefreshProperties(MeshRenderer renderer, Material source, Vector3 center, float radius)
    {
        if (!renderer || !source) return;
        for (int i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            if (!tile) continue;
            var terrain = tile.GetComponent<MeshRenderer>().sharedMaterial;
            Properties.Clear();
            Properties.SetTexture("_ClearedMaskTex", tile.GetPaintMask());
            Properties.SetVector("_SoilDisc", new Vector4(center.x, center.z, radius, tile.m_width));
            Properties.SetFloat("_Tess", terrain.GetFloat("_Tess"));
            Properties.SetFloat("_HeightmapY", tile.transform.position.y);
            Properties.SetFloat("_WaterLevel", terrain.GetFloat("_WaterLevel"));
            if (source.mainTexture) Properties.SetTexture("_MainTex", source.mainTexture);
            Properties.SetColor("_Color", source.color);
            if (source.shader.name == "ValheimCuisine/SoilOverlay")
            {
                foreach (string name in SoilTextures)
                {
                    var texture = source.GetTexture(name);
                    if (texture) Properties.SetTexture(name, texture);
                }
                foreach (string name in SoilFloats) Properties.SetFloat(name, source.GetFloat(name));
            }
            else Properties.SetFloat("_Unlit", 1);
            renderer.SetPropertyBlock(Properties, i);
        }
    }

    private static readonly string[] SoilTextures = { "_BumpMap", "_EmissionMap" };
    private static readonly string[] SoilFloats = { "_BumpScale", "_EmissionStrength", "_Glow" };

    internal void Restore(MeshFilter filter, MeshRenderer renderer, Mesh original, Material material)
    {
        if (renderer && assignedSlots > 0)
        {
            for (int i = 0; i < assignedSlots; i++) renderer.SetPropertyBlock(null, i);
            renderer.sharedMaterials = new[] { material };
        }
        if (filter && filter.sharedMesh == mesh) filter.sharedMesh = original;
        UnityEngine.Object.Destroy(mesh);
    }
}
