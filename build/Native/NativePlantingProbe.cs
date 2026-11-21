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
public static class NativePlantingProbe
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
        if (!string.Equals(new System.IO.DirectoryInfo(Paths.GameRootPath).Name, IsolatedFolder, StringComparison.OrdinalIgnoreCase))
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
            ("OriginalPlacePieceCommitsExactCreatedPlants", NativeCreation),
            ("SecondFailureRetainsFirstPlantAndPayment", PartialFailure),
            ("ExceptionAfterReceiptRetainsPlantAndPayment", AfterReceiptFailure),
            ("CancelBeforeSecondUnitRetainsFirstOnly", PartialCancellation),
            ("CancelWhileAwaitingOwnerCreatesNoPlant", PendingCancellation)
        };
        int passed = 0;
        foreach (var test in cases)
        {
            Fixture fixture = null;
            IEnumerator steps = null;
            Exception failure = null;
            try { fixture = new Fixture(log); fixture.Initialize(); steps = test.Test(fixture); }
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
            if (failure != null) { log($"GW_CFC_FAIL {test.Name} after {passed}: {failure}"); yield break; }
            passed++;
            log("GW_CFC_PASS " + test.Name);
        }
        log($"GW_CFC_SUITE_PASS {passed} native planting groups; actual original PlacePiece and committed network crops, controlled owner wait; no real client login/input simulation");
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

    private sealed class Fixture : IDisposable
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
            Chest = Spawn(ZNetScene.instance.GetPrefab("piece_chest_wood"), point + Vector3.forward).GetComponent<Container>();
            State(Chest).Set(ZDOVars.s_creator, Player.GetPlayerID());
            Chest.m_checkGuardStone = false;
            Chest.m_privacy = Container.PrivacySetting.Public;
            Box.RemoveAll();
            Invalidate();
            fixturePatches.Patch(AccessTools.DeclaredPropertyGetter(typeof(PlatformManager), nameof(PlatformManager.DistributionPlatform)),
                postfix: new HarmonyMethod(typeof(NativePlantingProbe), nameof(SupplyHeadlessIdentity)));
            log("GW_CFC_PLATFORM synthetic local identity only inside fixture PlacePiece; original creation, creator writes and effects retained");
            log("GW_CFC_PREFAB " + prefab.name + " resource=" + input.name);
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
                new object[] { plant.m_name, false, position, Quaternion.identity }, null);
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

        internal void RemoteOwner()
        {
            var ranges = (Dictionary<long, float>)authority.GetField("PeerRanges", Static).GetValue(null);
            if (ranges.TryGetValue(UnresponsiveOwner, out float previous)) oldRange = previous;
            ranges[UnresponsiveOwner] = (float)catalog.GetProperty("Range", Static).GetValue(null);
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
            if (remote)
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
