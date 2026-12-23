using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using CraftFrom;
using HarmonyLib;
using UnityEngine;

namespace Groundwork.Tests;

public static partial class NativePlantingProbe
{
    private sealed partial class Fixture
    {
        private static ConfigEntry<bool> Setting(string key) => (ConfigEntry<bool>)Chainloader.PluginInfos["sighsorry.Groundwork"]
            .Instance.Config[new ConfigDefinition("99 - Compatibility", key)];

        private static Type Pov(string name) => Chainloader.PluginInfos["treextr.pathofvalheiman"].Instance.GetType()
            .Assembly.GetType("PassiveTree." + name, true);

        private static void Grant(string name, float amount = 1)
        {
            var progress = AccessTools.PropertyGetter(Pov("Progress"), "Current").Invoke(null, null);
            var stats = AccessTools.PropertyGetter(Pov("Progress"), "Stats").Invoke(progress, null);
            var key = Enum.Parse(Pov("Stat"), name);
            if (name != "AreaPct")
            {
                AccessTools.DeclaredMethod(stats.GetType(), "Add", new[] { Pov("Stat"), typeof(float) })
                    .Invoke(stats, new[] { key, (object)amount });
                return;
            }
            var mod = Pov("Mod");
            var tools = Array.CreateInstance(Pov("Subject"), 1);
            tools.SetValue(Enum.Parse(Pov("Subject"), "Tool"), 0);
            var mods = Array.CreateInstance(mod, 1);
            mods.SetValue(AccessTools.DeclaredMethod(mod, "Over_").Invoke(null, new object[] { key, amount, tools }), 0);
            AccessTools.DeclaredMethod(stats.GetType(), "AddAll", new[] { typeof(IEnumerable<>).MakeGenericType(mod) })
                .Invoke(stats, new object[] { mods });
        }

        private void CheckBroadSowing()
        {
            var gate = Setting("RequirePoVBroadSowing");
            var max = mass.GetNestedType("Progression", System.Reflection.BindingFlags.NonPublic)
                .GetMethod("GetMaxUnlockedPlantCount", Static);
            int Max() => (int)max.Invoke(null, new object[] { Player });
            Check(gate.Value && Max() == 0, "Broad Sowing was not locked");
            gate.Value = false;
            Check(Max() == 25, "Bypass did not unlock 25");
            gate.Value = true;
            Check(Max() == 0, "Restoring the Broad Sowing requirement left a stale unlock");
            var tight = Setting("UsePoVTightBeds");
            var resolve = mass.GetMethod("ResolveSpacing", Static);
            (float Step, float Radius) Spacing(Piece which) => ((float, float))resolve.Invoke(null,
                new object[] { Player, which, which.GetComponent<Plant>(), true });
            var mage = ZNetScene.instance.GetPrefab("sapling_magecap").GetComponent<Piece>();
            var bush = ZNetScene.instance.GetPrefab("RaspberryBush").GetComponent<Piece>();
            var normal = Spacing(piece);
            var forage = Spacing(bush);
            Check(tight.Value && normal == (1f, 0f) && Spacing(mage) == (1f, 0f), "Unexpected locked spacing");
            Grant("PlantCrowding");
            log($"GW_POV Tight Beds carrot={Spacing(piece)} magecap={Spacing(mage)} raspberry={Spacing(bush)}");
            Check(Max() == 0 && Spacing(piece).Step == 0.5f && Spacing(mage).Step == 0.5f && Spacing(bush) == forage,
                "Tight Beds should affect crops independently of Broad Sowing and leave YAML forage unchanged");
            tight.Value = false;
            Check(Spacing(piece) == normal, "Disabling Tight Beds retained dense spacing");
            tight.Value = true;
            var tune = AccessTools.DeclaredMethod(Pov("Tunables"), "TestSet");
            try
            {
                tune.Invoke(null, new object[] { "crowding.spacing", 0.75f });
                Check(Spacing(piece).Step == 0.75f && Spacing(mage).Step == 0.75f, "Live tuning broke matching row spacing");
            }
            finally { tune.Invoke(null, new object[] { "crowding.spacing", null }); }
            Grant("MassPlant");
            Check(Max() == 25 && !(bool)AccessTools.PropertyGetter(Pov("MassPlant"), "Allowed").Invoke(null, null),
                "Broad Sowing did not unlock only Groundwork");
        }

        private static Vector3 FindBed(Heightmap.Biome biome)
        {
            // World seeds vary. Use dry ground away from a heightmap biome boundary.
            var world = WorldGenerator.instance;
            int start = biome == Heightmap.Biome.Mistlands ? 6208 : 128;
            return Enumerable.Range(0, 4096).Select(i => new Vector3(start + (i % 32) * 64, 0, (i / 32 - 64) * 64))
                .First(p => world.GetBiome(p) == biome && world.GetHeight(p) > 40f &&
                    world.GetBiome(p + new Vector3(-32, 0, -32)) == biome && world.GetBiome(p + new Vector3(32, 0, -32)) == biome &&
                    world.GetBiome(p + new Vector3(-32, 0, 32)) == biome && world.GetBiome(p + new Vector3(32, 0, 32)) == biome &&
                    Mathf.Abs(world.GetHeight(p + Vector3.right * 4) - world.GetHeight(p)) < 2f);
        }

        private IEnumerator CheckMagecapBed()
        {
            var origin = PrepareBed(FindBed(Heightmap.Biome.Mistlands));
            Player.transform.position = origin;
            AccessTools.Field(typeof(Player), "m_stamina").SetValue(Player, 200f);
            piece = ZNetScene.instance.GetPrefab("sapling_magecap").GetComponent<Piece>();
            input = piece.m_resources.Single().m_resItem;
            Add(Bag, 10);
            Invalidate();
            Check(Player.SetSelectedPiece(piece), "Cannot select Magecap");
            AccessTools.DeclaredMethod(typeof(Player), "SetupPlacementGhost").Invoke(Player, null);
            mass.GetMethod("EnsureActivePlantSelection", Static).Invoke(null, new object[] { Player, piece });
            var grid = mass.GetField("_gridPlantingMode", Static);
            var previous = grid.GetValue(null);
            grid.SetValue(null, true);
            try
            {
                TerrainGhost(Player);
                var ghost = (GameObject)AccessTools.Field(typeof(Player), "m_placementGhost").GetValue(Player);
                ghost.transform.position += Vector3.right * 0.4f;
                mass.GetMethod("TrySnapPlacementGhost", Static).Invoke(null, new object[] { Player });
                Check(ghost.transform.position.x == origin.x + 2.5f, "Single Magecap did not snap to the half-metre grid");
                mass.GetField("_selectedPlantCount", Static).SetValue(null, 10);
                Player.TryPlacePiece(piece);
                var batch = mass.GetField("_sharedPlantingBatch", Static);
                var pending = new[] { batch.GetValue(null) };
                var valid = mass.GetMethod("ValidateSharedPlanting", Static);
                Check(pending[0] != null && (bool)valid.Invoke(null, pending), "No pending Magecap payment");
                var tight = Setting("UsePoVTightBeds");
                try
                {
                    tight.Value = false;
                    Check(!(bool)valid.Invoke(null, pending), "Pending CraftFrom request ignored the spacing change");
                }
                finally { tight.Value = true; }
                float deadline = Time.realtimeSinceStartup + 5f;
                while (batch.GetValue(null) != null && Time.realtimeSinceStartup < deadline) yield return null;
                var crops = Resources.FindObjectsOfTypeAll<Plant>().Where(p => Utils.GetPrefabName(p.gameObject) == piece.name &&
                    Vector3.Distance(p.transform.position, origin) < 10f && p.GetComponent<ZNetView>() is ZNetView view && view.IsValid())
                    .Select(p => p.gameObject).ToArray();
                spawned.AddRange(crops);
                log($"GW_POV Tight Beds Mistlands magecaps={crops.Length} left={Count()}");
                Check(crops.Length == 10 && Count() == 0, "Magecap 2x5 bed was incomplete");
                Check(crops.Select(p => p.transform.position.x).Distinct().Count() == 5 &&
                    crops.Select(p => p.transform.position.z).Distinct().Count() == 2, "Expected two rows of five Magecaps");
                CheckTightBedsCrops(crops);
            }
            finally { grid.SetValue(null, previous); }
        }

        private void CheckTightBedsCrops(GameObject[] crops)
        {
            Physics.SyncTransforms();
            Vector2 Point(GameObject obj) => new(obj.transform.position.x, obj.transform.position.z);
            var distances = crops.Select(a => crops.Where(b => b != a).Min(b => Vector2.Distance(Point(a), Point(b)))).ToArray();
            log($"GW_POV Tight Beds {piece.name} nearest={distances.Min()}..{distances.Max()}");
            Check(distances.All(d => Mathf.Abs(d - 0.5f) < 0.001f), "CraftFrom spacing differs from the unlocked grid");
            foreach (var obj in crops)
            {
                var crop = obj.GetComponent<Plant>();
                float crowd = (float)AccessTools.DeclaredMethod(Pov("Credit"), "Bonus").Invoke(null,
                    new object[] { obj.GetComponent<ZNetView>(), "crowd" });
                crop.UpdateHealth(20d);
                Check(crowd > 0 && crop.GetStatus() == Plant.Status.Healthy,
                    $"Crowding credit={crowd} status={crop.GetStatus()}");
            }
        }

        private int StoredCount()
        {
            var inventory = new Inventory("saved", null, Box.GetWidth(), Box.GetHeight());
            inventory.Load(new ZPackage(State(Chest).GetByteArray(ZDOVars.s_items)));
            return inventory.CountItems(input.m_itemData.m_shared.m_name);
        }

        private static Piece target;
        private static float radius;
        private static void ObservePiece(Piece piece) { if (creating) target = piece; }
        private static void ObserveRaise(float __1) { if (creating) radius = __1; }
        private static void ObservePaint(TerrainOp.Settings __2) { if (creating) radius = __2.m_paintRadius; }

        internal IEnumerator PovTerrain(bool paint = false)
        {
            yield return null;
            var gate = Setting("RequirePoVToolArea");
            string action = paint ? "cultivate_v2" : "raise_v2";
            Check(gate.Value, "No default terrain gate");
            Check(ObjectDB.instance.TryGetTerrainOp(action, out var terrain), "No terrain prefab " + action);
            piece = terrain.GetComponent<Piece>();
            var at = point + Vector3.right * 2f;
            var map = Heightmap.FindHeightmap(at);
            if (!map) map = Spawn(ZoneSystem.instance.m_zonePrefab, ZoneSystem.GetZonePos(ZoneSystem.GetZone(at))).GetComponentInChildren<Heightmap>();
            map.Poke();
            var compiler = TerrainComp.FindTerrainCompiler(map.transform.position);
            if (!compiler) { compiler = map.GetAndCreateTerrainCompiler(); spawned.Add(compiler.gameObject); }
            int Ops() => (int)AccessTools.Field(typeof(TerrainComp), "m_operations").GetValue(compiler);
            float Height()
            {
                map.Regenerate();
                Check(map.GetWorldHeight(at, out float y), "No terrain at the target");
                return y;
            }
            var origin = point;
            origin.y = Height();
            Player.transform.position = origin;
            Player.GetComponent<Rigidbody>().isKinematic = true;
            AccessTools.Field(typeof(Character), "m_swimTimer").SetValue(Player, 1f);
            SpawnChest(origin + Vector3.back);
            var bench = piece.m_craftingStation ? Spawn(piece.m_craftingStation.gameObject, origin + Vector3.back * 3f).GetComponent<CraftingStation>() : null;
            yield return null;
            if (bench) Player.AddKnownStation(bench);
            input = ObjectDB.instance.GetItemPrefab(paint ? "Cultivator" : "Hoe").GetComponent<ItemDrop>();
            Add(Bag, 1);
            var tool = Bag.GetAllItems().Single();
            input = ObjectDB.instance.GetItemPrefab("Stone").GetComponent<ItemDrop>();
            Add(Box, 45);
            ((HashSet<string>)AccessTools.Field(typeof(Player), "m_knownRecipes").GetValue(Player)).Add(piece.m_name);
            Check(Player.EquipItem(tool) && Player.SetSelectedPiece(piece), "Cannot select " + action);
            AccessTools.DeclaredMethod(typeof(Player), "SetupPlacementGhost").Invoke(Player, null);
            Hud.CloseBuildUi();
            var show = AccessTools.Method(typeof(Hud), "SetupPieceInfo");
            void Quote(int available, int amount)
            {
                show.Invoke(Hud.instance, new object[] { piece });
                Check(API.TryGetBuildingRequirement(Player, piece, 0, out int stock, out int need, out bool canPay) &&
                    need == amount && stock == available && canPay == (available >= amount),
                    $"Unexpected CraftFrom preview {stock}/{need}, expected {available}/{amount}");
            }
            if (!paint)
            {
                gate.Value = false;
                try
                {
                    Quote(0, 13);
                    log("GW_POV Tool gate off, CraftFrom building chest locked");
                }
                finally { gate.Value = true; }
            }
            Grant("ChestsBuilding");
            Invalidate();
            fixturePatches.Patch(AccessTools.Method(typeof(Player), "UpdatePlacementGhost"),
                prefix: new HarmonyMethod(typeof(Fixture), nameof(TerrainGhost)));
            fixturePatches.Patch(AccessTools.Method(typeof(Player), "PlacePiece"),
                prefix: new HarmonyMethod(typeof(Fixture), nameof(ObservePiece)) { priority = Priority.Last });
            fixturePatches.Patch(AccessTools.Method(typeof(TerrainComp), paint ? "PaintCleared" : "RaiseTerrain"),
                prefix: new HarmonyMethod(typeof(Fixture), paint ? nameof(ObservePaint) : nameof(ObserveRaise)));
            var placement = AccessTools.DeclaredMethod(typeof(Player), "UpdatePlacement");
            void Click(float range, int stone)
            {
                int previous = Count(), ops = Ops();
                Quote(previous, stone);
                float height = Height();
                origin.y = height;
                Player.transform.position = origin;
                target = null;
                radius = 0;
                AccessTools.Field(typeof(Player), "m_stamina").SetValue(Player, 100f);
                AccessTools.Field(typeof(Player), "m_lastToolUseTime").SetValue(Player, -9999f);
                AccessTools.Field(typeof(Player), "m_placePressedTime").SetValue(Player, Time.time);
                placement.Invoke(Player, new object[] { true, 0.016f });
                float delta = Height() - height;
                log($"GW_POV target={target?.name} radius={radius} stone={previous}->{Count()} stored={StoredCount()} height={delta:F3} ops={Ops()-ops}");
                Check(target == piece && Mathf.Abs(radius - range) < 0.001f && Count() == previous - stone &&
                    StoredCount() == Count() && Ops() == ops + 1 && (paint ? map.IsCultivated(at) : Mathf.Abs(delta - 1f) < 0.01f),
                    "Terrain operation or payment mismatch");
                Check(API.TryGetBuildingRequirement(Player, piece, 0, out int stock, out int need, out _) &&
                    need == stone && stock == Count(), "CraftFrom quote mismatch");
            }
            creating = true;
            try
            {
                if (paint)
                {
                    float original = terrain.m_settings.m_paintRadius;
                    Check(!map.IsCultivated(at), "The target was already cultivated");
                    Grant("AreaPct", 0.2f);
                    Click((original + 5f) / 2f, 2);
                    gate.Value = false;
                    Click(5f, 2);
                    yield break;
                }
                Click(2f, 2);
                Grant("AreaPct", 0.1f);
                Click(2.75f, 4);
                Grant("AreaPct", 0.1f);
                Click(3.5f, 7);
                gate.Value = false;
                Click(5f, 13);
                gate.Value = true;
                Click(3.5f, 7);
                // Outside a Groundwork placement PoV must still be allowed to replace the prefab.
                var arguments = new object[] { Player, piece };
                AccessTools.DeclaredMethod(Pov("PickaxeDigArea+PlaceSoil"), "Prefix").Invoke(null, arguments);
                Check(((Piece)arguments[1]).name == "raise_v2_pt20", "PoV soil selection was suppressed globally");
                Grant("AreaPct", 0.1f);
                Quote(12, 10);
                Grant("AreaPct", 0.1f);
                Quote(12, 13);
            }
            finally { creating = false; gate.Value = true; TerrainModifier.SetTriggerOnPlaced(false); }
        }

        internal IEnumerator PovSeeds()
        {
            var gate = Setting("RequirePoVCuttings");
            var seeds = mass.Assembly.GetType("Groundwork.CultivationSeedSystem", true);
            var requestSeed = seeds.GetMethod("RequestedSeed", Static);
            var harvest = seeds.GetMethod("OnHarvest", Static);
            Pickable Bush(int offset) => Spawn(ZNetScene.instance.GetPrefab("RaspberryBush"), point + Vector3.right * offset).GetComponent<Pickable>();
            var berry = Bush(1);
            int RequestSeed() => (int)requestSeed.Invoke(null, new object[] { berry.GetComponent<ZNetView>() });
            var api = mass.Assembly.GetType("Groundwork.CultivationSeedCatalog", true);
            var visit = (Action<Action<string, string, float, float, float, bool>>)api.GetMethod("VisitHarvestSeeds")
                .CreateDelegate(typeof(Action<Action<string, string, float, float, float, bool>>));
            bool? Requirement()
            {
                bool? required = null;
                visit((plant, item, wild, planted, multiplier, needsNode) => { if (plant == "RaspberryBush") required = needsNode; });
                return required;
            }
            int Drops() => UnityEngine.Object.FindObjectsByType<ItemDrop>(FindObjectsSortMode.None)
                .Count(i => Utils.GetPrefabName(i.gameObject) == "GW_SeedRaspberry");
            int start = Drops();
            Check(gate.Value && Requirement() == true && RequestSeed() == 0, "Locked Cuttings requested a seed");
            void Pick(int expected)
            {
                berry.Interact(Player, false, false);
                Check(berry.GetPicked() && State(berry).GetLong("Groundwork_HarvestRevisionV1") == 1 && Drops() == start + expected,
                    $"Unexpected harvest picked={berry.GetPicked()} seeds={Drops() - start}, expected {expected}");
            }
            Pick(0);
            berry = Bush(2);
            gate.Value = false;
            int seed = RequestSeed();
            Check(Requirement() == false && seed == "GW_SeedRaspberry".GetStableHashCode(), "Bypass did not select the Groundwork seed");
            gate.Value = true;
            harvest.Invoke(null, new object[] { berry, seed, false, 0f });
            Check(Drops() == start && RequestSeed() == 0, "Stale ungated seed request was accepted");
            gate.Value = false;
            Pick(1);
            berry = Bush(3);
            gate.Value = true;
            Grant("Cuttings");
            Check(RequestSeed() == seed, "Unlock did not enable the reward");
            Pick(2);
            log("GW_POV Cuttings locked=0 stale=0 unlocked=1 bypass=1");
            yield break;
        }
    }
}
