using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

internal static class SoilDepletion
{
    private const string Notice = "Groundwork.SoilMatured.1";
    private static readonly Dictionary<ZDOID, (long Owner, float Deadline, int Radius)> Removals = new();
    private sealed class LastCycle { public long Cycle; }
    private static ConditionalWeakTable<Pickable, LastCycle> ForageCycles = new();
    private static readonly List<(Vector3 Position, int Radius)> Positions = new();
    // A center takes precedence when several maturities touch the same cell in one frame.
    private static readonly Dictionary<Heightmap, Dictionary<Vector2i, bool>> Pending = new();
    private static readonly List<Heightmap> Maps = new();
    private static readonly HashSet<Vector2s> Sectors = new();
    private static readonly HashSet<Vector2i> SpecialCells = new();
    private static readonly List<ZDO> Objects = new();
    private static readonly List<ZDOID> Expired = new();
    private static float nextExpiryCheck, nextWarning;

    private static void Warn(Exception error)
    {
        if (Time.realtimeSinceStartup < nextWarning) return;
        nextWarning = Time.realtimeSinceStartup + 60f;
        GroundworkPlugin.ModLogger.LogWarning($"Could not deplete cultivated soil. {error.GetBaseException().Message}");
    }

    private static class TerrainData
    {
        internal static readonly AccessTools.FieldRef<TerrainComp, bool[]> Modified =
            AccessTools.FieldRefAccess<TerrainComp, bool[]>("m_modifiedPaint");
        internal static readonly AccessTools.FieldRef<TerrainComp, Color[]> Mask =
            AccessTools.FieldRefAccess<TerrainComp, Color[]>("m_paintMask");
        // 1.0.30 tracks which painted samples have finished accumulating snow.
        internal static readonly AccessTools.FieldRef<TerrainComp, bool[]>? SnowSettled =
            AccessTools.DeclaredField(typeof(TerrainComp), "m_snowSettled") is { } field
                ? AccessTools.FieldRefAccess<TerrainComp, bool[]>(field) : null;
        internal static readonly AccessTools.FieldRef<TerrainComp, int> Operations =
            AccessTools.FieldRefAccess<TerrainComp, int>("m_operations");
        internal static readonly AccessTools.FieldRef<TerrainComp, Vector3> LastPoint =
            AccessTools.FieldRefAccess<TerrainComp, Vector3>("m_lastOpPoint");
        internal static readonly AccessTools.FieldRef<TerrainComp, float> LastRadius =
            AccessTools.FieldRefAccess<TerrainComp, float>("m_lastOpRadius");
        internal static readonly Action<TerrainComp> CheckLoad = AccessTools.MethodDelegate<Action<TerrainComp>>(
            AccessTools.DeclaredMethod(typeof(TerrainComp), "CheckLoad", Type.EmptyTypes));
        internal static readonly Action<TerrainComp, bool> Save = AccessTools.MethodDelegate<Action<TerrainComp, bool>>(
            AccessTools.DeclaredMethod(typeof(TerrainComp), "Save", [typeof(bool)]));
    }

    private static int Radius => !ValheimCuisineCompat.CanProtectSoil ? -1 : GroundworkPlugin.Settings.Farming.DepleteSoilOnMaturity?.Value switch
    {
        GroundworkPlugin.SoilDepletionMode.On => 0,
        GroundworkPlugin.SoilDepletionMode.ThreeByThree => 1,
        _ => -1
    };
    private static bool Enabled => Radius >= 0;

    internal static bool NeedsCultivation(Pickable forage)
    {
        if (!Enabled || !forage.GetPicked() || !CultivationSystem.RequiresSoilForRegrowth(forage)) return false;
        var position = forage.transform.position;
        var map = Heightmap.FindHeightmap(position);
        return !map || !map.IsCultivated(position);
    }

    [HarmonyPatch(typeof(Plant), nameof(Plant.Grow))]
    private static class PlantMatured
    {
        private static void Prefix(Plant __instance, out ZDO? __state)
        {
            __state = null;
            if (!Enabled || !__instance.m_needCultivatedGround) return;
            var view = GameAccess.PlantView(__instance);
            if (view && view.IsValid() && view.IsOwner()) __state = view.GetZDO();
        }

        private static void Postfix(GameObject __result, ZDO? __state, bool __runOriginal)
        {
            // The source ZDO is queued for removal, but still exists until SendDestroyed.
            if (__runOriginal && __result && __state != null) Report(__state, 0);
        }
    }

    [HarmonyPatch(typeof(Pickable), "UpdateRespawn")]
    private static class ForageRipened
    {
        private static void Prefix(Pickable __instance, out ZDO? __state)
        {
            __state = null;
            if (!Enabled || !__instance.GetPicked() || __instance.GetEnabled != 1) return;
            var view = GameAccess.PickableView(__instance);
            if (view && view.IsValid() && view.IsOwner() && CultivationSystem.RequiresSoilForRegrowth(__instance))
                __state = view.GetZDO();
        }

        private static void Postfix(Pickable __instance, ZDO? __state, bool __runOriginal)
        {
            if (!__runOriginal || __state == null || !__state.IsOwner() || __instance.GetPicked()) return;
            long cycle = __state.GetLong(ZDOVars.s_pickedTime);
            if (cycle > 0) Report(__state, cycle);
        }
    }

    internal static void Connect(ZNetPeer peer) =>
        peer.m_rpc.Register<ZPackage>(Notice, (_, packet) =>
        {
            try { Receive(peer, packet); }
            catch (Exception error) { Warn(error); }
        });

    internal static void Disconnect(ZNetPeer peer) => peer.m_rpc.Unregister(Notice);

    private static void Report(ZDO source, long cycle)
    {
        // Paint is optional. A missing heightmap or third-party terrain component must
        // never interrupt the original growth, drops, or fertilizer payment.
        try
        {
            var position = source.GetPosition();
            var primary = Heightmap.FindHeightmap(position);
            int radius = Radius;
            if (radius < 0 || !primary || !primary.IsCultivated(position)) return;
            FindMaps(position, primary.m_scale, radius);
            foreach (var map in Maps)
            {
                if (!OverlapsFootprint(map, position, radius, out _, out _)) continue;
                var compiler = map.GetAndCreateTerrainCompiler();
                var view = compiler.GetComponent<ZNetView>();
                if (!view || !view.IsValid() || !view.HasOwner()) continue;
                if (view.IsOwner())
                {
                    Accept(source, cycle, radius);
                    continue;
                }
                var net = ZNet.instance;
                var terrain = view.GetZDO();
                var peer = net.IsServer() ? net.GetPeer(terrain.GetOwner()) : net.GetServerPeer();
                if (peer == null || !peer.IsReady()) continue;
                var packet = new ZPackage();
                packet.Write(source.m_uid);
                packet.Write(terrain.m_uid);
                packet.Write(source.GetOwner());
                packet.Write(source.OwnerRevision);
                packet.Write(cycle);
                packet.Write(net.GetTimeSeconds() + 8d);
                peer.m_rpc.Invoke(Notice, packet);
            }
        }
        catch (Exception error) { Warn(error); }
        finally { Maps.Clear(); }
    }

    private static void Receive(ZNetPeer peer, ZPackage packet)
    {
        int radius = Radius;
        if (radius < 0 || !peer.IsReady() || packet.Size() != 50 || !ZNet.instance || !ZNetScene.instance ||
            !ZoneSystem.instance || ZDOMan.instance == null) return;
        var net = ZNet.instance;
        if (!net.IsServer() && peer != net.GetServerPeer()) return;
        var source = ZDOMan.instance.GetZDO(packet.ReadZDOID());
        var terrain = ZDOMan.instance.GetZDO(packet.ReadZDOID());
        long author = packet.ReadLong();
        ushort revision = packet.ReadUShort();
        long cycle = packet.ReadLong();
        double ttl = packet.ReadDouble() - net.GetTimeSeconds();
        if (!(ttl > 0d && ttl <= 10d) || source == null || terrain == null || !terrain.HasOwner() ||
            (net.IsServer() && author != peer.m_uid) || source.GetOwner() != author || source.OwnerRevision != revision) return;
        var prefab = ZNetScene.instance.GetPrefab(source.GetPrefab());
        if (!prefab) return;
        if (cycle == 0)
        {
            if (!prefab.TryGetComponent<Plant>(out var plant) || !plant.m_needCultivatedGround) return;
        }
        else if (cycle < 0 || !source.GetBool(CultivationSystem.PlantedKey) ||
                 source.GetLong(ZDOVars.s_pickedTime) != cycle || !CultivationSystem.RequiresSoilForSpecies(prefab.name)) return;

        var terrainPrefab = ZNetScene.instance.GetPrefab(terrain.GetPrefab());
        if (!terrainPrefab || !terrainPrefab.TryGetComponent<TerrainComp>(out _)) return;
        var zoneMap = ZoneSystem.instance.m_zonePrefab.GetComponentInChildren<Heightmap>();
        var delta = terrain.GetPosition() - source.GetPosition();
        float limit = ((zoneMap.m_width + 1) * 0.5f + radius) * zoneMap.m_scale;
        if (Mathf.Abs(delta.x) > limit || Mathf.Abs(delta.z) > limit) return;
        if (terrain.IsOwner()) Accept(source, cycle, radius);
        else if (net.IsServer() && terrain.GetOwner() != author)
        {
            var recipient = net.GetPeer(terrain.GetOwner());
            if (recipient != null && recipient.IsReady()) recipient.m_rpc.Invoke(Notice, packet);
        }
    }

    private static void Accept(ZDO source, long cycle, int radius)
    {
        if (cycle == 0)
        {
            // The notice precedes vanilla's removal message on the same reliable connection.
            // Only the actual removal of this same owner's crop can spend its soil.
            Removals[source.m_uid] = (source.GetOwner(), Time.realtimeSinceStartup + 10f, radius);
            return;
        }
        var instance = ZNetScene.instance.FindInstance(source.m_uid);
        if (!instance || !instance.TryGetComponent<Pickable>(out var forage) || forage.GetPicked() || forage.GetEnabled != 1) return;
        var receipt = ForageCycles.GetValue(forage, static _ => new LastCycle());
        if (receipt.Cycle == cycle) return;
        receipt.Cycle = cycle;
        Positions.Add((source.GetPosition(), radius));
    }

    [HarmonyPatch(typeof(ZDOMan), "HandleDestroyedZDO")]
    private static class CropRemoved
    {
        private static void Prefix(ZDOMan __instance, ZDOID uid, out (Vector3 Position, int Radius)? __state)
        {
            __state = null;
            if (!Removals.TryGetValue(uid, out var notice)) return;
            Removals.Remove(uid);
            var crop = __instance.GetZDO(uid);
            if (Enabled && crop != null && crop.GetOwner() == notice.Owner && Time.realtimeSinceStartup <= notice.Deadline)
                __state = (crop.GetPosition(), notice.Radius);
        }

        private static void Postfix(ZDOMan __instance, ZDOID uid, (Vector3 Position, int Radius)? __state)
        {
            if (__state.HasValue && __instance.GetZDO(uid) == null) Positions.Add(__state.Value);
        }
    }

    private static void FindMaps(Vector3 position, float scale, int radius)
    {
        Maps.Clear();
        Heightmap.FindHeightmap(position, scale * (radius + 0.5f), Maps);
    }

    private static bool OverlapsFootprint(Heightmap map, Vector3 position, int radius, out int x, out int y)
    {
        map.WorldToVertexMask(position, out x, out y);
        return x >= -radius && x <= map.m_width + radius && y >= -radius && y <= map.m_width + radius;
    }

    private static void Queue(Vector3 position, int radius)
    {
        var primary = Heightmap.FindHeightmap(position);
        // A terrain owner at a seam may only have the neighboring map loaded.
        if (!primary && ZoneSystem.instance) primary = ZoneSystem.instance.m_zonePrefab.GetComponentInChildren<Heightmap>();
        if (!primary) return;
        FindMaps(position, primary.m_scale, radius);
        foreach (var map in Maps)
        {
            if (!OverlapsFootprint(map, position, radius, out int x, out int y)) continue;
            var compiler = TerrainComp.FindTerrainCompiler(map.transform.position);
            if (!compiler || !compiler.IsOwner()) continue;
            if (!Pending.TryGetValue(map, out var cells)) Pending.Add(map, cells = new());
            for (int row = Math.Max(0, y - radius); row <= Math.Min(map.m_width, y + radius); ++row)
            for (int col = Math.Max(0, x - radius); col <= Math.Min(map.m_width, x + radius); ++col)
            {
                var cell = new Vector2i(col, row);
                bool center = col == x && row == y;
                if (center || !cells.ContainsKey(cell)) cells[cell] = center;
            }
        }
        Maps.Clear();
    }

    internal static void Flush()
    {
        if (Removals.Count != 0 && Time.realtimeSinceStartup >= nextExpiryCheck)
        {
            nextExpiryCheck = Time.realtimeSinceStartup + 10f;
            foreach (var pair in Removals)
                if (pair.Value.Deadline < Time.realtimeSinceStartup) Expired.Add(pair.Key);
            foreach (var id in Expired) Removals.Remove(id);
            Expired.Clear();
        }
        if (Positions.Count == 0) return;
        try
        {
            int radius = Radius;
            if (radius < 0 || ZDOMan.instance == null || !ZNetScene.instance) return;
            foreach (var entry in Positions) Queue(entry.Position, Math.Min(radius, entry.Radius));
            foreach (var pair in Pending)
            {
                var map = pair.Key;
                if (!map) continue;
                var compiler = TerrainComp.FindTerrainCompiler(map.transform.position);
                if (!compiler || !compiler.IsOwner()) continue;
                SpecialCells.Clear();
                ExcludeOccupiedCells(map, pair.Value);
                if (pair.Value.Count != 0) Paint(compiler, map, pair.Value.Keys);
            }
        }
        catch (Exception error) { Warn(error); }
        finally { Positions.Clear(); Maps.Clear(); Pending.Clear(); Sectors.Clear(); Objects.Clear(); SpecialCells.Clear(); }
    }

    private static void ExcludeOccupiedCells(Heightmap map, Dictionary<Vector2i, bool> cells)
    {
        // Query only the sectors that contain these texels, once per batch. A border
        // texel can be shared by plants rooted on opposite sides of a zone boundary.
        Sectors.Clear();
        float reach = CuisineCells.Active ? 0f : ValheimCuisineCompat.MarkerSearchRadius;
        if (CuisineCells.Active)
        {
            var kinds = CuisineCells.CellsFor(map);
            if (kinds != null)
            {
                foreach (var cell in cells.Keys)
                    if (kinds[cell.y * (map.m_width + 1) + cell.x] != 0) SpecialCells.Add(cell);
                if (!ValheimCuisineCompat.CanDepleteCuisine)
                    foreach (var cell in SpecialCells) cells.Remove(cell);
            }
        }
        foreach (var cell in cells.Keys)
        {
            var corner = map.VertexMaskToWorld(cell.x, cell.y);
            var min = ZoneSystem.GetZone(corner - new Vector3(reach, 0f, reach));
            var max = ZoneSystem.GetZone(corner + new Vector3(map.m_scale + reach, 0f, map.m_scale + reach));
            for (int z = min.y; z <= max.y; z++)
            for (int x = min.x; x <= max.x; x++)
                Sectors.Add(new Vector2s((short)x, (short)z));
        }
        Objects.Clear();
        foreach (var sector in Sectors) ZDOMan.instance.FindSectorObjects(sector, default, Objects);
        foreach (var state in Objects)
        {
            if (reach > 0 && state.GetPrefab() == ValheimCuisineCompat.MarkerHash)
            {
                // Check the stored disk against each touched texel, including edges on
                // adjacent terrain owners. This also works for unloaded marker objects.
                var at = state.GetPosition();
                float r = state.GetFloat(ValheimCuisineCompat.RadiusKey, 3f);
                map.WorldToVertexMask(at - new Vector3(r, 0f, r), out int left, out int bottom);
                map.WorldToVertexMask(at + new Vector3(r, 0f, r), out int right, out int top);
                for (int row = Math.Max(0, bottom - 1); row <= Math.Min(map.m_width, top + 1); row++)
                for (int col = Math.Max(0, left - 1); col <= Math.Min(map.m_width, right + 1); col++)
                {
                    var tile = new Vector2i(col, row);
                    if (!cells.ContainsKey(tile)) continue;
                    var corner = map.VertexMaskToWorld(col, row);
                    float dx = at.x - Mathf.Clamp(at.x, corner.x, corner.x + map.m_scale);
                    float dz = at.z - Mathf.Clamp(at.z, corner.z, corner.z + map.m_scale);
                    if (dx * dx + dz * dz > r * r) continue;
                    if (ValheimCuisineCompat.CanDepleteCuisine) SpecialCells.Add(tile);
                    else cells.Remove(tile);
                }
                continue;
            }
            map.WorldToVertexMask(state.GetPosition(), out int x, out int y);
            var cell = new Vector2i(x, y);
            if (!cells.TryGetValue(cell, out bool center)) continue;
            var prefab = ZNetScene.instance.GetPrefab(state.GetPrefab());
            if (!prefab) continue;
            if ((prefab.TryGetComponent<Plant>(out var plant) && (!center || plant.m_needCultivatedGround)) ||
                (!center && (state.GetBool(CultivationSystem.PlantedKey) || ScytheHarvestSystem.IsCultivatedPickablePrefab(prefab))))
                cells.Remove(cell);
        }
    }

    private static void Paint(TerrainComp compiler, Heightmap map, Dictionary<Vector2i, bool>.KeyCollection cells)
    {
        TerrainData.CheckLoad(compiler);
        var modified = TerrainData.Modified(compiler);
        var colors = TerrainData.Mask(compiler);
        var settled = TerrainData.SnowSettled?.Invoke(compiler);
        int pitch = map.m_width + 1;
        if (modified == null || colors == null || modified.Length != pitch * pitch || colors.Length != modified.Length ||
            (TerrainData.SnowSettled != null && settled?.Length != modified.Length)) return;
        var bounds = new Bounds();
        int changed = 0;
        var soil = CuisineCells.Active && SpecialCells.Count > 0 ? CuisineCells.Stroke.Begin(compiler) : null;
        foreach (var cell in cells)
        {
            int index = cell.y * pitch + cell.x;
            Color previous = modified[index] ? colors[index] : map.GetPaintMask(cell.x, cell.y);
            if (previous.g <= 0.5f) continue;
            // grass_dark is (0.6, 0.5, 0). Use byte 127 so an 8-bit texture stays
            // below IsCultivated's threshold. Alpha belongs to the existing terrain.
            colors[index] = SpecialCells.Contains(cell)
                ? ValheimCuisineCompat.SpentCuisineColor(previous.a)
                : new Color(0.6f, 127f / 255f, 0f, previous.a);
            modified[index] = true;
            if (settled != null) settled[index] = false;
            if (SpecialCells.Contains(cell)) soil?.Spend(cell.x,cell.y);
            var center = map.VertexMaskToWorld(cell.x, cell.y) + new Vector3(0.5f, 0f, 0.5f) * map.m_scale;
            if (changed++ == 0) bounds.center = center;
            else bounds.Encapsulate(center);
        }
        if (changed == 0) return;
        TerrainData.Operations(compiler)++;
        TerrainData.LastPoint(compiler) = bounds.center;
        TerrainData.LastRadius(compiler) = bounds.extents.magnitude + map.m_scale;
        TerrainData.Save(compiler, false);
        soil?.Commit();
        map.Poke(1, paintOnly: true);
        if (ClutterSystem.instance) ClutterSystem.instance.ResetGrass(bounds.center, TerrainData.LastRadius(compiler));
    }

    internal static void Clear()
    {
        Removals.Clear();
        Positions.Clear();
        ForageCycles = new();
        Pending.Clear();
        SpecialCells.Clear();
        Maps.Clear();
        Objects.Clear();
        Sectors.Clear();
        Expired.Clear();
        nextExpiryCheck = nextWarning = 0f;
    }

    [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.Shutdown))]
    private static class WorldShutdown
    {
        private static void Prefix() { Flush(); Clear(); CuisineCells.EndWorld(); ValheimCuisineCompat.EndWorld(); }
    }
}
