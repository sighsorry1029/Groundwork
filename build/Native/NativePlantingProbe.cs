using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using CraftFrom;
using HarmonyLib;
using Splatform;
using UnityEngine;

namespace Groundwork.Tests;

// Explicitly invoked after the CFC suite in the named disposable Unity server.
// This assembly is a test helper, not a BepInEx plugin or a user-game deployment.
public static partial class NativePlantingProbe
{
    private const string IsolatedFolder = "cfc-native-1811a1283c5f4280bbf426b5f45694b2";
    private const long UnresponsiveOwner = 71941928802L;
    private static bool creating;
    private static readonly IDistributionPlatform HeadlessIdentity = new FixturePlatform();
    private static readonly Func<ZDO, bool> IsCheated = (Func<ZDO, bool>)Delegate.CreateDelegate(typeof(Func<ZDO, bool>),
        AccessTools.DeclaredMethod(typeof(Player).Assembly.GetType("CheatUtils", true), "IsCheated", new[] { typeof(ZDO) }));

    private static void SupplyHeadlessIdentity(ref IDistributionPlatform __result)
    {
        if (creating && __result == null) __result = HeadlessIdentity;
    }

    private sealed class FixturePlatform : IDistributionPlatform
    {
        public Platform Platform => new("GroundworkTest");
        public ILocalUser LocalUser { get; } = new FixtureUser();
        public IUIProvider UIProvider => null;
        public IPrivilegeProvider PrivilegeProvider => null;
        public IHardwareInfoProvider HardwareInfoProvider => null;
        public IPerformanceCharacteristicsProvider PerformanceCharacteristicsProvider => null;
        public IPLMProvider PLMProvider => null;
        public ISaveDataProvider SaveDataProvider => null;
        public IRelationsProvider RelationsProvider => null;
        public IAchievementManager AchievementManager => null;
        public IMatchmakingProvider MatchmakingProvider => null;
        public IAuthenticationProvider AuthenticationProvider => null;
        public IInputDeviceManager InputDeviceManager => null;
        public IPreferencesProvider PreferencesProvider => null;
        public IActivityProvider ActivityProvider => null;
        public void Update() { }
        public void Dispose() { }
        public void InitializeAsync(PlatformConfiguration configuration, AsyncOperationCompletedHandler completed) => completed?.Invoke(true);
    }

    private sealed class FixtureUser : ILocalUser
    {
        public string DisplayName => "Isolated Groundwork fixture";
        public PlatformUserID PlatformUserID => new(new Platform("GroundworkTest"), "isolated");
        public bool IsSignedIn => true;
        public string Locale => "en";
        public event SignedInHandler SignedIn { add { } remove { } }
    }

    public static IEnumerator Run(Action<string> log)
    {
        var root = new System.IO.DirectoryInfo(Paths.GameRootPath);
        var args = Environment.GetCommandLineArgs();
        int save = Array.IndexOf(args, "-savedir");
        bool pov = root.Name == "Server" && root.Parent?.Name == "runtime" && root.Parent.Parent?.Name == "GameTest" &&
            args.Contains("-gw-pov") && args.Contains("-cfc-groundwork-only") && save >= 0 && save + 1 < args.Length &&
            new System.IO.DirectoryInfo(args[save + 1]).Parent?.Parent?.FullName == System.IO.Path.Combine(root.Parent.Parent.FullName, "saves") &&
            ZNet.instance && ZNet.instance.IsDedicated() && ZNet.instance.IsServer() && !Player.m_localPlayer;
        if (!pov && !string.Equals(root.Name, IsolatedFolder, StringComparison.OrdinalIgnoreCase))
        {
            log("GW_CFC_SKIPPED requires the named isolated Unity runtime");
            yield break;
        }
        float deadline = Time.realtimeSinceStartup + 120f;
        while ((!ZNetScene.instance || !Game.instance || !Game.instance.m_playerPrefab || !ObjectDB.instance || !ZoneSystem.instance) &&
               Time.realtimeSinceStartup < deadline) yield return new WaitForSecondsRealtime(0.5f);
        if (!ZNetScene.instance || !Game.instance || !ObjectDB.instance)
        {
            log("GW_CFC_FAIL world not ready");
            yield break;
        }
        var cases = new (string Name, Func<Fixture, IEnumerator> Test)[]
        {
            ("InventoryPaymentKeepsMassPlantingPreview", f => f.SharedPlantingPreview(false)),
            ("ChangedAimCancelsPendingMassPlanting", f => f.SharedPlantingPreview(true)),
            ("SingleBlueberryUsesOneSeed", f => f.SharedPlantingPreview(false, singleForage: true)),
            ("ChangedCountCancelsPendingSinglePlanting", f => f.SharedPlantingPreview(true, singleForage: true)),
            ("OriginalPlacePieceCommitsExactCreatedPlants", NativeCreation),
            ("SecondFailureRetainsFirstPlantAndPayment", PartialFailure),
            ("ExceptionAfterReceiptRetainsPlantAndPayment", AfterReceiptFailure),
            ("CancelBeforeSecondUnitRetainsFirstOnly", PartialCancellation),
            ("CancelWhileAwaitingOwnerCreatesNoPlant", PendingCancellation),
            ("FertilizerHotbar", f => f.FertilizerHotbar()),
            ("SoilAtMaturity", f => f.SoilAtMaturity()),
            ("SoilFootprint", f => f.SoilFootprint()),
            ("CultivatorMenuHint", f => f.CultivatorMenuHint()),
            ("TerrainAlternativeCosts", f => f.TerrainAlternativeCosts()),
            ("CuisineSoils", f => f.CuisineSoils()),
            ("CuisineOverlayGeometry", f => f.CuisineOverlayGeometry()),
            ("AdaptivePieceDescription", f => f.AdaptivePieceDescription()),
            ("CultivationSeedRecipes", f => f.CultivationSeedRecipes()),
            ("ForageSeedRefunds", f => f.ForageSeedRefunds())
        };
        if (pov) cases = new (string Name, Func<Fixture, IEnumerator> Test)[]
        {
            ("PoVToolArea", f => f.PovTerrain()),
            ("PoVCultivator", f => f.PovTerrain(paint: true)),
            ("PoVCuttings", f => f.PovSeeds()),
            ("PoVBroadSowing", f => f.SharedPlantingPreview(false, pov: true))
        };
        int passed = 0;
        bool hasCraftFrom = Chainloader.PluginInfos.ContainsKey("sighsorry.CraftFrom");
        foreach (var test in cases)
        {
            if (!hasCraftFrom && test.Name != "TerrainAlternativeCosts" && test.Name != "CuisineSoils" && test.Name != "AdaptivePieceDescription" && test.Name != "CuisineOverlayGeometry") continue;
            if (test.Name == "CuisineSoils" && !Chainloader.PluginInfos.ContainsKey("XutzBR.ValheimCuisine")) continue;
            Fixture fixture = null;
            IEnumerator steps = null;
            Exception failure = null;
            try
            {
                if (pov && !hasCraftFrom) throw new InvalidOperationException("CraftFrom is required");
                fixture = new Fixture(log);
                fixture.Initialize();
                if (pov) fixture.Player.enabled = false;
                steps = test.Test(fixture);
            }
            catch (Exception error) { failure = error; }
            var stack = new Stack<IEnumerator>();
            if (failure == null) stack.Push(steps);
            while (stack.Count > 0 && failure == null)
            {
                bool moved = false;
                object current = null;
                try { moved = stack.Peek().MoveNext(); if (moved) current = stack.Peek().Current; }
                catch (Exception error) { failure = error; }
                if (failure != null) break;
                if (!moved) { (stack.Pop() as IDisposable)?.Dispose(); continue; }
                if (current is IEnumerator nested) { stack.Push(nested); continue; }
                yield return current;
            }
            while (stack.Count > 0) (stack.Pop() as IDisposable)?.Dispose();
            try { fixture?.Dispose(); }
            catch (Exception error) { failure = failure ?? error; }
            if (failure != null) { log($"GW_CFC_FAIL {test.Name} after {passed}: {failure}"); if (!pov) yield break; continue; }
            passed++;
            log("GW_CFC_PASS " + test.Name);
        }
        if (pov && passed != cases.Length) { log("GW_POV_FAILED"); yield break; }
        log($"GW_CFC_SUITE_PASS {passed} native planting groups; no real client login/input simulation");
    }

    private static IEnumerator NativeCreation(Fixture f)
    {
        f.Add(f.Bag, 1);
        f.Add(f.Box, 1, cheated: true);
        Check(f.Available(2) == 2, "Optional API preview did not combine bag and chest");
        var result = f.Request(2, (index, receipt) => f.Create(index, receipt));
        yield return result.Wait();
        Check(result.Count == 2 && f.Outputs.Count == 2 && f.Bag.NrOfItems() == 0 && f.Box.NrOfItems() == 0,
            "Two created crops were not charged exactly once");
        Check(f.Outputs.Select(State).Select(zdo => zdo.m_uid).Distinct().Count() == 2,
            "Creation proof did not refer to distinct actual network crops");
        Check(!IsCheated(State(f.Outputs[0])) && IsCheated(State(f.Outputs[1])),
            "Chest cheated provenance was lost before PlacePiece");
        Check(!API.GetCurrentMaterialCheated(), "Material provenance escaped its callback scope");
    }

    private static IEnumerator PartialFailure(Fixture f)
    {
        f.Add(f.Box, 3);
        var result = f.Request(3, (index, receipt) =>
        {
            if (index == 1) throw new InvalidOperationException("GW fixture before second creation");
            f.Create(index, receipt);
        });
        yield return result.Wait();
        Check(result.Count == 1 && f.Outputs.Count == 1 && f.Count() == 2 && f.Rollbacks == 1,
            "A second pre-creation failure refunded the already-created first crop");
    }

    private static IEnumerator AfterReceiptFailure(Fixture f)
    {
        f.Add(f.Box, 3);
        var result = f.Request(3, (index, receipt) => f.Create(index, receipt, throwAfter: true));
        yield return result.Wait();
        Check(result.Count == 1 && result.Status == "interrupted" && f.Outputs.Count == 1 && f.Count() == 2 && f.Rollbacks == 0,
            "A later PlacePiece callback failure refunded a receipted crop");
    }

    private static IEnumerator PartialCancellation(Fixture f)
    {
        f.Add(f.Box, 3);
        bool valid = true;
        var result = f.Request(3, (index, receipt) => { f.Create(index, receipt); valid = false; }, () => valid);
        yield return result.Wait();
        Check(result.Count == 1 && f.Outputs.Count == 1 && f.Count() == 2,
            "Context cancellation after one crop did not retain only the first payment");
    }

    private static IEnumerator PendingCancellation(Fixture f)
    {
        f.Add(f.Box, 2);
        f.RemoteOwner();
        var result = f.Request(2, (index, receipt) => f.Create(index, receipt));
        Check(result.Calls == 0 && f.Outputs.Count == 0 && f.Count() == 2,
            "Native planting ran before owner synchronization");
        result.Token.Dispose();
        result.Token.Dispose();
        yield return result.Wait();
        State(f.Chest).SetOwner(ZNet.GetUID());
        yield return null;
        Check(result.Count == 0 && result.Calls == 1 && result.Status == "cancelled" && f.Outputs.Count == 0 && f.Count() == 2,
            "A cancelled pending planting request resumed after a late owner change");
    }

    private sealed class Result
    {
        internal int Calls;
        internal int Count;
        internal string Status;
        internal IDisposable Token;
        internal void Complete(int count, string status) { Calls++; Count = count; Status = status; }
        internal IEnumerator Wait()
        {
            float deadline = Time.realtimeSinceStartup + 5f;
            while (Calls == 0 && Time.realtimeSinceStartup < deadline) yield return null;
            Check(Calls == 1, "Material operation did not complete exactly once");
        }
    }

    private sealed partial class Fixture : IDisposable
    {
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly Action<string> log;
        private readonly Harmony fixturePatches = new("Groundwork.NativeTests.HeadlessIdentity");
        private readonly List<GameObject> spawned = new();
        private readonly List<IDisposable> requests = new();
        private readonly Player oldPlayer = Player.m_localPlayer;
        private readonly bool oldLocalExists = Player.m_localPlayerExists;
        private readonly bool oldHudEnabled = MessageHud.instance && MessageHud.instance.enabled;
        private readonly bool oldSceneEnabled = ZNetScene.instance && ZNetScene.instance.enabled;
        private readonly Vector3 point = new(700f, 150f, 700f);
        private Type mass;
        private Type pendingType;
        private Type compatibility;
        private Type catalog;
        private Type authority;
        private FieldInfo pendingField;
        private MethodInfo request;
        private Action<Action, Func<bool>, Action> execute;
        private float? oldRange;
        private bool remote;
        private HashSet<long> participants;
        private bool addedParticipant;
        private Plant plant;
        private Piece piece;
        private ItemDrop input;
        internal Player Player;
        internal Container Chest;
        internal Inventory Bag => Player.GetInventory();
        internal Inventory Box => Chest.GetInventory();
        internal readonly List<GameObject> Outputs = new();
        internal int Rollbacks;

        internal Fixture(Action<string> log) => this.log = log;
        internal void Initialize()
        {
            Check(Chainloader.PluginInfos.TryGetValue("sighsorry.Groundwork", out var info), "Groundwork plugin was not loaded");
            var assembly = info.Instance.GetType().Assembly;
            if (Chainloader.PluginInfos.ContainsKey("sighsorry.CraftFrom")) InitializeCraftFrom(assembly);
            // Keep synthetic fixtures outside the streamed player zones alive
            // during completion/owner-wait frames; native ZDO/inventory/RPC code
            // still runs. Restore the original scene flag after every case.
            ZNetScene.instance.enabled = false;
            var prefab = ZNetScene.instance.m_prefabs.FirstOrDefault(p => p && p.GetComponent<Piece>() && p.GetComponent<Plant>() &&
                p.GetComponent<Piece>().m_resources?.Length == 1 && p.GetComponent<Piece>().m_resources[0].m_amount == 1 &&
                p.GetComponent<Piece>().m_resources[0].m_resItem);
            Check(prefab, "No single-resource original Plant prefab is available");
            piece = prefab.GetComponent<Piece>();
            plant = prefab.GetComponent<Plant>();
            input = piece.m_resources[0].m_resItem;
            Player = Spawn(Game.instance.m_playerPrefab, point).GetComponent<Player>();
            Player.SetPlayerID(Game.instance.GetPlayerProfile().GetPlayerID(), "GW CFC fixture");
            Player.SetLocalPlayer();
            Bag.RemoveAll();
            if (MessageHud.instance) MessageHud.instance.enabled = false;
            SpawnChest(point + Vector3.forward);
            if (catalog != null) Invalidate();
            fixturePatches.Patch(AccessTools.DeclaredPropertyGetter(typeof(PlatformManager), nameof(PlatformManager.DistributionPlatform)),
                postfix: new HarmonyMethod(typeof(NativePlantingProbe), nameof(SupplyHeadlessIdentity)));
            log("GW_CFC_PLATFORM synthetic local identity only inside fixture PlacePiece; original creation, creator writes and effects retained");
            log("GW_CFC_PREFAB " + prefab.name + " resource=" + input.name);
        }

        private void SpawnChest(Vector3 position)
        {
            Chest = Spawn(ZNetScene.instance.GetPrefab("piece_chest_wood"), position).GetComponent<Container>();
            State(Chest).Set(ZDOVars.s_creator, Player.GetPlayerID());
            Chest.m_checkGuardStone = false;
            Chest.m_privacy = Container.PrivacySetting.Public;
            Box.RemoveAll();
        }

        private void InitializeCraftFrom(Assembly assembly)
        {
            compatibility = assembly.GetType("Groundwork.CraftFromCompatSystem", true);
            Check(Equals(compatibility.GetMethod("ValidateContract", Static).Invoke(null, null), true), "Groundwork's material contract is not active");
            foreach (MethodInfo target in new[]
            {
                AccessTools.DeclaredMethod(typeof(Player), nameof(Player.HaveRequirements), new[] { typeof(Piece), typeof(Player.RequirementMode) }),
                AccessTools.DeclaredMethod(typeof(Player), nameof(Player.PlacePiece), new[] { typeof(Piece), typeof(Vector3), typeof(Quaternion), typeof(bool), typeof(bool) })
            })
                Check(Harmony.GetPatchInfo(target)?.Transpilers.Any(p => p.PatchMethod.DeclaringType == compatibility) == true,
                    "Groundwork's native " + target.Name + " material hook was not installed");
            mass = assembly.GetType("Groundwork.MassPlantingSystem", true);
            pendingType = mass.GetNestedType("PendingPlantPlacement", BindingFlags.NonPublic);
            pendingField = mass.GetField("_pendingPlantPlacement", Static);
            request = compatibility.GetMethod("Request", Static);
            execute = (Action<Action, Func<bool>, Action>)Delegate.CreateDelegate(typeof(Action<Action, Func<bool>, Action>), compatibility.GetMethod("ExecutePlacement", Static));
            catalog = typeof(API).Assembly.GetType("CraftFrom.ChestCatalog", true);
            authority = typeof(API).Assembly.GetType("CraftFrom.ChestAuthority", true);
        }

        private GameObject Spawn(GameObject prefab, Vector3 position)
        {
            var created = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity);
            spawned.Add(created);
            return created;
        }

        internal void Add(Inventory inventory, int amount, bool cheated = false)
        {
            ((HashSet<string>)AccessTools.DeclaredField(typeof(Player), "m_knownMaterial").GetValue(Player)).Add(input.m_itemData.m_shared.m_name);
            var item = input.m_itemData.Clone();
            item.m_dropPrefab = input.gameObject;
            item.m_stack = amount;
            item.m_worldLevel = (byte)Game.m_worldLevel;
            item.m_cheated = cheated;
            Check(inventory.AddItem(item), "Could not seed native inventory");
        }

        internal int Available(int maximum) => (int)compatibility.GetMethod("Available", Static).Invoke(null, new object[] { Player, piece, maximum });
        internal int Count() => Box.CountItems(input.m_itemData.m_shared.m_name) + Bag.CountItems(input.m_itemData.m_shared.m_name);

        internal Result Request(int maximum, Action<int, Action> apply, Func<bool> valid = null)
        {
            var result = new Result();
            result.Token = (IDisposable)request.Invoke(null, new object[] { Player, piece, maximum, valid ?? (() => true), apply,
                (Action<int>)(_ => Rollbacks++), (Action<int, string>)result.Complete });
            requests.Add(result.Token);
            return result;
        }

        internal void Create(int index, Action receipt, bool throwAfter = false)
        {
            Vector3 position = point + Vector3.right * (4f + index * 3f);
            object pending = Activator.CreateInstance(pendingType, Instance | BindingFlags.Public, null,
                new object[] { plant ? plant.m_name : piece.name, !plant, position, Quaternion.identity }, null);
            bool committed = false;
            Action commit = () =>
            {
                if (committed) return;
                var created = (GameObject)pendingType.GetField("Created", Instance).GetValue(pending);
                Check(created && State(created) != null, "Receipt preceded a real network crop");
                Check(!API.GetCurrentMaterialCheated() || PlayerProfile.s_bypassCheatChecks || IsCheated(State(created)),
                    "Cheated source provenance was not written before receipt and later PlacePiece callbacks");
                receipt();
                committed = true;
                pendingType.GetField("MaterialCommitted", Instance).SetValue(pending, true);
            };
            pendingType.GetField("CommitMaterial", Instance).SetValue(pending, commit);
            pendingField.SetValue(null, pending);
            creating = true;
            try
            {
                bool cheated = (bool)compatibility.GetProperty("CurrentMaterialCheated", Static).GetValue(null);
                execute(() =>
                {
                    Player.PlacePiece(piece, position, Quaternion.identity, doAttack: false, cheated: cheated);
                    if (throwAfter) throw new InvalidOperationException("GW fixture after native creation receipt");
                }, () => (bool)pendingType.GetField("Consumed", Instance).GetValue(pending), commit);
            }
            catch (Exception error)
            {
                log("GW_CFC_CREATE_EXCEPTION " + error);
                throw;
            }
            finally
            {
                pendingField.SetValue(null, null);
                creating = false;
                TerrainModifier.SetTriggerOnPlaced(false);
                var created = (GameObject)pendingType.GetField("Created", Instance).GetValue(pending);
                if (created)
                {
                    spawned.Add(created);
                    if (committed) Outputs.Add(created);
                    else ZNetScene.instance.Destroy(created);
                }
                Check(!committed || created && State(created) != null, "Receipt has no matching native network crop");
            }
        }

        // Supply a valid raycast result on the headless fixture. Keep the native
        // placement, payment and all provider patches on those methods intact.
        private static bool TerrainGhost(Player __instance)
        {
            if (!creating || __instance != Player.m_localPlayer) return true;
            var ghost = (GameObject)AccessTools.Field(typeof(Player), "m_placementGhost").GetValue(__instance);
            ghost.SetActive(true);
            ghost.transform.position = __instance.transform.position + Vector3.right * 2f;
            AccessTools.Field(typeof(Player), "m_placementStatus").SetValue(__instance, Player.PlacementStatus.Valid);
            return false;
        }

        private Vector3 PrepareBed(Vector3 site)
        {
            var map = Heightmap.FindHeightmap(site);
            if (!map) map = Spawn(ZoneSystem.instance.m_zonePrefab, ZoneSystem.GetZonePos(ZoneSystem.GetZone(site))).GetComponentInChildren<Heightmap>();
            map.Poke(0, true);
            var compiler = TerrainComp.FindTerrainCompiler(map.transform.position);
            if (!compiler) { compiler = map.GetAndCreateTerrainCompiler(); spawned.Add(compiler.gameObject); }
            var till = new TerrainOp.Settings { m_paintCleared = true, m_paintType = TerrainModifier.PaintType.Cultivate,
                m_paintRadius = 8f, m_paintStrength = 1f };
            AccessTools.DeclaredMethod(typeof(TerrainComp), "DoOperation").Invoke(compiler, new object[] { site, Vector3.zero, till });
            map.Poke(0, true);
            Check(ZoneSystem.instance.GetGroundHeight(site, out float height), "No ground for the mass planting fixture");
            return new Vector3(site.x, height, site.z);
        }

        internal IEnumerator SharedPlantingPreview(bool cancel, bool singleForage = false, bool pov = false)
        {
            // Let destruction of the previous fixture's colliders finish before the next click.
            yield return null;
            var site = cancel ? point + Vector3.left * 12f : point;
            if (singleForage)
            {
                // Berry bushes cannot be placed underwater. Find dry ground on any fixture world seed.
                var start = site + Vector3.forward * 12f;
                site = Enumerable.Range(0, 100).Select(i => start + new Vector3(i % 10, 0, i / 10) * 64f)
                    .First(p => WorldGenerator.instance.GetHeight(p + Vector3.right * 2f) > 40f);
            }
            var origin = PrepareBed(pov ? FindBed(Heightmap.Biome.Meadows) : site);
            Player.enabled = false; // Hold the headless player's aim still while CraftFrom processes the request.
            Player.transform.position = origin;
            piece = ZNetScene.instance.GetPrefab(singleForage ? "BlueberryBush" : "sapling_carrot").GetComponent<Piece>();
            input = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>();
            Add(Bag, 1);
            var tool = Bag.GetAllItems().Single();
            input = piece.m_resources.Single().m_resItem;
            Add(Bag, 2);
            if (cancel || pov)
            {
                // CraftFrom indexes chests by their position at creation.
                SpawnChest(origin + Vector3.back * 2f);
                int stored = singleForage ? 2 : 1;
                Bag.RemoveItem(input.m_itemData.m_shared.m_name, stored);
                Add(Box, stored);
                if (cancel) RemoteOwner();
            }
            Invalidate();
            if (!pov) Player.GetSkills().CheatRaiseSkill("Farming", 100, false);
            Check(Player.EquipItem(tool) && Player.SetSelectedPiece(piece), "Could not select " + piece.name);
            AccessTools.DeclaredMethod(typeof(Player), "SetupPlacementGhost").Invoke(Player, null);
            Hud.CloseBuildUi();
            if (pov) CheckBroadSowing();
            mass.GetMethod("EnsureActivePlantSelection", Static).Invoke(null, new object[] { Player, piece });
            var selection = mass.GetField("_selectedPlantCount", Static);
            if (!singleForage) selection.SetValue(null, 5);
            fixturePatches.Patch(AccessTools.Method(typeof(Player), "UpdatePlacementGhost"),
                prefix: new HarmonyMethod(typeof(Fixture), nameof(TerrainGhost)));
            var batch = mass.GetField("_sharedPlantingBatch", Static);
            var ghostField = AccessTools.Field(typeof(Player), "m_placementGhost");
            var original = (GameObject)ghostField.GetValue(Player);
            GameObject[] Crops() => Resources.FindObjectsOfTypeAll<Piece>().Select(p => p.gameObject)
                .Where(p => Utils.GetPrefabName(p) == piece.name && Vector3.Distance(p.transform.position, origin) < 10f &&
                    p.GetComponent<ZNetView>() is ZNetView view && view.IsValid()).ToArray();
            var before = Crops().Select(p => State(p).m_uid).ToHashSet();
            var menuInstance = AccessTools.Field(typeof(Menu), "m_instance");
            var previousMenu = Menu.instance;
            creating = true;
            try
            {
                // The dedicated fixture has no user who can dismiss its startup menu.
                menuInstance.SetValue(null, null);
                Check((bool)mass.GetMethod("CanUsePlantingControls", Static).Invoke(null, new object[] { Player }),
                    $"Planting controls unavailable: place={Player.InPlaceMode()} build={Hud.IsPieceSelectionVisible()} radial={Hud.InRadial()} inventory={InventoryGui.IsVisible()} menu={Menu.IsVisible()} console={Console.IsVisible()}");
                Check(Available(2) == 2, "CraftFrom must see both seeds before the click");
                if (pov) Check((bool)mass.GetMethod("UsesSharedMaterials", Static).Invoke(null, new object[] { Player, piece }),
                    $"No shared planting path, count={selection.GetValue(null)} noCost={Player.NoCostCheat()}");
                Player.TryPlacePiece(piece);
                Check(batch.GetValue(null) != null, "Click did not enter the Groundwork shared planting path");
                if (cancel)
                {
                    var valid = mass.GetMethod("ValidateSharedPlanting", Static);
                    var pending = new[] { batch.GetValue(null) };
                    Check(State(Chest).GetOwner() == UnresponsiveOwner && Count() == 2 &&
                        (bool)valid.Invoke(null, pending), "The request was not valid while waiting for the chest");
                    if (singleForage) selection.SetValue(null, 5);
                    else original.transform.position += Vector3.forward;
                    Check(!(bool)valid.Invoke(null, pending), "Changing the planting selection or aim kept a pending payment valid");
                    mass.GetMethod("UpdateInput", Static).Invoke(null, new object[] { Player });
                    State(Chest).SetOwner(ZNet.GetUID());
                }
                float deadline = Time.realtimeSinceStartup + 5f;
                while (batch.GetValue(null) != null && Time.realtimeSinceStartup < deadline) yield return null;
                yield return null;
                var created = Crops().Where(p => !before.Contains(State(p).m_uid)).ToArray();
                spawned.AddRange(created);
                if (pov) log($"GW_POV planting seeds=2->{Count()} newCrops={created.Length} stored={StoredCount()}");
                if (pov) Check(StoredCount() == 0, "The chest still contains the planted seed");
                int expected = cancel ? 0 : singleForage ? 1 : 2;
                Check(batch.GetValue(null) == null && Count() == 2 - expected &&
                    created.Select(p => State(p).m_uid).Distinct().Count() == expected,
                    $"Unexpected planting outcome: {Count()} seeds left and {created.Length} new crops");
                if (pov) CheckTightBedsCrops(created);
                if (!cancel) Check(!ReferenceEquals(original, ghostField.GetValue(Player)),
                    "The deferred inventory preview was never refreshed");
                if (pov) yield return CheckMagecapBed();
            }
            finally
            {
                mass.GetMethod("CancelSharedPlanting", Static).Invoke(null, null);
                menuInstance.SetValue(null, previousMenu);
                creating = false;
                TerrainModifier.SetTriggerOnPlaced(false);
            }
        }

        internal IEnumerator TerrainAlternativeCosts()
        {
            var instance = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance;
            var plugin = instance.GetType();
            var apply = plugin.GetMethod("ApplyYamlText", Static);
            string path = (string)plugin.GetField("TerrainToolsYamlFilePath", Static).GetValue(null);
            string original = System.IO.File.ReadAllText(path);
            void Reload(string yaml)
            {
                System.IO.File.WriteAllText(path, yaml);
                AccessTools.DeclaredMethod(plugin, "ReloadLocalYaml").Invoke(instance, null);
            }
            var table = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces;
            Piece Find(string name) => table.m_pieces.Single(p => p.name == name).GetComponent<Piece>();
            var ground = Find("cultivate_v2");
            var other = Find("replant_v2");
            var resin = ObjectDB.instance.GetItemPrefab("Resin").GetComponent<ItemDrop>();
            var bones = ObjectDB.instance.GetItemPrefab("BoneFragments").GetComponent<ItemDrop>();
            var known = (HashSet<string>)AccessTools.Field(typeof(Player), "m_knownMaterial").GetValue(Player);
            var opened = new List<GameObject>();
            var addStack = AccessTools.DeclaredMethod(typeof(Inventory), "AddItem",
                new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(int), typeof(int), typeof(bool) });
            void AddAt(Inventory inventory, ItemDrop prefab, int amount, int x, int y)
            {
                var item = prefab.m_itemData.Clone();
                item.m_dropPrefab = prefab.gameObject;
                item.m_stack = amount;
                item.m_worldLevel = (byte)Game.m_worldLevel;
                known.Add(item.m_shared.m_name);
                Check((bool)addStack.Invoke(inventory, new object[] { item, amount, x, y, false }), "Could not add inventory stack at the given slot");
            }
            int Count(Inventory inventory, ItemDrop item) => inventory.CountItems(item.m_itemData.m_shared.m_name);
            void Click()
            {
                creating = true;
                try
                {
                    AccessTools.Field(typeof(Player), "m_lastToolUseTime").SetValue(Player, -9999f);
                    AccessTools.Field(typeof(Player), "m_placePressedTime").SetValue(Player, Time.time);
                    AccessTools.Method(typeof(Player), "UpdatePlacement").Invoke(Player, new object[] { true, 0.016f });
                }
                finally { creating = false; TerrainModifier.SetTriggerOnPlaced(false); }
            }
            IEnumerator Refresh()
            {
                yield return new WaitForSecondsRealtime(0.35f);
                // Exercise the same selection and drawing path as the build HUD.
                AccessTools.Method(typeof(Hud), "SetupPieceInfo").Invoke(Hud.instance, new object[] { ground });
            }
            try
            {
                const string choices = "Cultivator:\n  cultivate_v2: &rule\n    cost: !or\n      Resin: 3\n      BoneFragments: 2\n      Pukeberries: 1\n      RottenMeat: 1\n  replant_v2: *rule\n";
                Reload(choices);
                Reload("Cultivator:\n  cultivate_v2:\n    cost:\n      or: {Coal: 1}\n");
                var synced = plugin.GetField("_syncedTerrainToolsYaml", Static).GetValue(null);
                Check((string)synced.GetType().GetProperty("Value").GetValue(synced) == choices &&
                    ground.m_resources.Single().m_resItem == resin, "Rejected nested or replaced the live or advertised terrain price");
                Check(ground.m_resources.Length == 1 && other.m_resources.Length == 1, "Aliased alternative fee became free");
                var tool = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>();
                AddAt(Bag, tool, 1, 7, 0);
                AddAt(Bag, resin, 3, 0, 1);
                AddAt(Bag, bones, 1, 4, 0);
                AddAt(Bag, bones, 1, 5, 1);
                Check(Player.EquipItem(Bag.GetAllItems().Single(i => i.m_dropPrefab == tool.gameObject)) &&
                      Player.SetSelectedPiece(ground), "Could not select Cultivate");
                AccessTools.Method(typeof(Player), "SetupPlacementGhost").Invoke(Player, null);
                fixturePatches.Patch(AccessTools.Method(typeof(Player), "UpdatePlacementGhost"),
                    prefix: new HarmonyMethod(typeof(Fixture), nameof(TerrainGhost)));
                Hud.CloseBuildUi();
                yield return Refresh();
                Check(ground.m_resources.Single().m_resItem == bones, "An affordable later inventory row won over the first slot");
                var panel = Hud.instance.m_requirementItems[0].transform.parent;
                // The dedicated fixture has no interactive camera to open SelectedInfo.
                for (var node = panel; node != null; node = node.parent)
                    if (!node.gameObject.activeSelf) { opened.Add(node.gameObject); node.gameObject.SetActive(true); }
                AccessTools.Method(typeof(Hud), "SetupPieceInfo").Invoke(Hud.instance, new object[] { ground });
                var overlay = panel.parent.Find("Groundwork_TerrainAlternatives");
                var card = overlay?.GetChild(0);
                var border = card?.Find("Selected cost");
                Check(overlay && overlay.gameObject.activeInHierarchy && border && border.gameObject.activeSelf &&
                    card.Find("res_icon").GetComponent<UnityEngine.UI.Image>().sprite == bones.m_itemData.GetIcon() &&
                    overlay.GetComponentsInChildren<TMPro.TMP_Text>().Count(t => t.text == Localization.instance.Localize("$groundwork_cost_or")) == 3 &&
                    border.childCount == 4 && ((RectTransform)border.GetChild(0)).sizeDelta.x == 2f,
                    "HUD did not show the payable material first with its border and three localized separators");
                Click();
                Check(Count(Bag, bones) == 0 && Count(Bag, resin) == 3, "Bag payment changed the other material or charged incorrectly");
                Bag.RemoveItem(resin.m_itemData.m_shared.m_name, 2);
                AddAt(Box, resin, 2, 0, 0);
                AddAt(Box, bones, 2, 1, 0);
                if (catalog != null) Invalidate();
                yield return Refresh();
                bool storage = Chainloader.PluginInfos.ContainsKey("sighsorry.CraftFrom") || Chainloader.PluginInfos.ContainsKey("Azumatt.AzuCraftyBoxes");
                if (!storage)
                {
                    Check(!Player.HaveRequirements(ground, Player.RequirementMode.CanBuild), "Vanilla counted inaccessible chest stock");
                    Click();
                    Check(Count(Bag, resin) == 1 && Count(Box, resin) == 2, "An unaffordable vanilla attempt spent material");
                    yield break;
                }
                Check(ground.m_resources.Single().m_resItem == resin, "Chest fallback did not follow YAML order");
                Click();
                Check(Count(Bag, resin) == 0 && Count(Box, resin) == 0 && Count(Box, bones) == 2,
                    "Split payment failed or charged the second chest candidate");
                yield return Refresh();
                Check(ground.m_resources.Single().m_resItem == bones, "Chest-only candidate was not selected");
                Click();
                Check(Count(Box, bones) == 0, "Chest-only payment failed");
                AddAt(Bag, resin, 1, 0, 0);
                AddAt(Box, bones, 1, 0, 0);
                if (catalog != null) Invalidate();
                yield return Refresh();
                Check(!Player.HaveRequirements(ground, Player.RequirementMode.CanBuild), "Different materials were combined");
                Check(!border.gameObject.activeSelf, "HUD highlighted an unaffordable material");
                Click();
                Check(Count(Bag, resin) == 1 && Count(Box, bones) == 1, "An unaffordable placement consumed material");
                apply.Invoke(null, new object[] { "Cultivator:\n  cultivate_v2:\n    cost: !or {Resin: 3, BoneFragments: 2}\n    range: {enabled: true, min: 1, max: 8, default: 8, materialCostFactor: 1}\n" });
                Check(ground.m_resources.Single().m_amount > 3, "Alternative cost did not scale with the selected terrain radius");
                apply.Invoke(null, new object[] { "Cultivator:\n  cultivate_v2:\n    cost: !or {}\n" });
                Check(!Player.HaveRequirements(ground, Player.RequirementMode.CanBuild) && !Player.TryPlacePiece(ground), "Empty alternatives allowed free terrain");
                apply.Invoke(null, new object[] { "Cultivator:\n  cultivate_v2:\n    cost: {Resin: 3, BoneFragments: 2}\n" });
                Check(ground.m_resources.Length == 2 && !Player.HaveRequirements(ground, Player.RequirementMode.CanBuild), "Flat cost stopped requiring both materials");
                apply.Invoke(null, new object[] { "Cultivator:\n  cultivate_v2:\n    cost: {}\n" });
                Check(ground.m_resources.Length == 0 && Player.HaveRequirements(ground, Player.RequirementMode.CanBuild), "Explicit free cost was blocked");
            }
            finally
            {
                foreach (var node in opened) if (node) node.SetActive(false);
                Reload(original);
            }
        }
        internal IEnumerator CultivationSeedRecipes()
        {
            var path = System.IO.Path.Combine(Paths.ConfigPath, "Groundwork", "cultivation.yml");
            string original = System.IO.File.ReadAllText(path);
            var table = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces;
            var raspberry = ZNetScene.instance.GetPrefab("RaspberryBush");
            var seed = ObjectDB.instance.GetItemPrefab("GW_SeedRaspberry").GetComponent<ItemDrop>();
            var claims = mass.Assembly.GetType("Groundwork.CultivationSeedSystem", true).GetMethod("ClaimsPickable", Static);
            var blocks = mass.Assembly.GetType("Groundwork.CultivationSystem", true).GetMethod("BlocksPlacement", Static);
            var catalogApi = mass.Assembly.GetType("Groundwork.CultivationSeedCatalog", true);
            var revision = (Func<object>)Delegate.CreateDelegate(typeof(Func<object>), catalogApi.GetMethod("GetRevision"));
            var visit = (Action<Action<string, string, float, float, float, bool>>)catalogApi.GetMethod("VisitHarvestSeeds")
                .CreateDelegate(typeof(Action<Action<string, string, float, float, float, bool>>));
            var config = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance.Config;
            var multiplier = config[new BepInEx.Configuration.ConfigDefinition("4 - Plants and Foraging", "Seed Chance Multiplier At Farming 100")];
            var enableYaml = config[new BepInEx.Configuration.ConfigDefinition("4 - Plants and Foraging", "Enable Cultivation YAML")];
            var originalMultiplier = multiplier.BoxedValue;
            var originalToggle = enableYaml.BoxedValue;
            var reload = mass.Assembly.GetType("Groundwork.GrowthOverrideSystem", true).GetMethod("ReloadFromDiskAndSync", Static);
            var requiresCuttings = Chainloader.PluginInfos.ContainsKey("treextr.pathofvalheiman");
            List<(string Plant, string Seed, float Wild, float Planted, float Multiplier, bool Cuttings)> Catalog()
            {
                var rows = new List<(string, string, float, float, float, bool)>();
                visit((plant, item, wild, farmed, factor, node) => rows.Add((plant, item, wild, farmed, factor, node)));
                return rows;
            }
            void CheckSeedCost()
            {
                var costs = raspberry.GetComponent<Piece>().m_resources;
                Check(table.m_pieces.Count(p => p == raspberry) == 1 && costs.Length == 1 &&
                    costs[0].m_resItem == seed && costs[0].m_amount == 1 && !costs[0].m_recover,
                    "Expected one non-refundable raspberry seed per planting");
            }
            IEnumerator Until(Func<bool> ready)
            {
                float deadline = Time.realtimeSinceStartup + 6f;
                while (!ready() && Time.realtimeSinceStartup < deadline) yield return new WaitForSecondsRealtime(0.1f);
                Check(ready(), "Cultivation YAML did not update the menu");
            }
            CheckSeedCost();
            var planted = Spawn(raspberry, point + Vector3.right * 2);
            var state = State(planted);
            state.Set("Groundwork.Cultivation.Planted", true);
            var pick = planted.GetComponent<Pickable>();
            bool Claimed() => (bool)claims.Invoke(null, new object[] { pick });
            try
            {
                Check(Claimed(), "Enabled species was missing its default seed claim");
                var first = revision();
                var berry = Catalog().Single(row => row.Plant == raspberry.name);
                Check(berry == (raspberry.name, seed.gameObject.name, 0.01f, 0.0025f, (float)originalMultiplier, requiresCuttings),
                    "The public catalog did not describe the default raspberry harvest");
                Check(first != null && ReferenceEquals(first, revision()), "Reading the catalog invalidated the published revision");
                System.IO.File.WriteAllText(path, "- prefab: RaspberryBush\n  plantable: false\n  seedDropChance: 1, 1\n");
                yield return Until(() => !table.m_pieces.Contains(raspberry));
                Check(!Claimed() && State(planted) == state && state.GetBool("Groundwork.Cultivation.Planted") &&
                    (bool)blocks.Invoke(null, new object[] { planted.GetComponent<Piece>() }),
                    "Disabling a species must release its drop, block stale placement and retain the saved plant");
                Check(!ReferenceEquals(first, revision()) && Catalog().Count == 0 && ObjectDB.instance.GetItemPrefab(seed.gameObject.name),
                    "The catalog retained a disabled source whose seed prefab still exists");
                System.IO.File.WriteAllText(path, "- prefab: RaspberryBush\n  resources: ['MissingModIngredient, 9']\n");
                yield return Until(() => table.m_pieces.Contains(raspberry));
                CheckSeedCost();
                Check(Claimed(), "Omitted plantable and chances must restore the raspberry seed claim");

                var restored = revision();
                System.IO.File.WriteAllText(path, "- prefab: RaspberryBush\n  seedDropChance: 0.4, 0\n- prefab: Pickable_Mushroom\n  seedDropChance: 0, 0\n");
                yield return Until(() => !ReferenceEquals(restored, revision()));
                var changed = revision();
                berry = Catalog().Single();
                Check(berry == (raspberry.name, seed.gameObject.name, 0.4f, 0f, (float)originalMultiplier, requiresCuttings),
                    "The catalog lost a wild-only source or exposed a zero-probability source");
                multiplier.BoxedValue = (float)originalMultiplier == 3f ? 4f : 3f;
                Check(!ReferenceEquals(changed, revision()) && Catalog().Single().Multiplier == (float)multiplier.BoxedValue,
                    "A live Farming multiplier change left the catalog stale");
                var active = revision();
                enableYaml.SetSerializedValue("Off");
                Check(!ReferenceEquals(active, revision()) && Catalog().Count == 0 && !Claimed(),
                    "Disabling cultivation left an active harvest or Codex source");
            }
            finally
            {
                System.IO.File.WriteAllText(path, original);
                multiplier.BoxedValue = originalMultiplier;
                enableYaml.BoxedValue = originalToggle;
                reload.Invoke(null, null);
            }
        }

        internal IEnumerator ForageSeedRefunds()
        {
            var plugin = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance;
            var toggle = plugin.Config[new BepInEx.Configuration.ConfigDefinition("4 - Plants and Foraging", "Return Planted Forage Seed")];
            var initial = toggle.BoxedValue;
            Check(initial.ToString() == "On", "Seed refunds should default to On");
            var bush = ZNetScene.instance.GetPrefab("RaspberryBush");
            piece = bush.GetComponent<Piece>();
            plant = null;
            input = piece.m_resources.Single().m_resItem;
            string key = "Groundwork.Cultivation.PaidSeed";
            int hash = input.name.GetStableHashCode();
            int count = 0;
            BepInEx.Configuration.ConfigEntry<bool> externalSeed = null;
            if (Chainloader.PluginInfos.TryGetValue("radamanto.Plantations", out var plantations))
                externalSeed = (BepInEx.Configuration.ConfigEntry<bool>)plantations.Instance.GetType()
                    .GetField("CE_RD_RaspberryBush_VanillaSeedDropEnabled").GetValue(null);
            bool previousProvider = externalSeed?.Value ?? false;
            GameObject PlantFromBag(bool direct = false)
            {
                Vector3 pos = point + Vector3.right * ++count;
                var pending = Activator.CreateInstance(pendingType, Instance | BindingFlags.Public, null,
                    new object[] { bush.name, true, pos, Quaternion.identity }, null);
                pendingField.SetValue(null, direct ? null : pending);
                creating = true;
                try { Player.PlacePiece(piece, pos, Quaternion.identity, doAttack: false); }
                finally { creating = false; pendingField.SetValue(null, null); TerrainModifier.SetTriggerOnPlaced(false); }
                var created = direct
                    ? UnityEngine.Object.FindObjectsByType<Pickable>(FindObjectsSortMode.None)
                        .Single(p => Vector3.Distance(p.transform.position, pos) < 0.02f && State(p) != null).gameObject
                    : (GameObject)pendingType.GetField("Created", Instance).GetValue(pending);
                spawned.Add(created);
                return created;
            }
            ItemDrop[] Drops() => UnityEngine.Object.FindObjectsByType<ItemDrop>(FindObjectsSortMode.None)
                .Where(d => Utils.GetPrefabName(d.gameObject) == input.name && Vector3.Distance(d.transform.position, point) < 20f).ToArray();
            var send = AccessTools.DeclaredMethod(typeof(ZDOMan), "SendDestroyed");
            void Flush() => send.Invoke(ZDOMan.instance, null);
            void Uproot(GameObject go)
            {
                go.GetComponent<Piece>().DropResources();
                ZNetScene.instance.Destroy(go);
                Flush();
            }
            try
            {
                Add(Bag, 2);
                var first = PlantFromBag(direct: true);
                var second = PlantFromBag();
                Check(State(first).GetInt(key) == 0 && State(second).GetInt(key) == 0, "Unpaid creation recorded a seed");
                Player.ConsumeResources(new[] { new Piece.Requirement { m_resItem = input, m_amount = 1 } }, 0);
                Player.ConsumeResources(piece.m_resources, 0);
                Check(State(first).GetInt(key) == hash && State(second).GetInt(key) == hash && Count() == 0, "Batch seed charges were not recorded");
                var id = State(first).m_uid;
                var saved = new ZPackage();
                State(first).Serialize(saved);
                Uproot(first);
                var destroy = AccessTools.DeclaredMethod(typeof(ZDOMan), "HandleDestroyedZDO");
                destroy.Invoke(ZDOMan.instance, new object[] { id });
                // Simulate a late ZDOData replay after removal, including the original paid-seed receipt.
                var recreate = AccessTools.DeclaredMethod(typeof(ZDOMan), "CreateNewZDO", new[] { typeof(ZDOID), typeof(Vector3), typeof(int) });
                var replay = (ZDO)recreate.Invoke(ZDOMan.instance, new object[] { id, point, bush.name.GetStableHashCode() });
                saved.SetPos(0);
                replay.Deserialize(saved);
                Check(replay.GetInt(key) == hash, "Replay fixture lost the serialized payment");
                destroy.Invoke(ZDOMan.instance, new object[] { id });
                Check(Drops().Length == 1 && Drops()[0].m_itemData.m_stack == 1, "Repeated removal did not return exactly one seed");
                toggle.BoxedValue = Enum.Parse(initial.GetType(), "Off");
                Uproot(second);
                Check(Drops().Length == 1, "Turning refunds off at removal still paid a seed");

                Add(Box, 1, cheated: true);
                var result = Request(1, (index, receipt) => Create(index, receipt));
                yield return result.Wait();
                var chestPlant = Outputs.Single();
                Check(result.Count == 1 && Count() == 0 && State(chestPlant).GetInt(key) == hash,
                    "Planting while refunds were off did not retain the paid chest seed");
                toggle.BoxedValue = initial;
                if (externalSeed != null)
                {
                    externalSeed.Value = !previousProvider;
                    float deadline = Time.realtimeSinceStartup + 5f;
                    while (piece.m_resources[0].m_resItem == input && Time.realtimeSinceStartup < deadline)
                        yield return new WaitForSecondsRealtime(0.1f);
                    Check(piece.m_resources[0].m_resItem != input, "Plantations did not switch seed providers");
                }
                var damage = chestPlant.GetComponent<Destructible>();
                Check(damage, "RaspberryBush is missing its vanilla damage handler");
                damage.DestroyNow();
                Flush();
                Check(Drops().Length == 2 && (PlayerProfile.s_bypassCheatChecks || Drops().Any(d => d.m_itemData.m_cheated)),
                    "Damage destruction lost the seed or its cheated provenance");

                Uproot(Spawn(bush, point));
                var unpaid = PlantFromBag();
                Player.ConsumeResources(piece.m_resources, 0);
                Uproot(unpaid);
                Check(Drops().Length == 2, "Wild or unpaid forage produced a refund");

                var previousFrame = PlantFromBag(direct: true);
                yield return null;
                var originalSeed = input;
                try
                {
                    input = piece.m_resources[0].m_resItem;
                    Add(Bag, 1);
                    Player.ConsumeResources(piece.m_resources, 0);
                    Check(Count() == 0 && State(previousFrame).GetInt(key) == 0, "A later seed expenditure paid for an earlier free plant");
                }
                finally { input = originalSeed; }
                Uproot(previousFrame);

                // Exercise the original client send/flush methods with controlled pending updates.
                // The isolated server has no second peer, so this checks queue ordering only.
                var manager = ZDOMan.instance;
                var server = AccessTools.DeclaredField(typeof(ZNet), "m_isServer");
                var changes = (HashSet<ZDOID>)AccessTools.DeclaredField(typeof(ZDOMan), "m_clientChangeQueue").GetValue(manager);
                var waiting = State(Spawn(bush, point));
                var ready = State(Spawn(bush, point));
                var waitingId = waiting.m_uid;
                var readyId = ready.m_uid;
                waiting.Set(key, hash);
                ready.Set(key, hash);
                manager.DestroyZDO(waiting);
                manager.DestroyZDO(ready);
                changes.Add(waitingId);
                server.SetValue(ZNet.instance, false);
                try
                {
                    Flush();
                    Check(manager.GetZDO(waitingId) != null && manager.GetZDO(readyId) == null,
                        "Client sent an unsynced refund before its state or blocked an unrelated deletion");
                    changes.Remove(waitingId);
                    AccessTools.DeclaredMethod(typeof(ZDOMan), "FlushClientObjects").Invoke(manager, null);
                    Check(manager.GetZDO(waitingId) == null, "Client logout lost a pending, replicated removal");
                }
                finally { server.SetValue(ZNet.instance, true); changes.Remove(waitingId); }
            }
            finally
            {
                toggle.BoxedValue = initial;
                if (externalSeed != null) externalSeed.Value = previousProvider;
                spawned.AddRange(Drops().Select(drop => drop.gameObject));
            }
        }

        internal IEnumerator CultivatorMenuHint()
        {
            var menu = Hud.instance.m_buildUi;
            var plugin = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance;
            var prefabs = plugin.Config[new BepInEx.Configuration.ConfigDefinition("4 - Plants and Foraging", "Natural Pickable Removal Prefabs")];
            var oldPrefabs = prefabs.BoxedValue;
            var binding = ZInput.instance.GetButtonDef("Remove");
            string oldBinding = binding.DisplayNameOverride;
            try
            {
                var tool = Bag.AddItem("Cultivator", 1, 1, 0, 0L, "", false);
                Check(tool != null && Player.EquipItem(tool, false), "Could not equip the cultivator");
                prefabs.BoxedValue = "";
                yield return null;
                yield return null;
                menu.OpenBuildMenu();
                var header = menu.transform.Find("bar/SelectionWindow/TabContainer");
                var hint = header.Find("Groundwork_CultivatorMenuHint");
                Check(hint && hint.gameObject.activeInHierarchy, "Cultivator tip missing from the original build menu");
                var label = hint.GetComponentInChildren<TMPro.TextMeshProUGUI>();
                var icon = hint.GetComponentInChildren<UnityEngine.UI.Image>();
                string planted = Localization.instance.Localize("$groundwork_uproot_hint");
                string wild = Localization.instance.Localize("$groundwork_uproot_hint_wild");
                Check(label.enabled && label.text == planted && icon.enabled && icon.sprite.name == "mouse3_icon",
                    "Default remove binding did not use the middle-click sprite and planted-only tip");
                Canvas.ForceUpdateCanvases();
                var navKey = header.Find("InputHelp/MK hints/Right/Text").GetComponent<TMPro.TMP_Text>();
                navKey.ForceMeshUpdate(true);
                float navHeight = navKey.textBounds.size.y;
                var iconRect = icon.GetPixelAdjustedRect();
                float iconScale = Mathf.Min(iconRect.width / icon.sprite.rect.width, iconRect.height / icon.sprite.rect.height);
                float visibleMouseHeight = iconScale * icon.sprite.textureRect.height;
                Check(navHeight > 0f && label.fontSize > navKey.fontSize && visibleMouseHeight > navHeight,
                    "The uproot text and middle-click icon must both be larger than the menu navigation letters");
                var iconBox = icon.rectTransform;
                Check(label.rectTransform.TransformPoint(label.rectTransform.rect.min).x >= iconBox.TransformPoint(iconBox.rect.max).x,
                    "Uproot text overlaps the enlarged mouse icon");
                prefabs.BoxedValue = "Pickable_Thistle";
                yield return null;
                yield return null;
                Check(label.text == wild, "Open menu did not show enabled wild targets");
                label.ForceMeshUpdate();
                Check(!label.isTextTruncated && label.preferredWidth <= label.rectTransform.rect.width &&
                    label.preferredHeight <= label.rectTransform.rect.height, "The longer uproot hint does not fit in the menu header");
                prefabs.BoxedValue = "";
                yield return null;
                yield return null;
                Check(label.text == planted, "An empty allowlist still advertised wild removal");
                binding.DisplayNameOverride = "F8";
                menu.OpenBuildMenu();
                Check(!icon.enabled && label.text.Contains("F8") && label.text.Contains(planted), "Reassigned remove binding kept the mouse icon");
                var previousInput = (ZInput.InputSource)AccessTools.Field(typeof(ZInput), "s_inputSwitchingMode").GetValue(null);
                try
                {
                    ZInput.SetInputSwitchingMode(ZInput.InputSource.GamepadOnly);
                    yield return null;
                    yield return null;
                    string padKey = ZInput.instance.GetBoundKeyString("JoyRemove", true);
                    Check(padKey.Contains("<sprite") && label.text.Contains(padKey) && !icon.enabled,
                        "Switching to gamepad did not show the active controller's remove glyph");
                }
                finally
                {
                    ZInput.SetInputSwitchingMode(ZInput.InputSource.KeyboardMouseOnly);
                    ZInput.SetInputSwitchingMode(previousInput);
                }
                var tabs = header.Find("Tabs").gameObject;
                tabs.SetActive(true);
                try
                {
                    yield return null;
                    yield return null;
                    Check(!label.enabled && !icon.enabled, "Tip overlapped the category tabs");
                }
                finally { tabs.SetActive(false); }
                menu.Close();
                Check(!hint.gameObject.activeInHierarchy && header.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true).Contains(label),
                    "Reopening the menu replaced the hint or closing left it visible");
            }
            finally
            {
                binding.DisplayNameOverride = oldBinding;
                prefabs.BoxedValue = oldPrefabs;
                menu.Close();
            }
        }

        internal IEnumerator SoilAtMaturity()
        {
            var plugin = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance;
            var setting = plugin.Config[new BepInEx.Configuration.ConfigDefinition("4 - Plants and Foraging", "Deplete Soil On Maturity")];
            var previous = setting.BoxedValue;
            var position = point + Vector3.right * 200f;
            var map = Heightmap.FindHeightmap(position);
            if (!map)
            {
                var center = ZoneSystem.GetZonePos(ZoneSystem.GetZone(position));
                map = Spawn(ZoneSystem.instance.m_zonePrefab, center).GetComponentInChildren<Heightmap>();
            }
            map.Poke();
            bool hasCompiler = TerrainComp.FindTerrainCompiler(map.transform.position);
            var compiler = map.GetAndCreateTerrainCompiler();
            if (!hasCompiler) spawned.Add(compiler.gameObject);
            var cultivate = new TerrainOp.Settings { m_paintCleared = true, m_paintType = TerrainModifier.PaintType.Cultivate, m_paintStrength = 1f, m_paintRadius = 2f, m_halfOffset = false };
            var carrot = ZNetScene.instance.GetPrefab("sapling_carrot");
            void Till()
            {
                AccessTools.DeclaredMethod(typeof(TerrainComp), "DoOperation").Invoke(compiler, new object[] { position, Vector3.zero, cultivate });
                map.Poke(0, true);
                Check(map.IsCultivated(position), "Vanilla cultivation did not prepare the soil");
            }
            void FinishFrame()
            {
                AccessTools.DeclaredMethod(typeof(ZDOMan), "SendDestroyed").Invoke(ZDOMan.instance, null);
                mass.Assembly.GetType("Groundwork.SoilDepletion", true).GetMethod("Flush", Static).Invoke(null, null);
                map.Poke(0, true);
            }
            try
            {
                Till();
                setting.BoxedValue = Enum.Parse(setting.SettingType, "Off");
                Spawn(carrot, position).GetComponent<Plant>().Grow();
                FinishFrame();
                Check(map.IsCultivated(position), "Disabled soil depletion changed terrain");
                setting.SetSerializedValue("On");
                Check(Convert.ToInt32(setting.BoxedValue) == 1 && setting.GetSerializedValue() == "On",
                    "Existing On configuration did not round-trip as the single-cell mode");
                var first = Spawn(carrot, position).GetComponent<Plant>();
                var second = Spawn(carrot, position + Vector3.right * 0.1f).GetComponent<Plant>();
                var settled = (bool[])AccessTools.DeclaredField(typeof(TerrainComp), "m_snowSettled")?.GetValue(compiler);
                map.WorldToVertexMask(position, out int col, out int row);
                int cell = row * (map.m_width + 1) + col;
                int neighbor = cell + (col < map.m_width ? 1 : -1);
                if (settled != null) settled[cell] = settled[neighbor] = true;
                first.Grow();
                FinishFrame();
                Check(map.IsCultivated(position), "Growing crop lost its shared soil");
                Check(settled == null || settled[cell], "Protected soil lost its settled snow state");
                second.Grow();
                FinishFrame();
                Check(!map.IsCultivated(position) && map.IsCultivated(position + Vector3.forward * map.m_scale),
                    "Maturity must consume exactly the sampled soil cell");
                Check(settled == null || (!settled[cell] && settled[neighbor]), "Depletion did not invalidate snow on exactly the painted cell");

                var bush = Spawn(ZNetScene.instance.GetPrefab("RaspberryBush"), position).GetComponent<Pickable>();
                bush.m_respawnTimeMinutes = 0.01f;
                void EmptyBush()
                {
                    bush.SetPicked(true);
                    long ticks = ZNet.instance.GetTime().AddSeconds(-10).Ticks;
                    State(bush).Set(ZDOVars.s_pickedTime, ticks);
                    AccessTools.Field(typeof(Pickable), "m_pickedTime").SetValue(bush, ticks);
                }
                void UpdateBush() => AccessTools.DeclaredMethod(typeof(Pickable), "UpdateRespawn").Invoke(bush, null);
                EmptyBush();
                string pendingHint = Localization.instance.Localize("$groundwork_forage_regrowth_pending");
                Check(bush.GetHoverText().Contains(pendingHint) && bush.GetPicked(), "Overdue forage did not report its pending regrowth check");
                UpdateBush();
                Check(!bush.GetPicked() && !bush.GetHoverText().Contains(pendingHint), "Ripe wild forage retained a pending regrowth hint");
                State(bush).Set("Groundwork.Cultivation.Planted", true);
                EmptyBush();
                UpdateBush();
                Check(bush.GetPicked(), "Planted forage ripened on depleted soil");
                Till();
                UpdateBush();
                FinishFrame();
                Check(!bush.GetPicked() && !map.IsCultivated(position), "Re-tilled forage did not ripen and consume soil");
            }
            finally { setting.BoxedValue = previous; }
            yield break;
        }

        internal IEnumerator CuisineOverlayGeometry()
        {
            var assembly = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance.GetType().Assembly;
            var fit = assembly.GetType("Groundwork.CuisineSoilOverlay", true).GetMethod("Fit", Static);
            Vector3 zone = ZoneSystem.GetZonePos(ZoneSystem.GetZone(point + new Vector3(160f, 0f, 0f)));
            var map = Heightmap.FindHeightmap(zone);
            if (!map) map = Spawn(ZoneSystem.instance.m_zonePrefab, zone).GetComponentInChildren<Heightmap>();
            map.Poke();
            var paint = map.GetPaintMask();
            int mid = map.m_width / 2;
            float scale = map.m_scale, height = map.GetHeight(mid, mid);
            var center = map.transform.position + new Vector3(0.19f * scale, height + 1f, 0.21f * scale);
            float radius = 2.1f * scale;
            var previousHeight = new float[9, 9];
            var previousPaint = new Color[9, 9];
            var recook = AccessTools.DeclaredMethod(typeof(Heightmap), "RebuildCollisionMesh");
            var mesh = new Mesh();
            for (int z = -4; z <= 4; z++)
            for (int x = -4; x <= 4; x++)
            {
                previousHeight[x + 4, z + 4] = map.GetHeight(mid + x, mid + z);
                previousPaint[x + 4, z + 4] = paint.GetPixel(mid + x, mid + z);
            }
            float SurfaceArea()
            {
                Check((bool)fit.Invoke(null, new object[] { mesh, center, radius }), "Cuisine mesh builder did not use the loaded terrain");
                var vertices = mesh.vertices;
                var indices = mesh.triangles;
                Check(indices.Length > 0 && mesh.uv.Length == vertices.Length && mesh.colors32.Length == vertices.Length,
                    "Cuisine mesh has no visible geometry, UV or edge alpha");
                float area = 0f;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var a = vertices[indices[i]];
                    var b = vertices[indices[i + 1]];
                    var c = vertices[indices[i + 2]];
                    float projected = Vector3.Cross(b - a, c - a).y * 0.5f;
                    if (Mathf.Abs(projected) < 0.000001f) continue;
                    var local = (a + b + c) / 3f;
                    Vector3 world = center + local;
                    Check(projected > 0f && local.x * local.x + local.z * local.z <= radius * radius + 0.001f &&
                        map.IsCultivated(world), "Cuisine overlay crossed its disc, wound backwards, or covered an exhausted texel");
                    // Raycast the game's recooked collider: a bilinear quad on this
                    // checkerboard fails even if all four corner heights are correct.
                    Check(ZoneSystem.instance.GetGroundHeight(world, out float ground) &&
                        world.y >= ground - 0.002f && world.y <= ground + 0.06f,
                        $"Cuisine overlay cut through or floated above terrain at {world}, ground {ground}");
                    area += projected;
                }
                return area;
            }
            try
            {
                for (int z = -4; z <= 4; z++)
                for (int x = -4; x <= 4; x++)
                {
                    map.SetHeight(mid + x, mid + z, height + (((x + z) & 1) == 0 ? 0f : 1.5f));
                    paint.SetPixel(mid + x, mid + z, Color.green);
                }
                paint.Apply();
                recook.Invoke(map, null);
                float full = SurfaceArea();
                Check(full > Mathf.PI * radius * radius * 0.98f, "Cuisine overlay left holes inside a cultivated disc");
                paint.SetPixel(mid, mid, new Color(0.6f, 127f / 255f, 0f, 1f));
                paint.Apply();
                float spent = SurfaceArea();
                Check(Mathf.Abs(full - spent - scale * scale) < 0.01f, "A spent paint texel did not remove exactly its own area");
                paint.SetPixel(mid, mid, Color.green);
                paint.Apply();
                Check(Mathf.Abs(SurfaceArea() - full) < 0.01f, "Re-cultivation did not restore the missing texture");
            }
            finally
            {
                for (int z = -4; z <= 4; z++)
                for (int x = -4; x <= 4; x++)
                {
                    map.SetHeight(mid + x, mid + z, previousHeight[x + 4, z + 4]);
                    paint.SetPixel(mid + x, mid + z, previousPaint[x + 4, z + 4]);
                }
                paint.Apply();
                recook.Invoke(map, null);
                UnityEngine.Object.Destroy(mesh);
            }
            yield break;
        }

        internal IEnumerator AdaptivePieceDescription()
        {
            var plugin = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance;
            var clear = plugin.GetType().Assembly.GetType("Groundwork.PieceDescriptionLayout", true).GetMethod("Clear", Static);
            var hud = Hud.instance;
            var body = hud.m_pieceDescription;
            var panel = (RectTransform)body.transform.parent.parent;
            var menu = (RectTransform)hud.m_buildUi.transform.Find("bar");
            var costs = (RectTransform)hud.m_requirementItems[0].transform.parent;
            var nativeSetup = AccessTools.DeclaredMethod(typeof(Hud), "SetupPieceInfo");
            var bench = ZNetScene.instance.GetPrefab("piece_workbench").GetComponent<Piece>();
            var pieces = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces.m_pieces;
            var cultivate = pieces.First(go => go && go.name == "cultivate_v2").GetComponent<Piece>();
            var originalText = bench.m_description;
            var opened = new List<GameObject>();
            var language = Localization.instance.GetSelectedLanguage();
            void Display(Piece target) => nativeSetup.Invoke(hud, new object[] { target });
            void Lines(int count)
            {
                bench.m_description = string.Join("\n", Enumerable.Range(1, count).Select(i => $"<color=orange>Soil bonus</color> {i}"));
                Display(bench);
            }
            float Bottom(RectTransform rect) => panel.InverseTransformPoint(rect.TransformPoint(new Vector3(0f, rect.rect.yMin))).y;
            bool Fits() => !body.isTextOverflowing && !body.isTextTruncated;
            try
            {
                for (var t = body.transform; t; t = t.parent)
                    if (!t.gameObject.activeSelf) { opened.Add(t.gameObject); t.gameObject.SetActive(true); }
                Canvas.ForceUpdateCanvases();
                Display(bench);
                clear.Invoke(null, null);
                var baseHeight = panel.rect.height;
                var baseOffset = body.rectTransform.offsetMin;
                var bodyBottom = Bottom(body.rectTransform);
                var costBottom = Bottom(costs);
                var titleBottom = Bottom(hud.m_buildSelection.rectTransform);
                var originalMin = body.fontSizeMin;
                var originalMax = body.fontSizeMax;
                var originalOverflow = body.overflowMode;
                var originalAuto = body.enableAutoSizing;
                Lines(1);
                Check(Fits() && Mathf.Abs(body.fontSize - 14f) < 0.1f && Mathf.Abs(panel.rect.height - baseHeight) < 0.01f, "Short description should fit at 14pt");

                Localization.instance.SetupLanguage("Korean");
                Display(cultivate);
                Check(body.text.Contains("지형 범위 조절") && body.textInfo.lineCount == 3 && Fits() &&
                      Mathf.Abs(panel.rect.height - baseHeight) < 0.01f, "Korean Cultivate should fit in its native panel");
                if (Chainloader.PluginInfos.ContainsKey("XutzBR.ValheimCuisine"))
                {
                    bool infinityHammer = Chainloader.PluginInfos.ContainsKey("infinity_hammer");
                    if (infinityHammer)
                        Check(Harmony.GetPatchInfo(nativeSetup).Prefixes.Any(p => p.owner == "infinity_hammer"), "Infinity Hammer HUD prefix missing");
                    var soils = pieces.Where(go => go && go.name.StartsWith("VC_Soil_", StringComparison.Ordinal)).ToArray();
                    Check(soils.Any(go => go.name == "VC_Soil_Fertilized"), "Cuisine fertilized soil missing from the fixture");
                    foreach (var prefab in soils)
                    {
                        var soil = prefab.GetComponent<Piece>();
                        float firstHeight = 0f;
                        for (int pass = 0; pass < 12; pass++)
                        {
                            // Exercise the same offset write in the fixture without Infinity Hammer.
                            if (!infinityHammer) body.rectTransform.offsetMin = baseOffset;
                            Display(soil);
                            Canvas.ForceUpdateCanvases();
                            if (pass == 0) firstHeight = panel.rect.height;
                        }
                        string lastEffect = System.Text.RegularExpressions.Regex.Replace(body.text.Split('\n').Last(), "<[^>]+>", "").Trim();
                        Check(lastEffect.Length > 0 && body.GetParsedText().Contains(lastEffect) && Fits(),
                            $"{prefab.name} final effect missing: '{lastEffect}', rendered '{body.GetParsedText()}'");
                        Check(Mathf.Abs(panel.rect.height - firstHeight) < 0.05f && Mathf.Abs(Bottom(body.rectTransform) - bodyBottom) < 0.05f,
                            "Repeated HUD refreshes displaced the soil panel");
                        if (!infinityHammer) body.rectTransform.offsetMin = baseOffset;
                        Lines(1);
                        Check(Mathf.Abs(panel.rect.height - baseHeight) < 0.01f && Mathf.Abs(Bottom(body.rectTransform) - bodyBottom) < 0.05f,
                            "A short piece inherited the soil layout after the external body reset");
                    }
                }

                bool shrank = false;
                int lines = 2;
                for (; lines <= 12; ++lines)
                {
                    Lines(lines);
                    if (panel.rect.height > baseHeight + 0.1f) break;
                    shrank |= body.fontSize >= 9.99f && body.fontSize < 13.99f && Fits();
                }
                Check(shrank && lines <= 12 && Fits(), $"Expected shrinking before expansion: {lines} lines at {body.fontSize}, height {panel.rect.height}");
                float added = panel.rect.height - baseHeight;
                var lineInfo = body.textInfo.lineInfo;
                float row = (lineInfo[0].baseline - lineInfo[1].baseline) * 10f / body.fontSize;
                Check(Mathf.Abs(added - row) < row * 0.25f && Mathf.Abs(Bottom(body.rectTransform) - bodyBottom) < 0.05f &&
                      Mathf.Abs(Bottom(costs) - costBottom) < 0.05f && Mathf.Abs(Bottom(hud.m_buildSelection.rectTransform) - titleBottom - added) < 0.05f,
                    $"Expected one extra row above fixed materials: added {added}, row {row}, body shift {Bottom(body.rectTransform) - bodyBottom}, cost shift {Bottom(costs) - costBottom}, title shift {Bottom(hud.m_buildSelection.rectTransform) - titleBottom}");
                Lines(100);
                float maxHeight = panel.rect.height;
                // Headless TMP switches from Ellipsis to Truncate if the glyph is absent at layout initialization.
                bool clipped = body.overflowMode == TMPro.TextOverflowModes.Ellipsis || body.overflowMode == TMPro.TextOverflowModes.Truncate;
                Check(maxHeight > baseHeight && maxHeight <= 2f * baseHeight + 0.05f && !Fits() && clipped && body.textInfo.lineCount < 100,
                      $"Very long descriptions must stop at the height limit: {baseHeight} -> {maxHeight}, fits={Fits()}, overflow={body.overflowMode}, rendered lines={body.textInfo.lineCount}");
                Display(bench);
                Check(Mathf.Abs(panel.rect.height - maxHeight) < 0.01f, "Repeated setup grew the panel");
                if (menu)
                {
                    for (var t = menu; t; t = t.parent as RectTransform)
                        if (!t.gameObject.activeSelf) { opened.Add(t.gameObject); t.gameObject.SetActive(true); }
                    Display(bench);
                    float top = Bottom(panel) + panel.rect.height;
                    Check(panel.rect.height <= maxHeight + 0.01f && (top < Bottom(menu) || Mathf.Abs(panel.rect.height - baseHeight) < 0.01f),
                        "Expansion overlapped the build menu");
                }
                Lines(1);
                Check(Fits() && Mathf.Abs(panel.rect.height - baseHeight) < 0.01f && Mathf.Abs(body.fontSize - 14f) < 0.1f,
                    "Switching to a short description should restore native bounds");
                Lines(100);
                clear.Invoke(null, null);
                Check(body.enableAutoSizing == originalAuto && body.fontSizeMin == originalMin && body.fontSizeMax == originalMax &&
                      body.overflowMode == originalOverflow && Mathf.Abs(panel.rect.height - baseHeight) < 0.01f &&
                      Mathf.Abs(Bottom(body.rectTransform) - bodyBottom) < 0.05f, "Clearing the HUD layout should restore original bounds and text settings");
            }
            finally
            {
                bench.m_description = originalText;
                Localization.instance.SetupLanguage(language);
                foreach (var obj in opened) if (obj) obj.SetActive(false);
            }
            yield break;
        }

        internal IEnumerator CuisineSoils()
        {
            var plugin = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance;
            var compat = plugin.GetType().Assembly.GetType("Groundwork.ValheimCuisineCompat", true);
            var vc = Chainloader.PluginInfos["XutzBR.ValheimCuisine"].Instance;
            var system = vc.GetType().Assembly.GetType("ValheimCuisine.CultivatorSoils", true);
            var file = System.IO.Path.Combine(Paths.ConfigPath, "Groundwork", "groundwork.valheimcuisine.yml");
            Check(System.IO.File.Exists(file), "Host did not create Cuisine YAML");
            Check((bool)compat.GetProperty("PlantingAvailable", Static).GetValue(null) &&
                  (float)compat.GetProperty("MarkerSearchRadius", Static).GetValue(null) > 0f, "Cuisine placement or marker contract unavailable");
            var accepts = compat.GetMethod("Accepts", Static);
            Check(!(bool)accepts.Invoke(null, new object[] { point, "VC_Sapling_Toadstool" }) &&
                   (bool)accepts.Invoke(null, new object[] { point, "sapling_carrot" }), "Cuisine ordinary soil restrictions lost");
            string original = System.IO.File.ReadAllText(file);
            var soils = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces;
            var target = soils.m_pieces.Single(p => p.name == "VC_Soil_Fertilized").GetComponent<Piece>();
            var def = system.GetMethod("GetByPrefabName", Static).Invoke(null, new object[] { target.name });
            var costSetting = (BepInEx.Configuration.ConfigEntry<string>)AccessTools.Field(def.GetType(), "Cost").GetValue(def);
            var enabled = (BepInEx.Configuration.ConfigEntry<bool>)AccessTools.Field(def.GetType(), "Enabled").GetValue(def);
            var peat = soils.m_pieces.Single(p => p.name == "VC_Soil_PeatEnriched").GetComponent<Piece>();
            var peatDef = system.GetMethod("GetByPrefabName", Static).Invoke(null, new object[] { peat.name });
            var peatCost = (BepInEx.Configuration.ConfigEntry<string>)AccessTools.Field(def.GetType(), "Cost").GetValue(peatDef);
            string originalPeatCost = peatCost.Value;
            string originalCost = costSetting.Value;
            bool originalEnabled = enabled.Value;
            bool Bill(string name, int amount) => target.m_resources.Length == 1 &&
                target.m_resources[0].m_resItem.name == name && target.m_resources[0].m_amount == amount;
            string desc = target.m_description;
            void Write(string text) { System.IO.File.WriteAllText(file, text); compat.GetMethod("ReloadFile", Static).Invoke(null, null); }
            try
            {
                const string existing = "# operator's existing file\n";
                Write(existing);
                costSetting.Value = "Wood:4;Resin:3";
                peatCost.Value = "";
                enabled.Value = false;
                compat.GetMethod("WorldReady", Static).Invoke(null, null);
                Check(System.IO.File.ReadAllText(file) == existing, "Existing Cuisine YAML was rewritten");
                System.IO.File.Delete(file);
                compat.GetMethod("ReloadFile", Static).Invoke(null, null);
                string snapshot = System.IO.File.ReadAllText(file);
                Check(soils.m_pieces.Where(p => p.name.StartsWith("VC_Soil_", StringComparison.Ordinal))
                    .All(p => snapshot.Contains(p.name + ":")), "A generated soil entry is missing");
                costSetting.Value = "MissingFixtureItem:1";
                peatCost.Value = "Coal:5";
                Check(!target.m_enabled && peat.m_enabled && peat.m_resources.Length == 0,
                    "Snapshot lost a disabled soil setting or a valid free Cuisine recipe");
                enabled.Value = true;
                Check(target.m_enabled && target.m_resources.Length == 2 &&
                    target.m_resources[0].m_resItem.name == "Wood" && target.m_resources[0].m_amount == 4 &&
                    target.m_resources[1].m_resItem.name == "Resin" && target.m_resources[1].m_amount == 3,
                    "Snapshot did not retain both original ingredients over an invalid live Cuisine recipe");
                Check(ReadHud().EndsWith($"({target.GetComponent<TerrainOp>().m_settings.m_paintRadius:0.#}m)"),
                    "Generated brush did not start adjustable at its native radius");
                Write("{}");
                Check(!target.m_enabled && peat.m_resources.Single().m_amount == 5,
                    "Removing YAML costs did not restore both native recipes");
                peatCost.Value = "Wood:1,Wood:2";
                System.IO.File.Delete(file);
                compat.GetMethod("ReloadFile", Static).Invoke(null, null);
                Check(!target.m_enabled && peat.m_resources.Length == 2, "Snapshot changed an invalid or duplicate native recipe");
                costSetting.Value = "Wood:2";
                peatCost.Value = "Coal:3";
                Check(target.m_enabled && Bill("Wood", 2) && peat.m_resources.Single().m_amount == 3,
                    "Unrepresentable snapshot prices stopped following Cuisine live");
                costSetting.Value = "MissingFixtureItem:1";
                Write("Cultivator:\n  VC_Soil_Fertilized:\n    cost: !or\n      Resin: 3\n      Coal: 2\n");
                Check(Bill("Resin", 3) && target.m_description == desc && target.m_enabled, "Cuisine override or description mismatch");
                costSetting.Value = "Wood:6";
                Check(Bill("Resin", 3), "Cuisine live refresh lost override");
                enabled.Value = false;
                Check(!target.m_enabled, "Override enabled disabled Cuisine soil");
                enabled.Value = true;
                Write("Cultivator:\n  VC_Soil_Fertilized:\n    cost: {Resin: 2, MissingFixtureItem: 1}\n");
                Check(Bill("Wood", 6), "Missing material produced a partial bill");
                Write("Cultivator:\n  VC_Soil_Fertilized:\n    cost: {Coal: 7}\n");
                Check(Bill("Coal", 7), "Flat soil cost did not apply");
                var sync = compat.GetField("synced", Static).GetValue(null);
                var published = sync.GetType().GetProperty("Value");
                string accepted = (string)published.GetValue(sync);
                Write("Cultivator:\n  VC_Soil_Fertilized:\n    cost:\n      or: {Wood: 1}\n");
                Check(Bill("Coal", 7) && (string)published.GetValue(sync) == accepted,
                    "Rejected nested or replaced the live or advertised Cuisine price");
                Write("Cultivator: [unfinished");
                Check(Bill("Coal", 7) && (string)published.GetValue(sync) == accepted,
                    "A malformed live edit replaced the advertised soil prices for new peers");
                Write("{}");
                Check(Bill("Wood", 6), "Removing override did not restore live Cuisine cost");

                string ReadHud()
                {
                    AccessTools.DeclaredMethod(typeof(Hud), "SetupPieceInfo").Invoke(Hud.instance, new object[] { target });
                    return Hud.instance.m_pieceDescription.text;
                }
                string fixedHud = ReadHud();
                var brush = target.GetComponent<TerrainOp>().m_settings;
                string previewHint = string.Format(Localization.instance.Localize("$groundwork_terrain_preview_toggle_hint"), "G");
                Check(fixedHud.EndsWith(previewHint), "Fixed soil should end with just the localized preview hint: " + fixedHud);
                float nativeRadius = brush.m_paintRadius;
                float wide = nativeRadius * 2f;
                Check(nativeRadius >= 1f && wide <= 8f, "Expected a native radius suitable for a 2x stroke");
                Write("Cultivator:\n  VC_Soil_Fertilized:\n    cost: !or\n      Resin: 2\n      Coal: 3\n" +
                    "    range:\n      enabled: true\n      min: 1\n      max: 8\n      materialCostFactor: 1\n      default: " +
                    wide.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
                var mode = plugin.Config[new BepInEx.Configuration.ConfigDefinition("2 - Terrain Tools", "Terrain Tool Default Preview Mode")];
                var oldMode = mode.BoxedValue;
                try
                {
                    mode.SetSerializedValue("Grid");
                    string hudText = ReadHud();
                    Check(hudText.Contains(previewHint + "\n") && hudText.EndsWith($"({wide:0.#}m)"), "Missing adjustable soil key hints: " + hudText);
                    var at = Player.transform.position + Vector3.right * 2f;
                    var map = Heightmap.FindHeightmap(at);
                    if (!map) map = Spawn(ZoneSystem.instance.m_zonePrefab, ZoneSystem.GetZonePos(ZoneSystem.GetZone(at))).GetComponentInChildren<Heightmap>();
                    map.Poke(0, true);
                    var compiler = TerrainComp.FindTerrainCompiler(map.transform.position);
                    if (!compiler) { compiler = map.GetAndCreateTerrainCompiler(); spawned.Add(compiler.gameObject); }

                    var tool = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>();
                    input = tool;
                    Add(Bag, 1);
                    input = ObjectDB.instance.GetItemPrefab("Coal").GetComponent<ItemDrop>();
                    Add(Bag, 12);
                    Check(Player.EquipItem(Bag.GetAllItems().Single(i => i.m_dropPrefab == tool.gameObject)) &&
                        Player.SetSelectedPiece(target), "Could not select Fertilized Soil");
                    AccessTools.DeclaredMethod(typeof(Player), "SetupPlacementGhost").Invoke(Player, null);
                    fixturePatches.Patch(AccessTools.DeclaredMethod(typeof(Player), "UpdatePlacementGhost"),
                        prefix: new HarmonyMethod(typeof(Fixture), nameof(TerrainGhost)));
                    Hud.CloseBuildUi();
                    yield return new WaitForSecondsRealtime(0.35f);
                    ReadHud();
                    Check(Bill("Coal", 12), "Doubled soil radius did not offer the fully payable quadruple alternative");
                    creating = true;
                    try
                    {
                        AccessTools.DeclaredMethod(typeof(Player), "UpdatePlacementGhost").Invoke(Player, new object[] { false });
                        var ghost = (GameObject)AccessTools.Field(typeof(Player), "m_placementGhost").GetValue(Player);
                        Check(Mathf.Approximately(ghost.GetComponent<TerrainOp>().m_settings.m_paintRadius, wide), "Ghost radius did not expand");
                        AccessTools.Field(typeof(Player), "m_lastToolUseTime").SetValue(Player, -9999f);
                        AccessTools.Field(typeof(Player), "m_placePressedTime").SetValue(Player, Time.time);
                        AccessTools.DeclaredMethod(typeof(Player), "UpdatePlacement").Invoke(Player, new object[] { true, 0.016f });
                    }
                    finally { creating = false; TerrainModifier.SetTriggerOnPlaced(false); }
                    Check(Bag.CountItems(input.m_itemData.m_shared.m_name) == 0, "Placement did not debit exactly twelve coal");
                    yield return null;
                    var markerType = vc.GetType().Assembly.GetType("ValheimCuisine.SoilMarker", true);
                    var markers = ((IEnumerable)AccessTools.DeclaredField(markerType, "Active").GetValue(null)).Cast<Component>()
                        .Where(m => Vector3.Distance(m.transform.position, at) < 5f).ToArray();
                    foreach (var marker in markers) spawned.Add(marker.gameObject);
                    Check(markers.Length == 0 && UnityEngine.Object.FindObjectsByType(markerType, FindObjectsSortMode.None).Length == 0, "New soil spawned a native marker");
                    var state = State(compiler);
                    float painted = (float)AccessTools.Field(typeof(TerrainComp), "m_lastOpRadius").GetValue(compiler);
                    var paintAt = (Vector3)AccessTools.Field(typeof(TerrainComp), "m_lastOpPoint").GetValue(compiler);
                    var offset = brush.m_halfOffset ? new Vector3(0.5f, 0, 0.5f) : Vector3.zero;
                    map.WorldToVertexMask(paintAt - offset, out int x, out int z);
                    var center = map.VertexMaskToWorld(x, z) + new Vector3(0.5f, 0, 0.5f) * map.m_scale;
                    var cells = plugin.GetType().Assembly.GetType("Groundwork.CuisineCells", true);
                    int Kind(Vector3 p) => (int)cells.GetMethod("At", Static).Invoke(null, new object[] { p });
                    map.Poke(0, true);
                    TerrainOp.Settings RoundTrip(float radius)
                    {
                        var sender = (TerrainOp.Settings)AccessTools.DeclaredMethod(typeof(object), "MemberwiseClone").Invoke(brush, null);
                        sender.m_paintRadius = radius;
                        var package = new ZPackage();
                        sender.Serialize(package, target.gameObject);
                        package.SetPos(0);
                        return TerrainOp.Settings.Deserialize(package);
                    }
                    var decoded = RoundTrip(wide);
                    Check(decoded != null && Mathf.Approximately(decoded.m_paintRadius, wide) &&
                        RoundTrip(9f) == null && Mathf.Approximately(brush.m_paintRadius, nativeRadius),
                        "Cuisine brush wire range validation or shared prefab isolation failed");
                    Check(Mathf.Approximately(painted, wide) && Kind(center) == 1 && Kind(center + Vector3.right * (wide + 1f)) == 0, "Paid wide brush did not write the expected cells");
                    var firstCrop = Spawn(ZNetScene.instance.GetPrefab("sapling_carrot"), center);
                    Check(State(firstCrop).GetInt("VC_SoilIdx") == 1, "Cuisine did not tag a new crop from its terrain cell");
                    var second = tool.m_itemData.m_shared.m_buildPieces.m_pieces.Single(p => p.name == "VC_Soil_GoldenLoam");
                    void PlaceSoil(GameObject prefab, Vector3 pos)
                    {
                        creating = true;
                        try { Player.PlacePiece(prefab.GetComponent<Piece>(), pos + Vector3.up * 10f, Quaternion.identity, false); }
                        finally { creating = false; TerrainModifier.SetTriggerOnPlaced(false); }
                        map.Poke(0, true);
                    }
                    PlaceSoil(second, paintAt);
                    Check(Kind(center) == 3 && Kind(center + Vector3.right * (wide - 1f)) == 1, "A partial overwrite removed outer cells");
                    PlaceSoil(tool.m_itemData.m_shared.m_buildPieces.m_pieces.Single(p => p.name == "cultivate_v2"), paintAt);
                    Check(Kind(center) == 0 && Kind(center + Vector3.right * (wide - 1f)) == 1 && State(firstCrop).GetInt("VC_SoilIdx") == 1,
                        "Ordinary cultivation failed to erase just the painted cells or changed an existing crop");
                    Write("Cultivator:\n  VC_Soil_Fertilized:\n    range: {enabled: false}\n");
                    Check(RoundTrip(wide) != null && RoundTrip(9f) == null && RoundTrip(nativeRadius) != null && !ReadHud().Contains(previewHint),
                        "A delayed paid stroke must keep its width across reload; new strokes must use the native brush");
                    Write("{}");
                    Check(state.GetByteArray("Groundwork.CuisineCells.v1") != null && Kind(center) == 0 &&
                        Mathf.Approximately(target.GetComponent<TerrainOp>().m_settings.m_paintRadius, nativeRadius),
                        "YAML reload changed saved terrain or the shared brush");

                    // A modded cultivator may provide a legacy TerrainModifier in place of the registered TerrainOp.
                    // Reject that combination before suppressing marker placement for the world.
                    var registry = (Dictionary<int,TerrainOp>)AccessTools.Field(typeof(ObjectDB),"m_terrainOpsByHash").GetValue(ObjectDB.instance);
                    var hash = target.gameObject.name.GetStableHashCode();
                    var registered = registry[hash];
                    var selectMode = cells.GetMethod("SelectWorldMode",Static);
                    registry.Remove(hash);
                    try
                    {
                        selectMode.Invoke(null,new object[] { ZNet.instance });
                        Check(!(bool)cells.GetProperty("Active",Static).GetValue(null), "Unsupported brush left cell soils active");
                        PlaceSoil(second,paintAt);
                        yield return null;
                        var native = UnityEngine.Object.FindObjectsByType(markerType,FindObjectsSortMode.None).Cast<Component>()
                            .Single(m => State(m).GetInt("VC_SoilIdx") == 3);
                        spawned.Add(native.gameObject);
                    }
                    finally
                    {
                        registry[hash] = registered;
                        selectMode.Invoke(null,new object[] { ZNet.instance });
                    }
                }
                finally { mode.BoxedValue = oldMode; }
            }
            finally { costSetting.Value = originalCost; peatCost.Value = originalPeatCost; enabled.Value = originalEnabled; Write(original); }
            yield break;
        }

        internal IEnumerator SoilFootprint()
        {
            var setting = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance.Config[
                new BepInEx.Configuration.ConfigDefinition("4 - Plants and Foraging", "Deplete Soil On Maturity")];
            var previous = setting.BoxedValue;
            var zones = ZoneSystem.instance.m_zonePrefab;
            var template = zones.GetComponentInChildren<Heightmap>();
            float scale = template.m_scale;
            float size = template.m_width * scale;
            var southwest = ZoneSystem.GetZonePos(ZoneSystem.GetZone(point + Vector3.right * 400f));
            var maps = new List<Heightmap>();
            for (int z = 0; z <= 1; z++)
            for (int x = 0; x <= 1; x++)
            {
                var center = southwest + new Vector3(x, 0, z) * size;
                var map = Heightmap.FindHeightmap(center);
                if (!map) map = Spawn(zones, center).GetComponentInChildren<Heightmap>();
                map.Poke();
                if (!TerrainComp.FindTerrainCompiler(center)) spawned.Add(map.GetAndCreateTerrainCompiler().gameObject);
                maps.Add(map);
            }
            // The NE corner of the footprint is a texel shared by all four maps.
            var origin = southwest + new Vector3(1f, 0f, 1f) * (size / 2f - 0.75f * scale);
            Vector3 At(int x, int z) => origin + new Vector3(x, 0, z) * scale;
            var carrot = ZNetScene.instance.GetPrefab("sapling_carrot");
            var operation = AccessTools.DeclaredMethod(typeof(TerrainComp), "DoOperation");
            var flush = mass.Assembly.GetType("Groundwork.SoilDepletion", true).GetMethod("Flush", Static);
            void TerrainPaint(Vector3 where, TerrainModifier.PaintType paint, float radius)
            {
                var brush = new TerrainOp.Settings { m_paintCleared = true, m_paintType = paint, m_halfOffset = false,
                    m_paintStrength = 1f, m_paintExp = 1f, m_paintRadius = radius * scale };
                foreach (var map in maps)
                {
                    var compiler = TerrainComp.FindTerrainCompiler(map.transform.position);
                    operation.Invoke(compiler, new object[] { where, Vector3.zero, brush });
                    map.Poke(0, true);
                }
            }
            void Grow(int x, int z)
            {
                var grown = Spawn(carrot, At(x, z)).GetComponent<Plant>().Grow();
                Check(grown, "Fixture crop did not mature");
                spawned.Add(grown);
            }
            void Finish()
            {
                AccessTools.DeclaredMethod(typeof(ZDOMan), "SendDestroyed").Invoke(ZDOMan.instance, null);
                flush.Invoke(null, null);
                foreach (var map in maps) map.Poke(0, true);
            }
            void CheckCell(int x, int z, Func<Color, bool> matches)
            {
                int copies = 0;
                foreach (var map in maps)
                {
                    map.WorldToVertexMask(At(x, z), out int col, out int row);
                    if (col < 0 || row < 0 || col > map.m_width || row > map.m_width) continue;
                    var color = map.GetPaintMask(col, row);
                    Check(matches(color), $"Wrong soil at offset ({x},{z}) on map {map.transform.position}, color {color}");
                    copies++;
                }
                Check(copies == (x == 1 ? 2 : 1) * (z == 1 ? 2 : 1), "Missing terrain seam copy");
            }
            bool Tilled(Color c) => c.g > 0.5f;
            bool Dark(Color c) => Mathf.Abs(c.r - 0.6f) < 0.005f && Mathf.Abs(c.g - 127f / 255f) < 0.002f && c.b < 0.005f;
            try
            {
                setting.SetSerializedValue("ThreeByThree");
                TerrainPaint(origin, TerrainModifier.PaintType.Cultivate, 10);
                Grow(0, 0);
                Finish();
                for (int z = -2; z <= 2; z++)
                for (int x = -2; x <= 2; x++)
                    CheckCell(x, z, Math.Abs(x) <= 1 && Math.Abs(z) <= 1 ? Dark : Tilled);

                var marker = ZNetScene.instance.GetPrefab("VC_SoilMarker");
                if (marker)
                {
                    TerrainPaint(origin, TerrainModifier.PaintType.Cultivate, 10);
                    var special = Spawn(marker, origin);
                    var state = State(special);
                    state.Set("VC_SoilRadius", scale * 3f);
                    state.Set("VC_SoilIdx", 1);
                    state.Set("VC_SoilTime", ZNet.instance.GetTime().Ticks);
                    var cells = mass.Assembly.GetType("Groundwork.CuisineCells", true);
                    var import = cells.GetMethod("ImportLegacy", Static);
                    import.Invoke(null, null);
                    void ReloadCells()
                    {
                        foreach (var map in maps)
                        {
                            var compiler = TerrainComp.FindTerrainCompiler(map.transform.position);
                            AccessTools.DeclaredMethod(typeof(TerrainComp), "Load").Invoke(compiler, null);
                        }
                    }
                    ReloadCells();
                    int AtCell(int x) => (int)cells.GetMethod("At", Static).Invoke(null, new object[] { At(x,0) });
                    Check(AtCell(0) == 1 && AtCell(1) == 1, "Legacy soil was not imported across the tile boundary");
                    setting.SetSerializedValue("Off");
                    Grow(0, 0); Finish();
                    CheckCell(0, 0, Tilled);
                    Check(AtCell(0) == 1, "Disabled depletion removed the Cuisine effect");
                    setting.SetSerializedValue("On");
                    Grow(0, 0);
                    Finish();
                    CheckCell(0, 0, c => { Color32 mask = c; return mask.r == 153 && mask.g == 127 && mask.b == 1; });
                    CheckCell(1, 0, Tilled);
                    Check(AtCell(0) == 0 && AtCell(1) == 1, "Spent soil disabled the wrong effect cells");
                    setting.SetSerializedValue("Off");
                    ReloadCells();
                    Finish();
                    Check(ZDOMan.instance.GetZDO(state.m_uid) != null, "Spent center destroyed existing special soil after option changed");

                    var ordinary = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>()
                        .m_itemData.m_shared.m_buildPieces.m_pieces.Single(p => p.name == "cultivate_v2").GetComponent<Piece>();
                    void Till(Vector3 position)
                    {
                        creating = true;
                        try { Player.PlacePiece(ordinary, position, Quaternion.identity, doAttack: false); }
                        finally { creating = false; TerrainModifier.SetTriggerOnPlaced(false); }
                        Finish();
                    }
                    Till(origin);
                    CheckCell(0, 0, Tilled);
                    Check(AtCell(0) == 1 && ZDOMan.instance.GetZDO(state.m_uid) != null,
                        "Ordinary re-cultivation did not restore the original cell");
                    var fertilizerSoil = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces.m_pieces.Single(p => p.name == "VC_Soil_Fertilized");
                    creating = true;
                    try { Player.PlacePiece(fertilizerSoil.GetComponent<Piece>(), origin + Vector3.up * 100f, Quaternion.identity, false); }
                    finally { creating = false; TerrainModifier.SetTriggerOnPlaced(false); }
                    Finish();
                    setting.SetSerializedValue("On");
                    var bush = Spawn(ZNetScene.instance.GetPrefab("RaspberryBush"), At(1, 0)).GetComponent<Pickable>();
                    State(bush).Set("Groundwork.Cultivation.Planted", true);
                    bush.m_respawnTimeMinutes = 0.01f;
                    var update = AccessTools.DeclaredMethod(typeof(Pickable), "UpdateRespawn");
                    void Harvest(long when)
                    {
                        bush.SetPicked(true);
                        State(bush).Set(ZDOVars.s_pickedTime, when);
                        AccessTools.Field(typeof(Pickable), "m_pickedTime").SetValue(bush, when);
                    }
                    long cycle = ZNet.instance.GetTime().AddMinutes(-1).Ticks;
                    Harvest(cycle);
                    update.Invoke(bush, null);
                    Finish();
                    Check(!bush.GetPicked(), "Depleting Cuisine soil hid the ripe planted berries");
                    CheckCell(0, 0, Tilled);
                    CheckCell(1, 0, Dark);
                    CheckCell(0, -1, Tilled);
                    var edgeClick = At(0, -1);
                    Check(Heightmap.FindHeightmap(edgeClick).IsCultivated(edgeClick), "The retill click must hit a healthy cell");
                    Harvest(cycle + TimeSpan.TicksPerSecond);
                    update.Invoke(bush, null);
                    Check(bush.GetPicked(), "Planted berries regrew before re-tilling their spent Cuisine soil");
                    Till(edgeClick);
                    CheckCell(1, 0, Tilled);
                    Check(AtCell(1) == 1 && ZDOMan.instance.GetZDO(state.m_uid) != null,
                        "A stroke touching a spent edge texel did not restore that cell");
                    update.Invoke(bush, null);
                    Finish();
                    Check(!bush.GetPicked(), "Re-tilling the Cuisine soil did not allow berry regrowth");
                    ZNetScene.instance.Destroy(bush.gameObject);
                    Till(edgeClick);
                    Check(AtCell(1) == 1, "Re-tilling after the next harvest failed to restore the cell");
                    Till(edgeClick);
                    import.Invoke(null, null);
                    ReloadCells();
                    Check(AtCell(1) == 0, "A cleared legacy cell returned after re-import");

                    // Vanilla's unshifted 2.5 m search misses the west tile; the
                    // effective, rounded brush still paints its shared edge sample.
                    var border = southwest + Vector3.right * (size * .5f);
                    var stage = new GameObject("half-offset brush fixture");
                    stage.SetActive(false);
                    spawned.Add(stage);
                    var golden = ObjectDB.instance.GetItemPrefab("Cultivator").GetComponent<ItemDrop>()
                        .m_itemData.m_shared.m_buildPieces.m_pieces.Single(p => p.name == "VC_Soil_GoldenLoam");
                    var stamp = UnityEngine.Object.Instantiate(golden, border + new Vector3(2.7f,100f,.5f),Quaternion.identity,stage.transform);
                    stamp.GetComponent<TerrainOp>().m_settings.m_paintRadius = 2.5f;
                    stage.SetActive(true);
                    Finish();
                    foreach (var map in maps.Take(2))
                    {
                        map.WorldToVertexMask(border, out int col, out int row);
                        var saved = (byte[])cells.GetMethod("CellsFor", Static).Invoke(null,new object[] { map });
                        Check(saved != null && saved[row*(map.m_width+1)+col] == 3,
                            "Half-offset brush missed a shared border on " + map.transform.position);
                    }
                    setting.SetSerializedValue("ThreeByThree");
                    creating = true;
                    try { Player.PlacePiece(fertilizerSoil.GetComponent<Piece>(), origin + Vector3.up * 100f, Quaternion.identity, false); }
                    finally { creating = false; TerrainModifier.SetTriggerOnPlaced(false); }
                    Finish();
                    Check(AtCell(1) == 1, "Expected fresh Cuisine soil across the tile boundary");
                    Grow(0, 0); Finish();
                    Check(AtCell(1) == 0, "3×3 depletion left the adjacent Cuisine effect active");
                    CheckCell(1, 0, Dark);
                }

                TerrainPaint(origin, TerrainModifier.PaintType.Cultivate, 10);
                TerrainPaint(At(0, -1), TerrainModifier.PaintType.Paved, 0.25f);
                var paving = maps[0].GetPaintMask(At(0, -1));
                Check(!Tilled(paving) && !Dark(paving), "Fixture did not prepare a paved neighbor");
                Spawn(carrot, At(-1, 1));
                Spawn(carrot.GetComponent<Plant>().m_grownPrefabs[0], At(0, 1));
                State(Spawn(ZNetScene.instance.GetPrefab("RaspberryBush"), At(1, 1))).Set("Groundwork.Cultivation.Planted", true);
                Grow(0, 0);
                Grow(1, 0);
                Finish();
                CheckCell(-1, 1, Tilled);
                CheckCell(0, 1, Tilled);
                CheckCell(1, 1, Tilled);
                CheckCell(0, -1, c => c == paving);
                CheckCell(0, 0, Dark);
                CheckCell(1, 0, Dark);
                CheckCell(2, 0, Dark);

                // A notice for the diagonally adjacent terrain compiler is in range only in 3×3 mode.
                var peer = new ZNetPeer(null, false) { m_uid = UnresponsiveOwner };
                var receiver = flush.DeclaringType.GetMethod("Receive", Static);
                var remove = AccessTools.DeclaredMethod(typeof(ZDOMan), "HandleDestroyedZDO");
                var diagonalTerrain = State(TerrainComp.FindTerrainCompiler(maps[3].transform.position));
                foreach (var mode in new[] { "On", "ThreeByThree" })
                {
                    setting.SetSerializedValue(mode);
                    TerrainPaint(origin, TerrainModifier.PaintType.Cultivate, 10);
                    var source = State(Spawn(carrot, origin));
                    source.SetOwner(UnresponsiveOwner);
                    var packet = new ZPackage();
                    packet.Write(source.m_uid);
                    packet.Write(diagonalTerrain.m_uid);
                    packet.Write(source.GetOwner());
                    packet.Write(source.OwnerRevision);
                    packet.Write(0L);
                    packet.Write(ZNet.instance.GetTimeSeconds() + 6d);
                    packet.SetPos(0);
                    receiver.Invoke(null, new object[] { peer, packet });
                    Finish();
                    CheckCell(0, 0, Tilled);
                    remove.Invoke(ZDOMan.instance, new object[] { source.m_uid });
                    Finish();
                    CheckCell(0, 0, mode == "On" ? Tilled : Dark);
                }
            }
            finally { setting.BoxedValue = previous; }
            yield break;
        }

        internal IEnumerator FertilizerHotbar()
        {
            var plugin = Chainloader.PluginInfos["sighsorry.Groundwork"].Instance;
            var toggle = plugin.Config[new BepInEx.Configuration.ConfigDefinition("4 - Plants and Foraging", "Enable Fertilizer")];
            Check(toggle.DefaultValue.ToString() == "On", "Fertilizer must be enabled in a new configuration");
            var previous = toggle.BoxedValue;
            var hover = AccessTools.Field(typeof(Player), "m_hovering");
            var berries = ZNetScene.instance.GetPrefab("Pukeberries");
            var source = berries.GetComponent<ItemDrop>().m_itemData;
            ItemDrop.ItemData Stack(int count, int slot)
            {
                var item = source.Clone();
                item.m_dropPrefab = berries;
                item.m_stack = count;
                item.m_gridPos = new Vector2i(slot, 0);
                Bag.GetAllItems().Add(item);
                return item;
            }
            try
            {
                var first = Stack(1, 0);
                var other = Stack(8, 1);
                var bush = Spawn(ZNetScene.instance.GetPrefab("RaspberryBush"), point + Vector3.right * 2).GetComponent<Pickable>();
                bush.m_respawnTimeMinutes = 40f;
                hover.SetValue(Player, bush.gameObject);
                string Tooltip() => ItemDrop.ItemData.GetTooltip(first, 1, false, 0);
                toggle.BoxedValue = Enum.Parse(previous.GetType(), "Off");
                string ordinaryTooltip = Tooltip();
                toggle.BoxedValue = Enum.Parse(previous.GetType(), "On");
                string tooltip = Tooltip();
                Check(tooltip.StartsWith(ordinaryTooltip, StringComparison.Ordinal) && tooltip.Substring(ordinaryTooltip.Length).Contains("16") &&
                    tooltip.Substring(ordinaryTooltip.Length).Contains("40"), "Missing fertilizer tooltip or incorrect default duration: " + tooltip);
                Player.UseHotbarItem(1);
                Check(Bag.ContainsItem(first) && !bush.GetPicked(), "Ready forage consumed food or auto-harvested");
                bush.SetPicked(true);
                var zdo = State(bush);
                long pickedTime = zdo.GetLong(ZDOVars.s_pickedTime);
                bool spawnGateRan = false;
                bush.m_spawnCheck = _ => { spawnGateRan = true; return false; };
                Player.UseHotbarItem(1);
                Check(!spawnGateRan && Bag.ContainsItem(first) && pickedTime == zdo.GetLong(ZDOVars.s_pickedTime),
                    "A refusal consumed fertilizer or invoked a stateful spawn gate");
                bush.m_spawnCheck = null;
                Player.UseHotbarItem(1);
                Check(!Bag.ContainsItem(first) && other.m_stack == 8 && bush.GetPicked() &&
                    pickedTime == zdo.GetLong(ZDOVars.s_pickedTime), "Partial use did not preserve the original cycle or selected stack");
                Player.UseHotbarItem(2);
                Check(other.m_stack == 6 && !bush.GetPicked(), "Second use did not charge exactly the remaining two items and ripen the forage");
                bush.SetPicked(true);
                Player.UseHotbarItem(2);
                Check(other.m_stack == 3 && !bush.GetPicked(), "A new forage cycle inherited paid progress");

                var crop = Spawn(ZNetScene.instance.GetPrefab("sapling_carrot"), point - Vector3.right * 2).GetComponent<Plant>();
                hover.SetValue(Player, crop.gameObject);
                Player.UseHotbarItem(2);
                Check(other.m_stack == 3, "A freshly initialized plant consumed fertilizer before the health check");
                crop.m_needCultivatedGround = false;
                crop.m_biome = (Heightmap.Biome)(-1);
                crop.m_growTime = crop.m_growTimeMax = 1500f;
                State(crop).Set(ZDOVars.s_plantTime, ZNet.instance.GetTime().AddSeconds(-60).Ticks);
                AccessTools.Field(typeof(Plant), "m_spawnTime").SetValue(crop, Time.time - 30f);
                Player.UseHotbarItem(2);
                Check(other.m_stack == 1 && !crop.GetComponent<ZNetView>().IsValid(),
                    "Healthy crop did not mature through the native growth path");
                // The crosshair can still read the replaced plant in this frame.
                var hint = plugin.Config[new BepInEx.Configuration.ConfigDefinition("4 - Plants and Foraging", "Crop Hover Hint")];
                var previousHint = hint.BoxedValue;
                try
                {
                    hint.BoxedValue = Enum.Parse(hint.SettingType, "Off");
                    string vanillaHover = crop.GetHoverText();
                    hint.BoxedValue = Enum.Parse(hint.SettingType, "Detailed");
                    Check(crop.GetHoverText() == vanillaHover, "Replaced plant retained growth details");
                }
                finally { hint.BoxedValue = previousHint; }

                // Exercise the server receiver with a real character and target ZDO.
                // This synthetic peer does not test network delivery or an actual second client.
                bush.SetPicked(true);
                var actor = State(Player);
                var remote = new ZNetPeer(null, false) { m_uid = UnresponsiveOwner, m_characterID = actor.m_uid };
                var receive = mass.Assembly.GetType("Groundwork.FertilizerOwnership", true).GetMethod("Receive", Static);
                var generation = zdo.OwnerRevision;
                void Request(long uid, double expiry)
                {
                    var pkg = new ZPackage();
                    pkg.Write(uid);
                    pkg.Write(actor.m_uid);
                    pkg.Write(zdo.m_uid);
                    pkg.Write(generation);
                    pkg.Write(9123L);
                    pkg.Write(expiry);
                    pkg.SetPos(0);
                    receive.Invoke(null, new object[] { remote, pkg });
                }
                actor.SetOwner(UnresponsiveOwner);
                try
                {
                    double now = ZNet.instance.GetTimeSeconds();
                    Request(ZNet.GetUID(), now + 4);
                    Request(UnresponsiveOwner, now - 2);
                    Check(zdo.IsOwner() && zdo.OwnerRevision == generation, "Invalid connection or expired request granted ownership");
                    Request(UnresponsiveOwner, now + 4);
                    Check(zdo.GetOwner() == UnresponsiveOwner && zdo.OwnerRevision == generation + 1 &&
                        zdo.GetLong("Groundwork_FertilizerGrant") == 9123 && other.m_stack == 1 && bush.GetPicked(),
                        "A valid handoff failed or changed inventory/growth before replicated authority");
                    zdo.SetOwner(ZNet.GetUID());
                    Request(UnresponsiveOwner, now + 4);
                    Check(zdo.IsOwner(), "A duplicate request reacquired ownership");
                }
                finally
                {
                    actor.SetOwner(ZNet.GetUID());
                    zdo.SetOwner(ZNet.GetUID());
                }

                var path = System.IO.Path.Combine(Paths.ConfigPath, "Groundwork", "fertilizer.yml");
                string originalRules = System.IO.File.ReadAllText(path);
                try
                {
                    System.IO.File.WriteAllText(path, "Pukeberries: 73\n");
                    float deadline = Time.realtimeSinceStartup + 6f;
                    while (Tooltip() == tooltip && Time.realtimeSinceStartup < deadline)
                        yield return new WaitForSecondsRealtime(0.1f);
                    string edited = Tooltip();
                    Check(edited != tooltip && edited != ordinaryTooltip && edited.Contains("13"), "Editing seconds did not update the live item tooltip");
                    System.IO.File.WriteAllText(path, "Pukeberries: -1\n");
                    yield return new WaitForSecondsRealtime(1f);
                    Check(Tooltip() == edited, "An invalid live edit displaced the valid rules");
                    System.IO.File.WriteAllText(path, "{}\n");
                    deadline = Time.realtimeSinceStartup + 6f;
                    while (Tooltip() != ordinaryTooltip && Time.realtimeSinceStartup < deadline)
                        yield return new WaitForSecondsRealtime(0.1f);
                    Check(Tooltip() == ordinaryTooltip, "Empty fertilizer mapping did not remove the tooltip");
                }
                finally { System.IO.File.WriteAllText(path, originalRules); }
            }
            finally { toggle.BoxedValue = previous; }
            yield break;
        }

        internal void RemoteOwner()
        {
            participants = (HashSet<long>)authority.GetField("Participants", Static)?.GetValue(null);
            if (participants != null)
                addedParticipant = participants.Add(UnresponsiveOwner);
            else
            {
                var ranges = (Dictionary<long, float>)authority.GetField("PeerRanges", Static).GetValue(null);
                if (ranges.TryGetValue(UnresponsiveOwner, out float previous)) oldRange = previous;
                ranges[UnresponsiveOwner] = (float)catalog.GetProperty("Range", Static).GetValue(null);
            }
            remote = true;
            State(Chest).SetOwner(UnresponsiveOwner);
            Invalidate();
        }

        private void Invalidate() => catalog.GetMethod("Invalidate", Static).Invoke(null, null);

        public void Dispose()
        {
            creating = false;
            fixturePatches.UnpatchSelf();
            foreach (var token in requests) token?.Dispose();
            pendingField?.SetValue(null, null);
            var proofs = authority == null ? null : (IDictionary)authority.GetField("Unverified", Static).GetValue(null);
            for (int i = spawned.Count - 1; i >= 0; i--)
            {
                if (!spawned[i]) continue;
                var view = spawned[i].GetComponent<ZNetView>();
                if (view && view.IsValid())
                {
                    proofs?.Remove(view.GetZDO().m_uid);
                    view.GetZDO().SetOwner(ZNet.GetUID());
                }
                ZNetScene.instance.Destroy(spawned[i]);
            }
            if (addedParticipant) participants.Remove(UnresponsiveOwner);
            if (remote && participants == null)
            {
                var ranges = (Dictionary<long, float>)authority.GetField("PeerRanges", Static).GetValue(null);
                if (oldRange.HasValue) ranges[UnresponsiveOwner] = oldRange.Value;
                else ranges.Remove(UnresponsiveOwner);
            }
            Player.m_localPlayer = oldPlayer;
            Player.m_localPlayerExists = oldLocalExists;
            if (oldPlayer) ZNet.instance.SetReferencePosition(oldPlayer.transform.position);
            if (MessageHud.instance) MessageHud.instance.enabled = oldHudEnabled;
            if (ZNetScene.instance) ZNetScene.instance.enabled = oldSceneEnabled;
            if (catalog != null) Invalidate();
        }
    }

    private static ZDO State(Component component) => component.GetComponent<ZNetView>().GetZDO();
    private static ZDO State(GameObject gameObject) => gameObject.GetComponent<ZNetView>().GetZDO();

    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
