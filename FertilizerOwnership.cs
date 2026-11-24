using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

// The inventory belongs to the player. Let the current simulation owner hand
// the plant to that player before either inventory or growth is changed.
internal static class FertilizerOwnership
{
    private const string Exchange = "Groundwork.Fertilizer.Handoff.1";
    private const string GrantKey = "Groundwork_FertilizerGrant";
    private const float Timeout = 5f;
    private static readonly HashSet<ZNetPeer> Connections = new();
    private static Coroutine? pending;
    internal static bool Waiting => pending != null;

    private static readonly AccessTools.FieldRef<List<PrivateArea>> Wards =
        AccessTools.StaticFieldRefAccess<List<PrivateArea>>(AccessTools.Field(typeof(PrivateArea), "m_allAreas"));
    private static readonly Func<PrivateArea, bool> IsEnabled = AccessTools.MethodDelegate<Func<PrivateArea, bool>>(
        AccessTools.DeclaredMethod(typeof(PrivateArea), "IsEnabled", Type.EmptyTypes));
    private static readonly Func<PrivateArea, Vector3, float, bool> IsInside = AccessTools.MethodDelegate<Func<PrivateArea, Vector3, float, bool>>(
        AccessTools.DeclaredMethod(typeof(PrivateArea), "IsInside", new[] { typeof(Vector3), typeof(float) }));
    private static readonly Func<PrivateArea, long, bool> IsPermitted = AccessTools.MethodDelegate<Func<PrivateArea, long, bool>>(
        AccessTools.DeclaredMethod(typeof(PrivateArea), "IsPermitted", new[] { typeof(long) }));

    internal static void Connect(ZNetPeer peer)
    {
        if (Connections.Add(peer))
        {
            peer.m_rpc.Register<ZPackage>(Exchange, (_, pkg) => Receive(peer, pkg));
            SoilDepletion.Connect(peer);
        }
    }

    internal static void Disconnect(ZNetPeer peer)
    {
        Connections.Remove(peer);
        peer.m_rpc.Unregister(Exchange);
        SoilDepletion.Disconnect(peer);
        if (peer.m_server) Cancel();
    }

    internal static void Shutdown()
    {
        Cancel();
        foreach (var peer in Connections)
        {
            peer.m_rpc.Unregister(Exchange);
            SoilDepletion.Disconnect(peer);
        }
        Connections.Clear();
    }

    private static void Cancel()
    {
        if (pending != null && GroundworkPlugin.Instance) GroundworkPlugin.Instance!.StopCoroutine(pending);
        pending = null;
    }

    internal static void Request(Player player, Component target, ZNetView view, ItemDrop.ItemData item, int index)
    {
        var net = ZNet.instance;
        var zdo = view.GetZDO();
        if (!net || !GroundworkPlugin.Instance || !zdo.HasOwner() || zdo.OwnerRevision == ushort.MaxValue ||
            !FertilizerSystem.TryGetSeconds(item, out int seconds))
        {
            FertilizerSystem.Unavailable(player);
            return;
        }

        long nonce = BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0);
        if (nonce == 0) nonce = 1;
        ushort generation = zdo.OwnerRevision;
        long cycle = zdo.GetLong(ZDOVars.s_pickedTime);
        var pkg = new ZPackage();
        pkg.Write(ZNet.GetUID());
        pkg.Write(player.GetZDOID());
        pkg.Write(zdo.m_uid);
        pkg.Write(generation);
        pkg.Write(nonce);
        pkg.Write(net.GetTimeSeconds() + Timeout);
        var peer = net.IsServer() ? net.GetPeer(zdo.GetOwner()) : net.GetServerPeer();
        if (peer == null || !peer.IsReady())
        {
            FertilizerSystem.Unavailable(player);
            return;
        }
        peer.m_rpc.Invoke(Exchange, pkg);
        pending = GroundworkPlugin.Instance!.StartCoroutine(WaitForGrant());

        IEnumerator WaitForGrant()
        {
            float deadline = Time.realtimeSinceStartup + Timeout;
            // StartCoroutine executes up to the first yield before returning its handle.
            yield return null;
            try
            {
                while (Time.realtimeSinceStartup < deadline && FertilizerSystem.Enabled && player && player == Player.m_localPlayer &&
                    !player.IsDead() && target && view && view.IsValid() && view.GetZDO() == zdo &&
                    ReferenceEquals(player.GetInventory().GetItemAt(index - 1, 0), item))
                {
                    if (zdo.IsOwner() && zdo.OwnerRevision == generation + 1 && zdo.GetLong(GrantKey) == nonce)
                    {
                        if (FertilizerSystem.HoverTarget(player) == target && zdo.GetLong(ZDOVars.s_pickedTime) == cycle &&
                            FertilizerSystem.TryGetSeconds(item, out int liveSeconds) && seconds == liveSeconds)
                        {
                            FertilizerSystem.Apply(player, target, view, item, index);
                            yield break;
                        }
                        break;
                    }
                    if (zdo.OwnerRevision > generation && !zdo.IsOwner()) break;
                    yield return null;
                }
                if (player && player == Player.m_localPlayer) FertilizerSystem.Unavailable(player);
            }
            finally { pending = null; }
        }
    }

    private static void Receive(ZNetPeer peer, ZPackage pkg)
    {
        // Two ZDOIDs (12 bytes each), two longs, one ushort and one double.
        if (!FertilizerSystem.Enabled || !peer.IsReady() || pkg.Size() != 50 || !ZNet.instance || !ZNetScene.instance) return;
        var net = ZNet.instance;
        if (!net.IsServer() && peer != net.GetServerPeer()) return;
        long requester = pkg.ReadLong();
        var character = pkg.ReadZDOID();
        var id = pkg.ReadZDOID();
        ushort generation = pkg.ReadUShort();
        long nonce = pkg.ReadLong();
        double ttl = pkg.ReadDouble() - net.GetTimeSeconds();
        if (!(ttl > 0 && ttl <= Timeout + 2) || nonce == 0 || generation == ushort.MaxValue) return;
        if (net.IsServer() && (requester != peer.m_uid || character != peer.m_characterID)) return;
        var actor = ZDOMan.instance.GetZDO(character);
        var state = ZDOMan.instance.GetZDO(id);
        if (actor == null || state == null || actor.GetOwner() != requester || !Game.instance || !Game.instance.m_playerPrefab ||
            actor.GetPrefab() != Game.instance.m_playerPrefab.name.GetStableHashCode() || actor.GetBool(ZDOVars.s_dead) ||
            state.OwnerRevision != generation || state.GetOwner() == requester || !state.HasOwner()) return;
        long playerId = actor.GetLong(ZDOVars.s_playerID);
        var playerPrefab = Game.instance.m_playerPrefab.GetComponent<Player>();
        if (playerId == 0 || (net.IsServer() && peer.m_playerID != 0 && playerId != peer.m_playerID) || !playerPrefab ||
            !(Vector3.Distance(actor.GetPosition(), state.GetPosition()) <= playerPrefab.m_maxInteractDistance)) return;

        var prefab = ZNetScene.instance.GetPrefab(state.GetPrefab());
        if (!prefab || (!prefab.GetComponent<Plant>() && !prefab.GetComponent<Pickable>())) return;
        if (net.IsServer() && !state.IsOwner())
        {
            var owner = net.GetPeer(state.GetOwner());
            if (owner != null && owner.IsReady()) owner.m_rpc.Invoke(Exchange, pkg);
            return;
        }
        var instance = ZNetScene.instance.FindInstance(id);
        if (!state.IsOwner() || !instance || !AllowsPlayer(instance.transform.position, playerId)) return;
        var view = instance.GetComponent<ZNetView>();
        if (!view || !view.IsValid() || view.GetZDO() != state) return;
        var plant = instance.GetComponent<Plant>();
        var pickable = instance.GetComponent<Pickable>();
        if (!plant && (!FarmingSkillSystem.IsForagingTarget(pickable) || !pickable.GetPicked() ||
            pickable.GetEnabled != 1 || pickable.m_spawnCheck != null)) return;
        // A unique data stamp must replicate with the owner's state. Seeing the
        // new owner revision alone cannot establish that the paid work is current.
        state.Set(GrantKey, nonce);
        state.SetOwner(requester);
        ZDOMan.instance.ForceSendZDO(requester, id);
    }

    private static bool AllowsPlayer(Vector3 point, long playerId)
    {
        // Match vanilla CheckAccess's default overlapping-ward policy for a
        // remote character. HaveLocalAccess would check the simulation owner's player.
        bool covered = false;
        foreach (var ward in Wards())
        {
            if (!ward || !IsEnabled(ward) || !IsInside(ward, point, 0f)) continue;
            covered = true;
            if (ward.GetComponent<Piece>()?.GetCreator() == playerId || IsPermitted(ward, playerId)) return true;
        }
        return !covered;
    }
}

[HarmonyPatch(typeof(ZRoutedRpc), nameof(ZRoutedRpc.AddPeer))]
internal static class FertilizerConnectPatch
{
    private static void Postfix(ZNetPeer peer) => FertilizerOwnership.Connect(peer);
}

[HarmonyPatch(typeof(ZRoutedRpc), nameof(ZRoutedRpc.RemovePeer))]
internal static class FertilizerDisconnectPatch
{
    private static void Prefix(ZNetPeer peer) => FertilizerOwnership.Disconnect(peer);
}
