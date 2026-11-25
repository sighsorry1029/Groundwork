using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

internal static partial class CuisineCells
{
    private static readonly int TileKey = "Groundwork.CuisineCells.v1".GetStableHashCode();
    private static readonly int ImportedMarkerKey = "Groundwork.CuisineMarkerImported.v1".GetStableHashCode();
    internal const byte Spent = 128;
    private sealed class Tile(ZDOID source, byte[] packet, byte[] cells)
    {
        internal readonly ZDOID Source = source;
        internal readonly byte[] Packet = packet;
        internal readonly byte[] Cells = cells;
    }
    private static readonly Dictionary<Heightmap, Tile> Loaded = new();
    private static readonly HashSet<Heightmap> Dirty = new();
    private static readonly List<Heightmap> Updates = new();
    private static int nextUpdate;

    internal static byte[]? CellsFor(Heightmap map) => Loaded.TryGetValue(map, out var tile) ? tile.Cells : null;

    internal static int At(Vector3 at)
    {
        if (Loaded.Count == 0) return 0;
        var map = Heightmap.FindHeightmap(at);
        if (!map || !Loaded.TryGetValue(map, out var tile)) return 0;
        map.WorldToVertexMask(at, out int x, out int z);
        if ((uint)x > map.m_width || (uint)z > map.m_width) return 0;
        byte value = tile.Cells[z * (map.m_width + 1) + x];
        return value > 0 && value < Spent && map.GetPaintMask() && map.GetPaintMask(x, z).g > .5f ? value : 0;
    }

    // Runs of nonzero cells in native paint-mask order. A header with no runs
    // remembers an erased legacy tile across restarts. TCData belongs to the game.
    private static byte[] Encode(byte[] cells, int pitch)
    {
        var bytes = new List<byte> { (byte)pitch, (byte)(pitch >> 8) };
        for (int i = 0; i < cells.Length;)
        {
            byte kind = cells[i++];
            if (kind == 0) continue;
            int start = i - 1;
            while (i < cells.Length && cells[i] == kind && i - start < ushort.MaxValue) i++;
            int count = i - start;
            bytes.Add((byte)start); bytes.Add((byte)(start >> 8));
            bytes.Add((byte)count); bytes.Add((byte)(count >> 8)); bytes.Add(kind);
        }
        return bytes.ToArray();
    }

    private static byte[]? Decode(byte[] packet, int pitch)
    {
        if (pitch > 256 || packet.Length < 2 || (packet.Length - 2) % 5 != 0 ||
            (packet[0] | packet[1] << 8) != pitch) return null;
        var cells = new byte[pitch * pitch];
        int end = 0;
        for (int i = 2; i < packet.Length; i += 5)
        {
            int start = packet[i] | packet[i + 1] << 8;
            int count = packet[i + 2] | packet[i + 3] << 8;
            if (start < end || count == 0 || count > cells.Length - start || packet[i + 4] == 0) return null;
            end = start + count;
            for (int j = start; j < end; j++) cells[j] = packet[i + 4];
        }
        return cells;
    }

    private static void ReadTile(Heightmap map, ZDO state)
    {
        Loaded.TryGetValue(map, out var tile);
        if (tile != null && tile.Source != state.m_uid)
        {
            // Vanilla may briefly instantiate two compilers while selecting which one
            // survives. An obsolete compiler's load must not clear the survivor's cells.
            var compiler = TerrainComp.FindTerrainCompiler(map.transform.position);
            if (compiler && compiler.TryGetComponent<ZNetView>(out var canonical) && canonical.IsValid() &&
                canonical.GetZDO() != state) return;
        }
        var packet = state.GetByteArray(TileKey);
        if (packet == null || packet.Length == 2)
        {
            if (Loaded.Remove(map)) CuisineCellRenderer.Clear(map);
            return;
        }
        if (tile != null && ReferenceEquals(packet, tile.Packet)) return;
        var cells = Decode(packet, map.m_width + 1);
        if (cells == null)
        {
            if (Loaded.Remove(map)) CuisineCellRenderer.Clear(map);
            GroundworkPlugin.ModLogger.LogWarning($"Invalid Cuisine cell data on terrain {state.m_uid}.");
            return;
        }
        Loaded[map] = new Tile(state.m_uid, packet, cells);
        QueueMap(map);
    }

    // Vanilla calls Load on ZDO revision changes, including remote owner transfers.
    private static void OnLoad(Heightmap ___m_hmap, ZNetView ___m_nview)
    {
        if (Active && ___m_hmap && ___m_nview && ___m_nview.IsValid()) ReadTile(___m_hmap, ___m_nview.GetZDO());
    }
    private static void CompilerRemoved(Heightmap ___m_hmap)
    {
        if (!Active || !___m_hmap || !Loaded.ContainsKey(___m_hmap)) return;
        var survivor = TerrainComp.FindTerrainCompiler(___m_hmap.transform.position);
        if (survivor && survivor.TryGetComponent<ZNetView>(out var view) && view.IsValid())
            ReadTile(___m_hmap, view.GetZDO());
        else ForgetTerrain(___m_hmap);
    }

    private static void QueueMap(Heightmap map)
    {
        if (HasGraphics && Dirty.Add(map)) Updates.Add(map);
    }
    private static void TerrainChanged(Heightmap __instance)
    {
        if (!Active || !Loaded.ContainsKey(__instance)) return;
        CuisineTessellatedSoil.InvalidateTerrainData();
        QueueMap(__instance);
    }
    private static void ForgetTerrain(Heightmap __instance)
    {
        Loaded.Remove(__instance);
        Dirty.Remove(__instance);
        CuisineCellRenderer.Clear(__instance);
    }

    internal static void Flush()
    {
        if (Loaded.Count > 0 && CuisineCellRenderer.TakeGlobalRefresh())
            foreach (var map in Loaded.Keys) QueueMap(map);
        for (int i = 0; i < 4 && nextUpdate < Updates.Count; i++)
        {
            var map = Updates[nextUpdate++];
            if (!Dirty.Remove(map) || !map) continue;
            try { CuisineCellRenderer.Refresh(map, CellsFor(map)); }
            catch (Exception e) { GroundworkPlugin.ModLogger.LogWarning("Cuisine cell overlay: " + e.GetBaseException().Message); }
        }
        if (nextUpdate == Updates.Count) { Updates.Clear(); nextUpdate = 0; }
    }
    internal static void ResetWorld()
    {
        Dirty.Clear(); Updates.Clear(); Loaded.Clear(); nextUpdate = 0;
        CuisineCellRenderer.Clear();
    }

    internal static void EndWorld()
    {
        worldSupportsCells = false;
        ResetWorld();
    }

    internal sealed class Stroke
    {
        private static readonly AccessTools.FieldRef<TerrainComp, uint> LoadedRevision =
            AccessTools.FieldRefAccess<TerrainComp, uint>("m_lastDataRevision");
        private readonly TerrainComp compiler;
        private readonly Heightmap map;
        private readonly ZDO state;
        private readonly byte[]? previous;
        private byte[]? changed;
        private Stroke(TerrainComp compiler, Heightmap map, ZDO state, byte[]? previous)
        {
            this.compiler = compiler; this.map = map; this.state = state; this.previous = previous;
        }
        internal static Stroke? Begin(TerrainComp compiler, bool canAdd = false)
        {
            var map = Heightmap.FindHeightmap(compiler.transform.position);
            var view = compiler.GetComponent<ZNetView>();
            if (!map || map.m_width >= 256 || !view || !view.IsValid() || !view.IsOwner()) return null;
            var zdo = view.GetZDO();
            ReadTile(map, zdo);
            var cells = CellsFor(map);
            var packet = zdo.GetByteArray(TileKey);
            if (cells == null && packet != null && (packet.Length != 2 ||
                (packet[0] | packet[1] << 8) != map.m_width + 1)) return null;
            return canAdd || cells != null ? new Stroke(compiler, map, zdo, cells) : null;
        }
        internal void Paint(int index, byte kind, bool plain, bool tagged)
        {
            byte old = (changed ?? previous)?[index] ?? 0;
            // A neighboring terrain owner can already have spread the green paint
            // into a shared edge texel. The stored spent bit survives that write.
            if (plain && ((old & Spent) != 0 || tagged)) kind = (byte)(old & ~Spent);
            if (old == kind) return;
            int pitch = map.m_width + 1;
            changed ??= previous == null ? new byte[pitch * pitch] : (byte[])previous.Clone();
            changed[index] = kind;
        }
        internal void Spend(int x, int z)
        {
            int index = z * (map.m_width + 1) + x;
            byte old = previous?[index] ?? 0;
            if (old != 0) Paint(index, (byte)(old | Spent), false, false);
        }
        internal void Commit()
        {
            if (changed == null || !map || !state.IsValid() || !state.IsOwner()) return;
            uint revision = state.DataRevision;
            var packet = Encode(changed, map.m_width + 1);
            state.Set(TileKey, packet);
            if (LoadedRevision(compiler) == revision) LoadedRevision(compiler) = state.DataRevision;
            if (packet.Length == 2) ForgetTerrain(map);
            else
            {
                Loaded[map] = new Tile(state.m_uid, packet, changed);
                QueueMap(map);
            }
        }
    }

    private static void BindStorage(Action<MethodInfo, MethodInfo, HarmonyPatchType> hook)
    {
        void Listen(Type type, string target, string callback)
        {
            hook(AccessTools.DeclaredMethod(type, target, Type.EmptyTypes) ?? throw new MissingMethodException(type.FullName, target),
                AccessTools.DeclaredMethod(typeof(CuisineCells), callback), HarmonyPatchType.Postfix);
        }
        Listen(typeof(TerrainComp), "Load", nameof(OnLoad));
        Listen(typeof(TerrainComp), "Awake", nameof(OnLoad));
        Listen(typeof(TerrainComp), "OnDestroy", nameof(CompilerRemoved));
        Listen(typeof(Heightmap), nameof(Heightmap.Regenerate), nameof(TerrainChanged));
        Listen(typeof(Heightmap), "OnDestroy", nameof(ForgetTerrain));
        hook(AccessTools.DeclaredMethod(typeof(ZNet), "Start", Type.EmptyTypes),
            AccessTools.DeclaredMethod(typeof(CuisineCells), nameof(SelectWorldMode)), HarmonyPatchType.Prefix);
        Listen(typeof(ZNet), "ServerLoadWorld", nameof(ImportAtStartup));
    }

    private static void SelectWorldMode(ZNet __instance)
    {
        if (!bound) return;
        var tile = ZoneSystem.instance?.m_zonePrefab?.GetComponentInChildren<Heightmap>();
        worldSupportsCells = tile && tile!.m_width is > 0 and < 256 && tile.m_scale > 0 &&
            Mathf.Approximately(tile.m_width * tile.m_scale, ZoneSystem.instance!.m_zoneSize) &&
            tile.m_terrainCompilerPrefab && tile.m_terrainCompilerPrefab.TryGetComponent<ZNetView>(out _) &&
            ObjectDB.instance && PrefabKinds.Keys.All(hash => ObjectDB.instance.TryGetTerrainOp(hash, out var op) &&
                op && op.m_settings.m_paintCleared && op.m_settings.m_paintType == TerrainModifier.PaintType.Cultivate);
        if (__instance.IsServer()) cellMode!.AssignLocalValue(worldSupportsCells);
        if (!worldSupportsCells) GroundworkPlugin.ModLogger.LogWarning("Keeping Cuisine marker soils for this world's terrain or cultivator prefabs.");
    }

    private static void ImportAtStartup()
    {
        try { ImportLegacy(); }
        catch (Exception e)
        {
            worldSupportsCells = false;
            cellMode!.AssignLocalValue(false);
            ResetWorld();
            GroundworkPlugin.ModLogger.LogWarning($"Keeping Cuisine marker soils after legacy import failed: {e.GetBaseException().Message}");
        }
    }

    // Import before peers enter, when the server holds the complete persisted ZDO set.
    // A client streaming one edge of a farm cannot decide which legacy marker won.
    private static void ImportLegacy()
    {
        if (!Active || ZNet.m_loadError || !ZNet.instance || !ZNet.instance.IsServer()) return;
        int timeKey = "VC_SoilTime".GetStableHashCode();
        var manager = ZDOMan.instance;
        var markers = ZDOExtraData.GetAllZDOIDsWithHash(ZDOExtraData.Type.Long, timeKey)
            .Select(manager.GetZDO).Where(m => m != null && m.GetPrefab() == ValheimCuisineCompat.MarkerHash &&
                !m.GetBool(ImportedMarkerKey))
            .OrderBy(m => m.GetLong(timeKey)).ThenBy(m => m.m_uid).ToList();
        if (markers.Count == 0) return;
        var tile = ZoneSystem.instance.m_zonePrefab.GetComponentInChildren<Heightmap>();
        int width = tile.m_width, pitch = width + 1;
        float scale = tile.m_scale;
        if (width >= 256 || !(scale > 0f) || !Mathf.Approximately(width * scale, ZoneSystem.instance.m_zoneSize))
            throw new InvalidOperationException("Unsupported legacy Cuisine terrain dimensions");
        var prefab = tile.m_terrainCompilerPrefab.GetComponent<ZNetView>();
        int compilerHash = prefab.gameObject.name.GetStableHashCode();
        var imports = new Dictionary<Vector2s, byte[]>();
        var states = new Dictionary<Vector2s, List<ZDO>>();
        var objects = new List<ZDO>();
        foreach (var marker in markers)
        {
            int kind = marker.GetInt(plantSoilKey);
            float r = marker.GetFloat(ValheimCuisineCompat.RadiusKey, 3f);
            if (!Definitions.ContainsKey(kind) || !(r > 0 && r <= 128f))
                throw new InvalidOperationException($"Unrecognized Cuisine marker {marker.m_uid} (kind {kind}, radius {r})");
            var at = marker.GetPosition();
            // Include shared edge samples in both adjacent masks.
            var extent = new Vector3(r + scale, 0, r + scale);
            var min = ZoneSystem.GetZone(at - extent); var max = ZoneSystem.GetZone(at + extent);
            for (int j = min.y; j <= max.y; j++)
                for (int i = min.x; i <= max.x; i++)
                {
                    var zone = new Vector2s((short)i, (short)j);
                    var origin = ZoneSystem.GetZonePos(zone) - new Vector3(width * scale * .5f, 0, width * scale * .5f);
                    int left = Math.Max(0, Mathf.CeilToInt((at.x - r - origin.x) / scale));
                    int right = Math.Min(width, Mathf.FloorToInt((at.x + r - origin.x) / scale));
                    int bottom = Math.Max(0, Mathf.CeilToInt((at.z - r - origin.z) / scale));
                    int top = Math.Min(width, Mathf.FloorToInt((at.z + r - origin.z) / scale));
                    if (left > right || bottom > top) continue;
                    if (!states.TryGetValue(zone, out var compilers))
                    {
                        objects.Clear();
                        manager.FindSectorObjects(zone, default, objects);
                        compilers = objects.Where(o => o.GetPrefab() == compilerHash && o.GetSector() == zone).ToList();
                        states.Add(zone, compilers);
                        if (compilers.Count > 1 && compilers.Select(c => c.GetByteArray(TileKey)).FirstOrDefault(p => p != null) is { } saved)
                            foreach (var duplicate in compilers)
                                if (duplicate.GetByteArray(TileKey) == null) duplicate.Set(TileKey, saved);
                    }
                    if (compilers.Count > 0 && compilers[0].GetByteArray(TileKey) != null) continue;
                    imports.TryGetValue(zone, out var cells);
                    for (int z = bottom; z <= top; z++)
                        for (int x = left; x <= right; x++)
                        {
                            float dx = origin.x + x * scale - at.x, dz = origin.z + z * scale - at.z;
                            if (dx * dx + dz * dz > r * r) continue;
                            if (cells == null) imports.Add(zone, cells = new byte[pitch * pitch]);
                            cells[z * pitch + x] = (byte)kind;
                        }
                }
        }
        foreach (var pair in imports)
        {
            var compilers = states[pair.Key];
            if (compilers.Count == 0)
            {
                var state = manager.CreateNewZDO(ZoneSystem.GetZonePos(pair.Key), compilerHash);
                state.Persistent = prefab.m_persistent; state.Type = prefab.m_type; state.Distant = prefab.m_distant;
                state.SetPrefab(compilerHash);
                compilers.Add(state);
            }
            var encoded = Encode(pair.Value, pitch);
            foreach (var state in compilers) state.Set(TileKey, encoded);
        }
        // Mark donors only after all affected tiles have a durable representation.
        // Deleting a terrain compiler later must not reconstruct the old disc.
        foreach (var marker in markers) marker.Set(ImportedMarkerKey, true);
        if (imports.Count > 0) GroundworkPlugin.ModLogger.LogInfo($"Imported legacy Cuisine soil on {imports.Count} terrain tiles.");
    }
}
