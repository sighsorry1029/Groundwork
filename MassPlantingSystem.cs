using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Groundwork;

internal static class MassPlantingSystem
{
    private const float GroupRotationStepDegrees = 15f;
    private const float AffordableCountCacheLifetimeSeconds = 0.2f;
    private const float FallbackPlantPositionTolerance = 0.05f;
    private const int FirstMassPlantingUnlockLevel = 20;
    private static readonly int MagecapSaplingHash = "sapling_magecap".GetStableHashCode();
    private static readonly int[] MassPlantCountOptions = [5, 10, 15, 20, 25];
    private static readonly int OriginalGhostColorProperty = Shader.PropertyToID("_Color");
    private static readonly int OriginalGhostEmissionColorProperty = Shader.PropertyToID("_EmissionColor");
    private static readonly Collider[] SpaceHits = new Collider[128];
    private static readonly List<PlantSlot> PlantSlots = [];
    private static readonly List<Vector3> ReservedPlantPositions = [];
    private static readonly List<Vector3> PreviewReservedPlantPositions = [];
    private static readonly List<PlantPreviewGhost> PreviewGhosts = [];
    private static readonly List<Renderer> GhostRenderers = [];
    private static readonly MethodInfo? UpdatePlacementGhostMethod = AccessTools.Method(typeof(Player), "UpdatePlacementGhost", [typeof(bool)]);

    private static bool _gridPlantingMode;
    private static bool _placingBatch;
    private static bool _showingMassBuildHints;
    private static int _selectedPlantCount;
    private static Player? _activePlantSelectionPlayer;
    private static string? _activePlantSelectionKey;
    private static Vector3 _activePlantGroupRight;
    private static Vector3 _activePlantGroupForward;
    private static bool _gridPlantGroupRotated;
    private static bool _suppressPlayerUpdateMouseWheel;
    private static bool _hasCapturedPlayerUpdateScroll;
    private static float _capturedPlayerUpdateScroll;
    private static int _spaceMask;
    private static KeyHintCell? _fallbackBuildHint;
    private static TextMeshProUGUI? _gridHint;
    private static TextMeshProUGUI? _copyHint;
    private static KeyHints? _activeKeyHints;
    private static KeyHintCell? _gridHintSlot;
    private static KeyHintCell? _cycleHintSlot;
    private static KeyHintCell? _massHintSlot;
    private static GameObject? _limitLabelObject;
    private static TextMeshProUGUI? _limitLabelText;
    private static GameObject? _previewSourceGhost;
    private static GameObject? _hiddenOriginalGhost;
    private static GameObject? _invalidOriginalGhost;
    private static PendingPlantPlacement? _pendingPlantPlacement;
    private static SharedPlantingBatch? _sharedPlantingBatch;
    private static bool _reportedPlantAwakeHandoffFallback;
    private static Recipe? _requirementProbeRecipe;
    private static Player? _affordableCountCachePlayer;
    private static Piece? _affordableCountCachePiece;
    private static int _affordableCountCacheWanted;
    private static int _affordableCountCacheValue;
    private static float _affordableCountCacheExpiresAt;
    private static readonly Dictionary<TextMeshProUGUI, string> OriginalHintTexts = [];
    private static readonly Dictionary<Renderer, bool> OriginalGhostRendererStates = [];
    private static readonly Dictionary<Renderer, MaterialPropertyBlock> OriginalGhostPropertyBlocks = [];
    private static readonly MaterialPropertyBlock InvalidOriginalGhostPropertyBlock = new();

    private enum PlacementFailure
    {
        None,
        NoBuildZone,
        PrivateZone,
        NeedCultivated,
        WrongSoil,
        NeedDirt,
        WrongBiome,
        NoGround,
        MoreSpace,
        DeepSnow,
        NoSnow,
        Invalid
    }

    private readonly struct PlantSlot(Vector3 offset, int index, float distanceSquared)
    {
        internal readonly Vector3 Offset = offset;
        internal readonly int Index = index;
        internal readonly float DistanceSquared = distanceSquared;
    }

    private readonly struct PlacementCapacity(int count, int stamina, int durability)
    {
        internal readonly int Count = count;
        internal readonly int Stamina = stamina;
        internal readonly int Durability = durability;
    }

    private sealed class PendingPlantPlacement(string plantName, bool isPickable, Vector3 position, Quaternion rotation)
    {
        internal readonly string PlantName = plantName;
        internal readonly bool IsPickable = isPickable;
        internal readonly Vector3 Position = position;
        internal readonly Quaternion Rotation = rotation;
        internal bool Consumed;
        internal GameObject? Created;
        internal Action? CommitMaterial;
        internal bool MaterialCommitAttempted;
        internal bool MaterialCommitted;
        internal bool CostsPaid;
    }

    private sealed class SharedPlantingBatch(Player player, Piece piece, Plant? plant, ItemDrop.ItemData tool,
        GameObject ghost, Vector3 position, Quaternion rotation, int selectedCount, string[] names, int[] amounts,
        (float Step, float TightRadius) spacing)
    {
        internal readonly Player Player = player;
        internal readonly Piece Piece = piece;
        internal readonly Plant? Plant = plant;
        internal readonly ItemDrop.ItemData Tool = tool;
        internal readonly GameObject Ghost = ghost;
        internal readonly Vector3 Position = position;
        internal readonly Quaternion Rotation = rotation;
        internal readonly Vector3 PlayerPosition = player.transform.position;
        // Zero means mass planting is off, even though the request places one instance.
        internal readonly int SelectedCount = selectedCount;
        internal readonly (float Step, float TightRadius) Spacing = spacing;
        internal readonly bool GridMode = _gridPlantingMode;
        internal readonly bool GridRotated = _gridPlantGroupRotated;
        internal readonly Vector3 GroupRight = _activePlantGroupRight;
        internal readonly Vector3 GroupForward = _activePlantGroupForward;
        internal readonly string[] Names = names;
        internal readonly int[] Amounts = amounts;
        internal readonly List<(Vector3 Position, Quaternion Rotation)> Targets = [];
        internal IDisposable? Token;
        internal PendingPlantPlacement? Current;
        internal int Committed;
        internal bool RefreshGhost;
        internal bool Closed;
    }

    private sealed class PlantPreviewGhost
    {
        private static readonly int ColorProperty = Shader.PropertyToID("_Color");
        private static readonly int EmissionColorProperty = Shader.PropertyToID("_EmissionColor");
        private readonly List<Renderer> _renderers = [];
        private readonly MaterialPropertyBlock _propertyBlock = new();

        internal PlantPreviewGhost(GameObject sourceGhost, int index)
        {
            Root = new GameObject($"Groundwork_MassPlantPreview_{index}");
            Root.layer = sourceGhost.layer;
            Root.transform.SetPositionAndRotation(sourceGhost.transform.position, sourceGhost.transform.rotation);
            Root.transform.localScale = sourceGhost.transform.lossyScale;
            CopyMeshRenderers(sourceGhost);
            Root.SetActive(false);
        }

        internal GameObject Root { get; }
        internal bool IsAlive => Root != null;
        internal bool HasRenderers => _renderers.Count > 0;

        internal void SetActive(bool active)
        {
            if (Root != null)
            {
                Root.SetActive(active);
            }
        }

        internal void SetPositionAndRotation(Vector3 position, Quaternion rotation)
        {
            if (Root != null)
            {
                Root.transform.SetPositionAndRotation(position, rotation);
            }
        }

        internal void SetInvalid(bool invalid)
        {
            foreach (Renderer renderer in _renderers)
            {
                if (renderer == null)
                {
                    continue;
                }

                if (!invalid)
                {
                    renderer.SetPropertyBlock(null);
                    continue;
                }

                _propertyBlock.Clear();
                _propertyBlock.SetColor(ColorProperty, new Color(1f, 0.15f, 0.1f, 0.55f));
                _propertyBlock.SetColor(EmissionColorProperty, new Color(1f, 0.05f, 0.02f, 0.4f));
                renderer.SetPropertyBlock(_propertyBlock);
            }
        }

        internal void Destroy()
        {
            if (Root != null)
            {
                Object.Destroy(Root);
            }
        }

        private void CopyMeshRenderers(GameObject sourceGhost)
        {
            MeshRenderer[] sourceRenderers = sourceGhost.GetComponentsInChildren<MeshRenderer>(includeInactive: false);
            foreach (MeshRenderer sourceRenderer in sourceRenderers)
            {
                if (!IsPreviewSourceRendererVisible(sourceGhost, sourceRenderer))
                {
                    continue;
                }

                MeshFilter sourceFilter = sourceRenderer.GetComponent<MeshFilter>();
                if (sourceFilter == null || sourceFilter.sharedMesh == null)
                {
                    continue;
                }

                GameObject child = new(sourceRenderer.gameObject.name);
                child.layer = sourceRenderer.gameObject.layer;
                child.transform.SetPositionAndRotation(sourceRenderer.transform.position, sourceRenderer.transform.rotation);
                child.transform.localScale = sourceRenderer.transform.lossyScale;
                child.transform.SetParent(Root.transform, worldPositionStays: true);

                MeshFilter filter = child.AddComponent<MeshFilter>();
                filter.sharedMesh = sourceFilter.sharedMesh;

                MeshRenderer renderer = child.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = sourceRenderer.sharedMaterials;
                renderer.shadowCastingMode = sourceRenderer.shadowCastingMode;
                renderer.receiveShadows = sourceRenderer.receiveShadows;
                renderer.lightProbeUsage = sourceRenderer.lightProbeUsage;
                renderer.reflectionProbeUsage = sourceRenderer.reflectionProbeUsage;
                _renderers.Add(renderer);
            }
        }
    }

    private static bool IsPreviewSourceRendererVisible(GameObject sourceGhost, Renderer sourceRenderer)
    {
        if (sourceRenderer.enabled)
        {
            return true;
        }

        // Batch preview hiding disables the source ghost after its first copies are made.
        return _hiddenOriginalGhost == sourceGhost &&
               OriginalGhostRendererStates.TryGetValue(sourceRenderer, out bool wasEnabled) &&
               wasEnabled;
    }

    // Placement interception and preview.
    internal static bool TryInterceptPlace(Player player, Piece piece, ref bool result)
    {
        if (_sharedPlantingBatch != null && ReferenceEquals(_sharedPlantingBatch.Player, player))
        {
            // A held/repeated click cannot create another operation while the
            // first operation is waiting for an authoritative inventory.
            result = false;
            return false;
        }
        if (CultivationSystem.BlocksPlacement(piece))
        {
            result = false;
            return false;
        }
        if (_placingBatch || PathOfValheimanCompatSystem.OwnsPlanting(player, piece) ||
            !TryGetPlant(piece, out Plant? plantCandidate) ||
            UpdatePlacementGhostMethod == null)
        {
            return true;
        }

        Plant? plant = plantCandidate;

        int currentPlantCount = GetCurrentPlantCount(player, piece);
        bool wantsMassPlant = currentPlantCount > 1;
        bool wantsGridSnap = _gridPlantingMode;
        if (!wantsMassPlant && !wantsGridSnap && plant != null)
        {
            return true;
        }

        UpdatePlacementGhostMethod.Invoke(player, [true]);
        if (player.GetPlacementStatus() != Player.PlacementStatus.Valid)
        {
            return true;
        }

        GameObject? ghost = GameAccess.PlacementGhost(player);
        if (ghost == null)
        {
            return true;
        }

        Vector3 basePosition = ghost.transform.position;
        Quaternion rotation = ghost.transform.rotation;
        var spacing = ResolveSpacing(player, piece, plant, verifyHooks: true);
        if (wantsGridSnap)
        {
            basePosition = SnapToGrid(basePosition, spacing.Step);
            ghost.transform.position = basePosition;
        }

        int wantedCount = wantsMassPlant ? currentPlantCount : 1;
        PlacementCapacity capacity = ResolvePlacementCapacity(player, piece, wantedCount, forceResourceRefresh: true);
        int placeLimit = capacity.Count;
        if (placeLimit <= 0)
        {
            result = false;
            return false;
        }

        GetPlantingGroupAxes(player, ghost, wantsGridSnap, out Vector3 right, out Vector3 forward);
        BuildPlantSlots(wantedCount, spacing.Step, wantsGridSnap, player.transform.position - basePosition, right, forward);
        if (UsesSharedMaterials(player, piece))
        {
            BeginSharedPlanting(player, piece, plant, ghost, basePosition, rotation, currentPlantCount, placeLimit,
                wantsMassPlant, right, forward, spacing);
            // Player.Update must not perform its normal first-placement payment:
            // CFC settles materials and this batch settles every other cost.
            result = false;
            return false;
        }
        PlacementFailure firstFailure = PlacementFailure.None;
        int placed = 0;

        _placingBatch = true;
        bool interrupted = false;
        try
        {
            ReservedPlantPositions.Clear();
            Physics.SyncTransforms();
            for (int i = 0; i < PlantSlots.Count; i++)
            {
                if (i >= placeLimit || CultivationSystem.BlocksPlacement(piece))
                {
                    break;
                }

                PlantSlot slot = PlantSlots[i];
                Vector3 position = basePosition + right * slot.Offset.x + forward * slot.Offset.z;
                if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(position, out float groundHeight))
                {
                    position.y = groundHeight;
                }

                PlacementFailure failure = HasReservedPlantSpace(piece, plant, position, ReservedPlantPositions, spacing.TightRadius)
                    ? ValidatePlantPosition(player, piece, plant, position, spacing.TightRadius)
                    : PlacementFailure.MoreSpace;
                if (failure != PlacementFailure.None)
                {
                    if (firstFailure == PlacementFailure.None)
                    {
                        firstFailure = failure;
                    }

                    continue;
                }

                Quaternion plantRotation = ResolvePlantRotation(piece, rotation, basePosition, slot.Index, randomize: wantsMassPlant);
                ZLog.Log("Placed " + piece.gameObject.name);
                bool cheated = (player.GetInventory().ItemCheated(piece.m_resources) || player.NoCostCheat()) &&
                               !GameAccess.BypassCheatChecks;
                Game.instance?.IncrementPlayerStat(PlayerStatType.Builds, 1f, cheated);
                Game.instance?.GetPlayerProfile().IncrementStatBuildPiecePlaced(piece.m_name, 1f, cheated);
                PendingPlantPlacement pendingPlacement = new(
                    plant != null ? plant.m_name : Utils.GetPrefabName(piece.gameObject),
                    plant == null,
                    position,
                    plantRotation);
                _pendingPlantPlacement = pendingPlacement;
                try
                {
                    player.PlacePiece(piece, position, plantRotation, doAttack: placed == 0, cheated: cheated);
                }
                catch
                {
                    // A synchronous Plant.Awake/Piece.SetCreator handoff proves that the
                    // networked placement exists even if a later PlacePiece callback fails.
                    if (pendingPlacement.Consumed)
                    {
                        placed++;
                    }

                    throw;
                }
                finally
                {
                    if (ReferenceEquals(_pendingPlantPlacement, pendingPlacement))
                    {
                        _pendingPlantPlacement = null;
                    }
                }

                placed++;
                if (!pendingPlacement.Consumed)
                {
                    if (!_reportedPlantAwakeHandoffFallback)
                    {
                        _reportedPlantAwakeHandoffFallback = true;
                        GroundworkPlugin.ModLogger.LogWarning(
                            "A planted crop did not consume its synchronous placement handoff; using the physics lookup fallback.");
                    }

                    SyncPlacedPlantZdoFallback(piece, plant, position, plantRotation);
                }

                ReservedPlantPositions.Add(position);
            }
        }
        catch
        {
            interrupted = true;
            throw;
        }
        finally
        {
            _placingBatch = false;
            PlantSlots.Clear();
            ReservedPlantPositions.Clear();
            if (interrupted)
            {
                // Player.Update cannot perform its normal one-placement charge after
                // an exception, so settle every placement known to have completed.
                TryPayInterruptedPlacementCosts(player, piece, placed);
            }
        }

        if (placed <= 0)
        {
            ShowPlacementFailure(player, firstFailure);
            result = false;
            return false;
        }

        PayPlacementCosts(player, piece, placed - 1);
        RaiseExtraMassPlantSkill(player, placed - 1);
        InvalidateAffordableCountCache();
        result = true;
        return false;
    }

    internal static bool UsesSharedMaterials(Player player, Piece piece)
    {
        return CraftFromCompatSystem.ValidateContract() && player != null && piece != null &&
               player == Player.m_localPlayer && !_placingBatch &&
               !player.NoCostCheat() && !ZoneSystem.instance.GetGlobalKey(piece.FreeBuildKey()) &&
               !PathOfValheimanCompatSystem.OwnsPlanting(player, piece) && !CultivationSystem.BlocksPlacement(piece) &&
               TryGetPlant(piece, out Plant? plant) &&
               (plant == null || _gridPlantingMode || GetCurrentPlantCount(player, piece) > 1) &&
               CraftFromCompatSystem.TryCosts(piece, out _, out _);
    }

    private static void BeginSharedPlanting(Player player, Piece piece, Plant? plant, GameObject ghost,
        Vector3 basePosition, Quaternion rotation, int selectedCount, int placeLimit, bool randomize,
        Vector3 right, Vector3 forward, (float Step, float TightRadius) spacing)
    {
        ItemDrop.ItemData? tool = GameAccess.RightItem(player);
        if (tool == null || !CraftFromCompatSystem.TryCosts(piece, out string[] names, out int[] amounts))
        {
            PlantSlots.Clear();
            return;
        }
        var batch = new SharedPlantingBatch(player, piece, plant, tool, ghost, basePosition, rotation, selectedCount, names, amounts, spacing);
        PlacementFailure firstFailure = PlacementFailure.None;
        try
        {
            ReservedPlantPositions.Clear();
            Physics.SyncTransforms();
            for (int i = 0; i < PlantSlots.Count && i < placeLimit; i++)
            {
                PlantSlot slot = PlantSlots[i];
                Vector3 position = basePosition + right * slot.Offset.x + forward * slot.Offset.z;
                if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(position, out float height)) position.y = height;
                PlacementFailure failure = HasReservedPlantSpace(piece, plant, position, ReservedPlantPositions, spacing.TightRadius)
                    ? ValidatePlantPosition(player, piece, plant, position, spacing.TightRadius) : PlacementFailure.MoreSpace;
                if (failure != PlacementFailure.None)
                {
                    if (firstFailure == PlacementFailure.None) firstFailure = failure;
                    continue;
                }
                batch.Targets.Add((position, ResolvePlantRotation(piece, rotation, basePosition, slot.Index, randomize)));
                ReservedPlantPositions.Add(position);
            }
        }
        finally
        {
            PlantSlots.Clear();
            ReservedPlantPositions.Clear();
        }
        if (batch.Targets.Count == 0) { ShowPlacementFailure(player, firstFailure); return; }
        _sharedPlantingBatch = batch;
        try
        {
            IDisposable token = CraftFromCompatSystem.Request(player, piece, batch.Targets.Count,
                () => ValidateSharedPlanting(batch), (index, receipt) => ApplySharedPlanting(batch, index, receipt),
                index => RollbackSharedPlanting(batch, index), (count, status) => CompleteSharedPlanting(batch, count, status));
            // An API may complete synchronously; never retain a completed token.
            if (batch.Closed) token.Dispose();
            else batch.Token = token;
        }
        catch (Exception exception)
        {
            CompleteSharedPlanting(batch, batch.Committed, "failed");
            GroundworkPlugin.ModLogger.LogError("Could not request shared planting: " + exception.GetBaseException().Message);
        }
    }

    private static bool HasBatchPreview(SharedPlantingBatch batch, Player player) =>
        ReferenceEquals(batch.Player, player) && batch.Ghost != null &&
        ReferenceEquals(GameAccess.PlacementGhost(player), batch.Ghost) &&
        ReferenceEquals(player.GetSelectedPiece(), batch.Piece) && ReferenceEquals(GameAccess.RightItem(player), batch.Tool);

    private static bool HasBatchAim(SharedPlantingBatch batch) =>
        (batch.Ghost.transform.position - batch.Position).sqrMagnitude <= 0.0025f &&
        Quaternion.Angle(batch.Ghost.transform.rotation, batch.Rotation) <= 0.1f;

    internal static bool DeferInventoryPreview(Player player)
    {
        var batch = _sharedPlantingBatch;
        if (batch == null || !HasBatchPreview(batch, player) || !HasBatchAim(batch)) return false;
        batch.RefreshGhost = true;
        return true;
    }

    private static bool ValidateSharedPlanting(SharedPlantingBatch batch)
    {
        Player player = batch.Player;
        Piece piece = batch.Piece;
        if (batch.Closed || !ReferenceEquals(_sharedPlantingBatch, batch) ||
            player == null || piece == null || player != Player.m_localPlayer || player.IsDead() || player.IsTeleporting() ||
            !CraftFromCompatSystem.ValidateContract() || !CanUsePlantingControls(player) ||
            !HasBatchPreview(batch, player) || !HasBatchAim(batch) ||
            player.NoCostCheat() || ZoneSystem.instance.GetGlobalKey(piece.FreeBuildKey()) ||
            CultivationSystem.BlocksPlacement(piece) || GetCurrentPlantCount(player, piece) != batch.SelectedCount ||
            ResolveSpacing(player, piece, batch.Plant) != batch.Spacing ||
            _gridPlantingMode != batch.GridMode || (batch.GridMode && batch.GridRotated != _gridPlantGroupRotated) ||
            _activePlantGroupRight != batch.GroupRight || _activePlantGroupForward != batch.GroupForward ||
            (player.transform.position - batch.PlayerPosition).sqrMagnitude > 0.01f ||
            !CraftFromCompatSystem.TryCosts(piece, out string[] names, out int[] amounts) ||
            !names.SequenceEqual(batch.Names) || !amounts.SequenceEqual(batch.Amounts)) return false;
        if (piece.m_craftingStation != null &&
            !CraftingStation.HaveBuildStationInRange(piece.m_craftingStation.m_name, player.transform.position) &&
            !ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoWorkbench)) return false;
        return piece.m_dlc.Length == 0 || DLCMan.instance.IsDLCInstalled(piece.m_dlc);
    }

    private static void ApplySharedPlanting(SharedPlantingBatch batch, int index, Action receipt)
    {
        if (!ValidateSharedPlanting(batch) || index != batch.Committed || index < 0 || index >= batch.Targets.Count ||
            ResolveStaminaCount(batch.Player, 1) == 0 || ResolveDurabilityCount(batch.Player, 1) == 0)
            throw new InvalidOperationException("Planting context changed while waiting for materials.");
        (Vector3 position, Quaternion rotation) = batch.Targets[index];
        Physics.SyncTransforms();
        if (batch.Spacing.TightRadius > 0f && ResolveSpacing(batch.Player, batch.Piece, batch.Plant, verifyHooks: true) != batch.Spacing)
            throw new InvalidOperationException("Tight Beds changed while waiting for materials.");
        PlacementFailure failure = ValidatePlantPosition(batch.Player, batch.Piece, batch.Plant, position, batch.Spacing.TightRadius);
        if (failure != PlacementFailure.None) throw new InvalidOperationException("Planting target is no longer valid: " + failure);
        var pending = new PendingPlantPlacement(batch.Plant != null ? batch.Plant.m_name : Utils.GetPrefabName(batch.Piece.gameObject),
            batch.Plant == null, position, rotation);
        batch.Current = pending;
        pending.CommitMaterial = () =>
        {
            if (pending.MaterialCommitted) return;
            if (pending.MaterialCommitAttempted) throw new InvalidOperationException("Planting receipt failed and cannot be retried.");
            pending.MaterialCommitAttempted = true;
            receipt();
            pending.MaterialCommitted = true;
            batch.Committed++;
        };
        _pendingPlantPlacement = pending;
        _placingBatch = true;
        bool cheated = CraftFromCompatSystem.CurrentMaterialCheated && !GameAccess.BypassCheatChecks;
        try
        {
            CraftFromCompatSystem.ExecutePlacement(
                () => batch.Player.PlacePiece(batch.Piece, position, rotation, doAttack: index == 0, cheated: cheated),
                () => pending.Consumed,
                pending.CommitMaterial);
        }
        finally
        {
            if (ReferenceEquals(_pendingPlantPlacement, pending)) _pendingPlantPlacement = null;
            _placingBatch = false;
            TerrainModifier.SetTriggerOnPlaced(trigger: false);
            // Material payment is already committed. A later effect/skill error
            // must never refund a crop which has been created in the world.
            if (pending.MaterialCommitted && !pending.CostsPaid)
            {
                pending.CostsPaid = true;
                PaySharedPlacementCosts(batch, index, cheated);
            }
        }
    }

    // Injected immediately after the original Instantiate call, before creator,
    // IPlaced callbacks, animation and effects can throw or reenter other mods.
    internal static GameObject RecordMaterialPlacement(GameObject created)
    {
        PendingPlantPlacement? pending = _pendingPlantPlacement;
        if (pending?.CommitMaterial == null) return created;
        pending.Created = created;
        ZNetView? view = created != null ? created.GetComponent<ZNetView>() : null;
        if (view == null || !view.IsValid() || !view.IsOwner())
            throw new InvalidOperationException("A planted crop has no local authoritative network object.");
        pending.Consumed = true;
        ConfirmMaterialPlacement(pending, view.GetZDO());
        return created!;
    }

    private static void ConfirmMaterialPlacement(PendingPlantPlacement pending, ZDO state)
    {
        if (pending.CommitMaterial == null) return;
        // Vanilla writes this near the end of PlacePiece. Preserve provenance
        // before receipt as well, in case a later placement callback throws.
        if (CraftFromCompatSystem.CurrentMaterialCheated && !GameAccess.BypassCheatChecks)
            GameAccess.SetCheated(state, true);
        pending.CommitMaterial();
    }

    private static void RollbackSharedPlanting(SharedPlantingBatch batch, int index)
    {
        PendingPlantPlacement? pending = batch.Current;
        if (pending == null || pending.MaterialCommitted) return;
        GameObject? created = pending.Created;
        if (created == null) return;
        ZNetView? view = created.GetComponent<ZNetView>();
        if (view != null && view.IsValid())
        {
            if (!view.IsOwner() || ZNetScene.instance == null)
                throw new InvalidOperationException("Cannot roll back a crop whose network authority changed.");
            ZNetScene.instance.Destroy(created);
        }
        else Object.Destroy(created);
        pending.Created = null;
    }

    private static void PaySharedPlacementCosts(SharedPlantingBatch batch, int index, bool cheated)
    {
        Player player = batch.Player;
        player.UseStamina(GetBuildStamina(player));
        if (batch.Tool.m_shared.m_useDurability) batch.Tool.m_durability -= GetPlaceDurability(player, batch.Tool);
        Game.instance?.IncrementPlayerStat(PlayerStatType.Builds, 1f, cheated);
        Game.instance?.GetPlayerProfile().IncrementStatBuildPiecePlaced(batch.Piece.m_name, 1f, cheated);
        if (index != 0) { RaiseExtraMassPlantSkill(player, 1); return; }
        GameAccess.LastToolUseTime(player) = Time.time;
        Hud.instance?.m_buildUi?.AddRecentPiece(batch.Piece);
        Skills.SkillType skill = player.GetBuildTool().m_skill;
        if (skill != Skills.SkillType.None)
        {
            if (skill == Skills.SkillType.Crafting) Game.instance?.IncrementPlayerStat(PlayerStatType.BuiltPieces);
            if (GameAccess.BuildRemoveDebt(player) > 0) GameAccess.BuildRemoveDebt(player)--;
            else
            {
                player.RaiseSkill(skill);
                if (skill == Skills.SkillType.Crafting) Game.instance?.IncrementPlayerStat(PlayerStatType.BuiltPiecesNoDebt);
            }
        }
        batch.Tool.m_shared.m_buildEffect.Create(player.transform.position, Quaternion.identity, null, 1f, -1, player.GetZDOID());
    }

    private static void CompleteSharedPlanting(SharedPlantingBatch batch, int count, string status)
    {
        if (batch.Closed) return;
        batch.Closed = true;
        batch.Token = null;
        batch.Current = null;
        if (ReferenceEquals(_sharedPlantingBatch, batch)) _sharedPlantingBatch = null;
        InvalidateAffordableCountCache();
        if (count != batch.Committed)
            GroundworkPlugin.ModLogger.LogError($"Shared planting completion mismatch: created {batch.Committed}, paid {count}, {status}.");
        else if (status == "failed" || status == "interrupted" || status == "rollback-failed")
            GroundworkPlugin.ModLogger.LogWarning($"Shared planting stopped after {count} created crops ({status}).");
        if (batch.RefreshGhost && batch.Player != null && batch.Player == Player.m_localPlayer &&
            HasBatchPreview(batch, batch.Player) && HasBatchAim(batch))
            CraftFromCompatSystem.RefreshPlacementGhost(batch.Player);
    }

    private static void CancelSharedPlanting()
    {
        SharedPlantingBatch? batch = _sharedPlantingBatch;
        if (batch == null) return;
        IDisposable? token = batch.Token;
        batch.Token = null;
        // The API owns source snapshots; cancellation can only return unused
        // units and must retain all already committed placements.
        token?.Dispose();
        if (!batch.Closed) CompleteSharedPlanting(batch, batch.Committed, "cancelled");
    }

    internal static void TrySnapPlacementGhost(Player player)
    {
        if (_placingBatch || PathOfValheimanCompatSystem.OwnsPlanting(player) ||
            !_gridPlantingMode ||
            player.GetPlacementStatus() != Player.PlacementStatus.Valid ||
            !TryGetSelectedPlant(player, out Piece? pieceCandidate, out Plant? plant))
        {
            return;
        }

        GameObject? ghost = GameAccess.PlacementGhost(player);
        if (ghost == null)
        {
            return;
        }

        ghost.transform.position = SnapToGrid(ghost.transform.position, ResolveSpacing(player, pieceCandidate!, plant).Step);
    }

    internal static void UpdatePlacementPreview(Player player)
    {
        if (_placingBatch || PathOfValheimanCompatSystem.OwnsPlanting(player) ||
            !TryGetSelectedPlant(player, out Piece? pieceCandidate, out Plant? plantCandidate))
        {
            ClearPlacementPreview();
            return;
        }

        Piece piece = pieceCandidate!;
        Plant? plant = plantCandidate;
        int currentPlantCount = GetCurrentPlantCount(player, piece);
        GameObject? ghost = GameAccess.PlacementGhost(player);
        if (ghost == null || !ghost.activeInHierarchy)
        {
            ClearPlacementPreview();
            return;
        }

        var spacing = ResolveSpacing(player, piece, plant);
        if (currentPlantCount <= 1)
        {
            UpdateSinglePlantPreview(player, piece, plant, ghost, spacing.TightRadius);
            return;
        }

        Vector3 basePosition = ghost.transform.position;
        Quaternion rotation = ghost.transform.rotation;
        if (_gridPlantingMode)
        {
            basePosition = SnapToGrid(basePosition, spacing.Step);
        }

        int wantedCount = currentPlantCount;
        PlacementCapacity capacity = ResolvePlacementCapacity(player, piece, wantedCount, forceResourceRefresh: false);
        GetPlantingGroupAxes(player, ghost, _gridPlantingMode, out Vector3 right, out Vector3 forward);
        BuildPlantSlots(wantedCount, spacing.Step, _gridPlantingMode, player.transform.position - basePosition, right, forward);

        EnsurePreviewGhosts(ghost, wantedCount);
        if (PreviewGhosts.Count == 0)
        {
            SetOriginalGhostVisualHidden(null, false);
            HideLimitLabel();
            return;
        }

        SetOriginalGhostInvalid(null, false);
        SetOriginalGhostVisualHidden(ghost, true);
        UpdateLimitLabel(basePosition, capacity, wantedCount);

        PreviewReservedPlantPositions.Clear();
        try
        {
            for (int i = 0; i < PreviewGhosts.Count; i++)
            {
                PlantPreviewGhost preview = PreviewGhosts[i];
                bool active = i < PlantSlots.Count;
                preview.SetActive(active);
                if (!active)
                {
                    continue;
                }

                PlantSlot slot = PlantSlots[i];
                Vector3 position = basePosition + right * slot.Offset.x + forward * slot.Offset.z;
                if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(position, out float groundHeight))
                {
                    position.y = groundHeight;
                }

                Quaternion plantRotation = ResolvePlantRotation(piece, rotation, basePosition, slot.Index, randomize: false);
                preview.SetPositionAndRotation(position, plantRotation);
                bool invalid =
                    i >= capacity.Count ||
                    !HasReservedPlantSpace(piece, plant, position, PreviewReservedPlantPositions, spacing.TightRadius) ||
                    ValidatePlantPosition(player, piece, plant, position, spacing.TightRadius) != PlacementFailure.None;
                preview.SetInvalid(invalid);
                if (!invalid)
                {
                    PreviewReservedPlantPositions.Add(position);
                }
            }
        }
        finally
        {
            PreviewReservedPlantPositions.Clear();
        }
    }

    private static void UpdateSinglePlantPreview(Player player, Piece piece, Plant? plant, GameObject ghost, float tightRadius)
    {
        foreach (PlantPreviewGhost preview in PreviewGhosts)
        {
            preview.SetActive(false);
        }

        SetOriginalGhostVisualHidden(null, false);
        HideLimitLabel();

        Vector3 position = ghost.transform.position;
        if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(position, out float groundHeight))
        {
            position.y = groundHeight;
        }

        bool invalid = player.GetPlacementStatus() != Player.PlacementStatus.Valid ||
                       ValidatePlantPosition(player, piece, plant, position, tightRadius) != PlacementFailure.None;
        SetOriginalGhostInvalid(ghost, invalid);
    }

    // Input capture and build hint UI.
    internal static void UpdateInput(Player player)
    {
        if (_sharedPlantingBatch != null && !ValidateSharedPlanting(_sharedPlantingBatch)) CancelSharedPlanting();
        if (player != Player.m_localPlayer)
        {
            ClearActivePlantSelection();
            return;
        }

        if (!CanUsePlantingControls(player))
        {
            return;
        }

        if (!TryGetSelectedPlant(player, out Piece? pieceCandidate, out _))
        {
            if (pieceCandidate != null)
            {
                ClearActivePlantSelection();
            }

            return;
        }

        EnsureActivePlantSelection(player, pieceCandidate!);
        if (!TryHandleMassPlantWheel(player))
        {
            TryHandlePlantGroupRotationWheel(player);
        }

        if (GroundworkToolsDomain.ToggleGridPlantingHotkey.IsKeyDown())
        {
            _gridPlantingMode = !_gridPlantingMode;
            RefreshBuildHintUi();
        }
    }

    internal static bool ShouldSuppressCameraZoomInput()
    {
        Player? player = Player.m_localPlayer;
        if (player == null ||
            !player.InPlaceMode() ||
            !TryGetSelectedPlant(player, out Piece? piece, out _) ||
            piece == null)
        {
            return false;
        }

        return IsMassPlantingEnabled() && IsMassPlantWheelModifierHeld() ||
               GetCurrentPlantCount(player, piece) > 1;
    }

    internal static void BeginPlayerUpdateInput(Player player)
    {
        ClearPlayerUpdateInput();
        if (player != Player.m_localPlayer ||
            !CanUsePlantingControls(player) ||
            !TryGetSelectedPlant(player, out Piece? piece, out _) ||
            piece == null)
        {
            return;
        }

        bool modifierHeld = IsMassPlantingEnabled() && IsMassPlantWheelModifierHeld();
        bool rotatesGroup = !modifierHeld && GetCurrentPlantCount(player, piece) > 1;
        if (!modifierHeld && !rotatesGroup)
        {
            return;
        }

        _capturedPlayerUpdateScroll = ZInput.GetMouseScrollWheel();
        _hasCapturedPlayerUpdateScroll = true;
        _suppressPlayerUpdateMouseWheel = Mathf.Abs(_capturedPlayerUpdateScroll) >= 0.01f;
    }

    internal static void EndPlayerUpdateInputSuppression()
    {
        _suppressPlayerUpdateMouseWheel = false;
    }

    internal static void ClearPlayerUpdateInput()
    {
        _suppressPlayerUpdateMouseWheel = false;
        _hasCapturedPlayerUpdateScroll = false;
        _capturedPlayerUpdateScroll = 0f;
    }

    private static bool CanUsePlantingControls(Player player)
    {
        return !PathOfValheimanCompatSystem.OwnsPlanting(player) && player.InPlaceMode() &&
               !Hud.IsPieceSelectionVisible() &&
               !Hud.InRadial() &&
               !InventoryGui.IsVisible() &&
               !Menu.IsVisible() &&
               !Console.IsVisible() &&
               (Chat.instance == null || !Chat.instance.HasFocus());
    }

    internal static void Shutdown()
    {
        CancelSharedPlanting();
        RestoreBuildHints();
        RestoreBuildHintSlots();

        SetOriginalGhostVisualHidden(null, false);
        RestoreOriginalGhostPropertyBlocks();
        DestroyPreviewGhosts();

        GameObject? fallbackHintRoot = _fallbackBuildHint?.Root;
        if (fallbackHintRoot != null)
        {
            Object.Destroy(fallbackHintRoot);
        }

        GameObject? massHintRoot = _massHintSlot?.Root;
        if (massHintRoot != null &&
            !ReferenceEquals(massHintRoot, fallbackHintRoot) &&
            string.Equals(massHintRoot.name, "Groundwork_MassPlantHint", StringComparison.Ordinal))
        {
            Object.Destroy(massHintRoot);
        }

        if (_limitLabelObject != null)
        {
            Object.Destroy(_limitLabelObject);
        }

        if (_requirementProbeRecipe != null)
        {
            Object.Destroy(_requirementProbeRecipe);
        }

        _gridPlantingMode = false;
        _placingBatch = false;
        _showingMassBuildHints = false;
        ClearActivePlantSelection();
        ClearPlayerUpdateInput();
        PlantSlots.Clear();
        ReservedPlantPositions.Clear();
        PreviewReservedPlantPositions.Clear();
        GhostRenderers.Clear();
        Array.Clear(SpaceHits, 0, SpaceHits.Length);

        _spaceMask = 0;
        _fallbackBuildHint = null;
        _gridHint = null;
        _copyHint = null;
        _activeKeyHints = null;
        _gridHintSlot = null;
        _cycleHintSlot = null;
        _massHintSlot = null;
        _limitLabelObject = null;
        _limitLabelText = null;
        _hiddenOriginalGhost = null;
        _invalidOriginalGhost = null;
        _pendingPlantPlacement = null;
        _reportedPlantAwakeHandoffFallback = false;
        _requirementProbeRecipe = null;
        _affordableCountCachePlayer = null;
        _affordableCountCachePiece = null;
        _affordableCountCacheWanted = 0;
        _affordableCountCacheValue = 0;
        _affordableCountCacheExpiresAt = 0f;
        OriginalHintTexts.Clear();
        OriginalGhostRendererStates.Clear();
        OriginalGhostPropertyBlocks.Clear();
        InvalidOriginalGhostPropertyBlock.Clear();
    }

    internal static bool ShouldBlockPlayerUpdateMouseScrollWheel()
    {
        return _suppressPlayerUpdateMouseWheel;
    }

    internal static void AppendPieceDescription(Piece? piece)
    {
        if (piece == null || !TryGetPlant(piece, out _))
        {
            return;
        }

        List<string> hints =
        [
            $"{FormatShortcut(GroundworkToolsDomain.ToggleGridPlantingHotkey)}: {GroundworkLocalization.Text("groundwork_grid_plant", "Grid Plant")}"
        ];
        if (IsMassPlantingEnabled())
        {
            string? lockedHint = Player.m_localPlayer is { } player ? Progression.GetLockedHint(player, compact: false) : null;
            if (lockedHint != null)
            {
                hints.Add(lockedHint);
            }
            else
            {
                hints.Add($"{FormatMassPlantWheelShortcut()} : {GroundworkLocalization.Text("groundwork_mass_plant", "Mass Plant")}");
            }
        }

        string hint = string.Join("\n", hints);
        piece.m_description = string.IsNullOrWhiteSpace(piece.m_description)
            ? hint
            : $"{piece.m_description}\n{hint}";
    }

    internal static void InitializeBuildHints(KeyHints hints)
    {
        _activeKeyHints = hints;
        _gridHintSlot = null;
        _cycleHintSlot = null;
        _massHintSlot = null;
        _fallbackBuildHint = null;
        _gridHint = null;
        _copyHint = null;
        _showingMassBuildHints = false;
        OriginalHintTexts.Clear();
        EnsureBuildHintSlots(hints);
        UpdateBuildHint(hints);
    }

    internal static void RefreshBuildHintUi()
    {
        if (_activeKeyHints != null)
        {
            UpdateBuildHint(_activeKeyHints);
        }
    }

    internal static void UpdateBuildHint(KeyHints hints)
    {
        if (hints == null)
        {
            return;
        }

        _activeKeyHints = hints;
        EnsureBuildHintSlots(hints);

        Player? player = Player.m_localPlayer;
        bool show = player != null &&
                    CanUsePlantingControls(player) &&
                    TryGetSelectedPlant(player, out _, out _);
        if (!show)
        {
            if (_showingMassBuildHints)
            {
                RestoreBuildHints();
                RestoreBuildHintSlots();

                _showingMassBuildHints = false;
            }
        }

        if (!show || player == null)
        {
            return;
        }

        int count = GetCurrentPlantCount(player);
        bool massPlantingEnabled = IsMassPlantingEnabled();
        string massState = (massPlantingEnabled ? Progression.GetLockedHint(player, compact: true) : null)
                           ?? FormatMassPlantState(count);
        string gridState = _gridPlantingMode
            ? GroundworkLocalization.Text("groundwork_state_on", "On")
            : GroundworkLocalization.Text("groundwork_state_off", "Off");
        string massPlantText = GroundworkLocalization.Text("groundwork_mass_plant", "Mass Plant");
        string gridPlantText = GroundworkLocalization.Text("groundwork_grid_plant", "Grid Plant");
        _showingMassBuildHints = true;

        string gridKey = FormatShortcut(GroundworkToolsDomain.ToggleGridPlantingHotkey);
        string[] massKeys = FormatMassPlantModifierKeys();

        ArrangeBuildHintSlots(massPlantingEnabled);
        _cycleHintSlot?.Hide();
        if (massPlantingEnabled)
        {
            _massHintSlot?.SetWithMouseWheel($"{massPlantText}<br>{massState}", massKeys, preferredTextWidth: 120f);
        }
        else
        {
            _massHintSlot?.Hide();
        }

        _gridHintSlot?.Set($"{gridPlantText}<br>{gridState}", new[] { gridKey }, preferredTextWidth: 100f);
        bool layoutChanged = _gridHintSlot?.ConsumeLayoutChange() == true;
        layoutChanged |= _cycleHintSlot?.ConsumeLayoutChange() == true;
        layoutChanged |= _massHintSlot?.ConsumeLayoutChange() == true;
        if (layoutChanged)
        {
            (_gridHintSlot ?? _massHintSlot)?.RebuildParentLayout();
        }

        TextMeshProUGUI? gridHint = ResolveGridHint(hints);
        TextMeshProUGUI? copyHint = ResolveCopyHint(hints);

        if (_gridHintSlot == null)
        {
            SetHintText(gridHint, $"{gridPlantText} <mspace=0.6em>{gridKey}</mspace> {gridState}");
        }

        bool needsGridFallback = _gridHintSlot == null && gridHint == null;
        bool needsMassFallback = massPlantingEnabled && _massHintSlot == null && copyHint == null;
        bool needsFallback = needsGridFallback || needsMassFallback;

        if (massPlantingEnabled && _massHintSlot == null && copyHint != null)
        {
            SetHintText(
                copyHint,
                $"{massPlantText} {FormatMassPlantWheelShortcut()} {massState}");
        }

        if (needsFallback)
        {
            EnsureFallbackBuildHint(hints);
            if (_fallbackBuildHint != null)
            {
                List<string> fallbackParts = [];
                if (needsMassFallback)
                {
                    fallbackParts.Add($"{GroundworkLocalization.Text("groundwork_mass", "Mass")} {FormatMassPlantWheelShortcut()} {massState}");
                }

                if (needsGridFallback)
                {
                    fallbackParts.Add($"{GroundworkLocalization.Text("groundwork_grid", "Grid")} <mspace=0.6em>{gridKey}</mspace> {gridState}");
                }

                _fallbackBuildHint.SetText(string.Join("  ", fallbackParts));
                if (_fallbackBuildHint.ConsumeLayoutChange())
                {
                    _fallbackBuildHint.RebuildParentLayout();
                }
            }
        }
        else if (_fallbackBuildHint != null)
        {
            _fallbackBuildHint.Restore();
        }
    }

    private static void EnsureBuildHintSlots(KeyHints hints)
    {
        _gridHintSlot ??= KeyHintCell.Resolve(hints.transform, "BuildHints/Keyboard/AltPlace");
        _cycleHintSlot ??= KeyHintCell.Resolve(hints.transform, "BuildHints/Keyboard/Snap");
        _massHintSlot ??= KeyHintCell.Resolve(hints.transform, "BuildHints/Keyboard/Copy");
        _massHintSlot ??= KeyHintCell.CloneFrom(_gridHintSlot ?? _cycleHintSlot, "Groundwork_MassPlantHint", hideOnRestore: true);
    }

    private static void ArrangeBuildHintSlots(bool massPlantingEnabled)
    {
        if (massPlantingEnabled && _massHintSlot != null)
        {
            _massHintSlot.MoveToStart();
            if (_gridHintSlot != null)
            {
                _gridHintSlot.MoveAfter(_massHintSlot.Root);
                return;
            }

            _cycleHintSlot?.MoveAfter(_massHintSlot.Root);
            return;
        }

        if (_gridHintSlot != null)
        {
            _gridHintSlot.MoveToStart();
            return;
        }
    }

    private static void RestoreBuildHintSlots()
    {
        KeyHintCell?[] slots = [_gridHintSlot, _cycleHintSlot, _massHintSlot, _fallbackBuildHint];
        foreach (KeyHintCell? slot in slots.OrderByDescending(
                     static slot => slot?.OriginalSiblingIndex ?? int.MinValue))
        {
            slot?.Restore();
        }
    }

    private static bool IsMassPlantingEnabled()
    {
        return GroundworkToolsDomain.MassPlantingEnabled;
    }

    private static bool TryGetSelectedPlant(Player player, out Piece? piece, out Plant? plant)
    {
        piece = null;
        plant = null;
        if (!player.InPlaceMode())
        {
            return false;
        }

        player.GetBuildSelection(out Piece selectedPiece, out _, out _, out _, out _);
        piece = selectedPiece;
        return TryGetPlant(piece, out plant);
    }

    private static bool TryGetPlant(Piece? piece, out Plant? plant)
    {
        plant = piece != null ? piece.GetComponentInChildren<Plant>(includeInactive: true) : null;
        return plant != null ? ValheimCuisineCompat.PlantingAvailable : piece != null && CultivationSystem.TryGetPlanting(piece, out _);
    }

    private static int GetCurrentPlantCount(Player player)
    {
        if (!TryGetSelectedPlant(player, out Piece? piece, out _) || piece == null)
        {
            if (piece != null)
            {
                ClearActivePlantSelection();
            }

            return 0;
        }

        return GetCurrentPlantCount(player, piece);
    }

    private static int GetCurrentPlantCount(Player player, Piece piece)
    {
        EnsureActivePlantSelection(player, piece);
        ClampSelectedPlantCount(player);
        return _selectedPlantCount;
    }

    private static void EnsureActivePlantSelection(Player player, Piece piece)
    {
        string key = piece != null ? piece.gameObject.name : "";
        if (ReferenceEquals(_activePlantSelectionPlayer, player) &&
            _activePlantSelectionKey != null &&
            _activePlantSelectionKey.Equals(key, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _activePlantSelectionPlayer = player;
        _activePlantSelectionKey = key;
        _selectedPlantCount = 0;
        _activePlantGroupRight = Vector3.zero;
        _activePlantGroupForward = Vector3.zero;
        _gridPlantGroupRotated = false;
    }

    private static void ClearActivePlantSelection()
    {
        _activePlantSelectionPlayer = null;
        _activePlantSelectionKey = null;
        _selectedPlantCount = 0;
        _activePlantGroupRight = Vector3.zero;
        _activePlantGroupForward = Vector3.zero;
        _gridPlantGroupRotated = false;
    }

    private static void ClampSelectedPlantCount(Player player)
    {
        int maxUnlocked = Progression.GetMaxUnlockedPlantCount(player);
        if (maxUnlocked <= 0)
        {
            _selectedPlantCount = 0;
            return;
        }

        if (_selectedPlantCount > 0)
        {
            _selectedPlantCount = ClampPlantCountToUnlockedOptions(_selectedPlantCount, maxUnlocked);
        }
    }

    // Share the unlock policy between placement, wheel selection and both hint locations.
    // Kept separate from preview initialization so it also runs without Unity scene objects.
    internal static class Progression
    {
        internal static int GetMaxUnlockedPlantCount(Player player)
        {
            if (!GroundworkToolsDomain.MassPlantingEnabled)
            {
                return 0;
            }

            if (PathOfValheimanCompatSystem.UsesMassPlantingNodes)
            {
                return PathOfValheimanCompatSystem.MassPlantingUnlocked ? 25 : 0;
            }

            float farmingLevel = GetFarmingLevel(player);
            if (farmingLevel < FirstMassPlantingUnlockLevel) return 0;
            if (farmingLevel < 40f) return 5;
            if (farmingLevel < 60f) return 10;
            if (farmingLevel < 80f) return 15;
            if (farmingLevel < 100f) return 20;
            return 25;
        }

        internal static string? GetLockedHint(Player player, bool compact)
        {
            if (GetMaxUnlockedPlantCount(player) > 0) return null;

            if (PathOfValheimanCompatSystem.UsesMassPlantingNodes)
            {
                return compact
                    ? GroundworkLocalization.Text("groundwork_mass_plant_pov_locked_short", "Requires Broad Sowing")
                    : GroundworkLocalization.Text("groundwork_mass_plant_pov_locked", "Mass Plant locked (requires PoV Broad Sowing)");
            }

            int level = Mathf.FloorToInt(GetFarmingLevel(player));
            return compact
                ? GroundworkLocalization.Format("groundwork_mass_plant_locked_short", "Locked {0}/{1}", level, FirstMassPlantingUnlockLevel)
                : GroundworkLocalization.Format("groundwork_mass_plant_locked", "Mass Plant locked (Farming skill {0}/{1})", level, FirstMassPlantingUnlockLevel);
        }

        private static float GetFarmingLevel(Player player) => Mathf.Clamp(player.GetSkillLevel(Skills.SkillType.Farming), 0f, 100f);
    }

    private static bool TryHandleMassPlantWheel(Player player)
    {
        if (!IsMassPlantingEnabled() || !IsMassPlantWheelModifierHeld())
        {
            return false;
        }

        float scroll = GetMassPlantScrollWheel();
        if (Mathf.Abs(scroll) < 0.01f)
        {
            return false;
        }

        int maxUnlocked = Progression.GetMaxUnlockedPlantCount(player);
        int current = GetCurrentPlantCount(player);
        int next = GetNextPlantCount(current, maxUnlocked, scroll > 0f);

        if (next == current)
        {
            return false;
        }

        _selectedPlantCount = next;
        RefreshBuildHintUi();
        return true;
    }

    private static int GetNextPlantCount(int current, int maxUnlocked, bool increase)
    {
        if (maxUnlocked <= 0)
        {
            return 0;
        }

        if (increase)
        {
            foreach (int option in MassPlantCountOptions)
            {
                if (option > current && option <= maxUnlocked)
                {
                    return option;
                }
            }

            return current;
        }

        if (current <= 0)
        {
            return 0;
        }

        int previous = 0;
        foreach (int option in MassPlantCountOptions)
        {
            if (option >= current)
            {
                return previous;
            }

            if (option <= maxUnlocked)
            {
                previous = option;
            }
        }

        return previous;
    }

    private static int ClampPlantCountToUnlockedOptions(int count, int maxUnlocked)
    {
        if (count <= 0 || maxUnlocked <= 0)
        {
            return 0;
        }

        int clamped = 0;
        foreach (int option in MassPlantCountOptions)
        {
            if (option > count || option > maxUnlocked)
            {
                break;
            }

            clamped = option;
        }

        return clamped;
    }

    private static bool TryHandlePlantGroupRotationWheel(Player player)
    {
        if (IsMassPlantWheelModifierHeld() || GetCurrentPlantCount(player) <= 1)
        {
            return false;
        }

        float scroll = GetMassPlantScrollWheel();
        if (Mathf.Abs(scroll) < 0.01f)
        {
            return false;
        }

        if (_gridPlantingMode)
        {
            _gridPlantGroupRotated = !_gridPlantGroupRotated;
            return true;
        }

        if (GameAccess.PlacementGhost(player) is GameObject ghost)
        {
            EnsureActivePlantGroupAxes(player, ghost);
        }

        float delta = scroll > 0f ? GroupRotationStepDegrees : -GroupRotationStepDegrees;
        RotateActivePlantGroupAxes(delta);
        return true;
    }

    private static float GetMassPlantScrollWheel()
    {
        return _hasCapturedPlayerUpdateScroll ? _capturedPlayerUpdateScroll : ZInput.GetMouseScrollWheel();
    }

    private static void GetGrid(int count, out int rows, out int columns)
    {
        rows = 1;
        columns = Math.Max(1, count);
        for (int candidate = 1; candidate * candidate <= count; candidate++)
        {
            if (count % candidate != 0)
            {
                continue;
            }

            rows = candidate;
            columns = count / candidate;
        }
    }

    private static void BuildPlantSlots(
        int count, float spacing, bool anchorToCorner,
        Vector3 playerOffset, Vector3 right, Vector3 forward)
    {
        PlantSlots.Clear();
        GetGrid(count, out int rows, out int columns);
        float rowAnchor = anchorToCorner ? 0f : (rows - 1) * 0.5f;
        float columnAnchor = anchorToCorner ? 0f : (columns - 1) * 0.5f;

        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                float x = (column - columnAnchor) * spacing;
                float z = (row - rowAnchor) * spacing;
                // playerOffset is relative to the snapped group origin. Ignore height so slopes
                // do not change which side fills first; preview and placement share this order.
                Vector3 delta = right * x + forward * z - playerOffset;
                float distanceSquared = delta.x * delta.x + delta.z * delta.z;
                PlantSlots.Add(new PlantSlot(new Vector3(x, 0f, z), row * columns + column, distanceSquared));
            }
        }

        PlantSlots.Sort(ComparePlantSlotPlacementOrder);
    }

    private static string FormatMassPlantState(int count)
    {
        return count > 0
            ? count.ToString()
            : GroundworkLocalization.Text("groundwork_state_off", "Off");
    }

    private static void GetPlantingGroupAxes(
        Player player,
        GameObject ghost,
        bool gridSnap,
        out Vector3 right,
        out Vector3 forward)
    {
        if (gridSnap)
        {
            if (_gridPlantGroupRotated)
            {
                right = Vector3.forward;
                forward = -Vector3.right;
            }
            else
            {
                right = Vector3.right;
                forward = Vector3.forward;
            }

            return;
        }

        EnsureActivePlantGroupAxes(player, ghost);
        right = _activePlantGroupRight;
        forward = _activePlantGroupForward;
    }

    private static void EnsureActivePlantGroupAxes(Player player, GameObject ghost)
    {
        if (_activePlantGroupRight.sqrMagnitude > 0.001f &&
            _activePlantGroupForward.sqrMagnitude > 0.001f)
        {
            return;
        }

        Vector3 forward = Flatten(ghost != null ? ghost.transform.forward : Vector3.zero, player.transform.forward);
        Vector3 right = Flatten(ghost != null ? ghost.transform.right : Vector3.zero, player.transform.right);
        if (Mathf.Abs(Vector3.Dot(right, forward)) > 0.95f)
        {
            right = Vector3.Cross(Vector3.up, forward);
            if (right.sqrMagnitude < 0.001f)
            {
                right = Flatten(player.transform.right, Vector3.right);
            }
            else
            {
                right.Normalize();
            }
        }

        _activePlantGroupForward = forward;
        _activePlantGroupRight = right;
    }

    private static void RotateActivePlantGroupAxes(float degrees)
    {
        if (_activePlantGroupRight.sqrMagnitude < 0.001f ||
            _activePlantGroupForward.sqrMagnitude < 0.001f)
        {
            _activePlantGroupRight = Vector3.right;
            _activePlantGroupForward = Vector3.forward;
        }

        Quaternion rotation = Quaternion.AngleAxis(degrees, Vector3.up);
        _activePlantGroupRight = Flatten(rotation * _activePlantGroupRight, Vector3.right);
        _activePlantGroupForward = Flatten(rotation * _activePlantGroupForward, Vector3.forward);
    }

    private static int ComparePlantSlotPlacementOrder(PlantSlot a, PlantSlot b)
    {
        int distance = a.DistanceSquared.CompareTo(b.DistanceSquared);
        // The original row-major index breaks ties and also keeps rotation seeds independent
        // of the player's changing position and the resulting placement order.
        return distance != 0 ? distance : a.Index.CompareTo(b.Index);
    }

    // Resolve once per layout. Zero TightRadius keeps the normal collision rules.
    private static (float Step, float TightRadius) ResolveSpacing(Player player, Piece piece, Plant? plant, bool verifyHooks = false)
    {
        float factor = GroundworkToolsDomain.MassPlantSpacingFactor;
        if (plant == null)
        {
            CultivationSystem.TryGetPlanting(piece, out float spacing);
            return (Mathf.Max(0.25f, spacing * factor), 0f);
        }

        float baseSpacing = Mathf.Max(0.5f, plant.m_growRadius * 2f);
        if (plant.m_growRadiusVines > 0f)
        {
            baseSpacing = Mathf.Max(baseSpacing, plant.m_growRadiusVines * 2f);
        }
        else if (plant.m_growRadius == 0.8f && ZNetScene.instance != null &&
                 piece.gameObject == ZNetScene.instance.GetPrefab(MagecapSaplingHash))
        {
            // Vanilla Magecap needs 0.8 m plus the neighboring sapling's 0.18 m collider.
            baseSpacing = 1f;
        }

        // Scale Groundwork's grid (including Magecap's 1 m override). PoV's
        // growth check still uses the actual plant radius, not the grid step.
        float tightRadius = 0f;
        if (plant.m_growRadius > 0f && plant.m_growRadiusVines <= 0f && plant.m_attachDistance <= 0f &&
            player == Player.m_localPlayer && plant.gameObject == piece.gameObject)
        {
            float share = PathOfValheimanCompatSystem.TightBedsShare(verifyHooks);
            if (share < 1f)
            {
                tightRadius = Mathf.Max(0.1f, plant.m_growRadius * share);
                baseSpacing *= share;
            }
        }
        return (Mathf.Max(Mathf.Max(0.25f, tightRadius), baseSpacing * factor), tightRadius);
    }

    private static Vector3 SnapToGrid(Vector3 position, float spacing)
    {
        if (spacing <= 0.001f)
        {
            return position;
        }

        position.x = Mathf.Round(position.x / spacing) * spacing;
        position.z = Mathf.Round(position.z / spacing) * spacing;
        if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(position, out float groundHeight))
        {
            position.y = groundHeight;
        }

        return position;
    }

    private static Vector3 Flatten(Vector3 vector, Vector3 fallback)
    {
        vector.y = 0f;
        if (vector.sqrMagnitude < 0.001f)
        {
            vector = fallback;
            vector.y = 0f;
        }

        return vector.sqrMagnitude > 0.001f ? vector.normalized : Vector3.forward;
    }

    private static Quaternion ResolvePlantRotation(
        Piece piece,
        Quaternion baseRotation,
        Vector3 basePosition,
        int slotIndex,
        bool randomize)
    {
        if (!randomize)
        {
            return baseRotation;
        }

        return baseRotation * Quaternion.Euler(0f, ResolvePlantRandomYaw(piece, basePosition, slotIndex), 0f);
    }

    private static float ResolvePlantRandomYaw(Piece piece, Vector3 basePosition, int slotIndex)
    {
        unchecked
        {
            uint hash = 2166136261u;
            hash = MixHash(hash, StableHash(piece != null ? piece.gameObject.name : string.Empty));
            hash = MixHash(hash, Mathf.RoundToInt(basePosition.x * 10f));
            hash = MixHash(hash, Mathf.RoundToInt(basePosition.z * 10f));
            hash = MixHash(hash, slotIndex);
            hash = AvalancheHash(hash);
            return (hash / (float)uint.MaxValue) * 360f;
        }
    }

    private static uint MixHash(uint hash, int value)
    {
        unchecked
        {
            hash ^= (uint)value;
            hash *= 16777619u;
            return hash;
        }
    }

    private static uint AvalancheHash(uint hash)
    {
        unchecked
        {
            hash ^= hash >> 16;
            hash *= 0x7feb352du;
            hash ^= hash >> 15;
            hash *= 0x846ca68bu;
            hash ^= hash >> 16;
            return hash;
        }
    }

    private static int StableHash(string value)
    {
        unchecked
        {
            int hash = 5381;
            foreach (char character in value)
            {
                hash = ((hash << 5) + hash) ^ character;
            }

            return hash;
        }
    }

    // Placement limits, resource payment, and skill rewards.
    private static int ResolveAffordableCount(Player player, Piece piece, int wantedCount, bool forceRefresh)
    {
        if (player.NoCostCheat() || ZoneSystem.instance.GetGlobalKey(piece.FreeBuildKey()))
        {
            return wantedCount;
        }

        float now = Time.unscaledTime;
        if (!forceRefresh &&
            ReferenceEquals(_affordableCountCachePlayer, player) &&
            ReferenceEquals(_affordableCountCachePiece, piece) &&
            _affordableCountCacheWanted == wantedCount &&
            now < _affordableCountCacheExpiresAt)
        {
            return _affordableCountCacheValue;
        }

        if (UsesSharedMaterials(player, piece))
        {
            int sharedCount;
            try { sharedCount = CraftFromCompatSystem.Available(player, piece, wantedCount); }
            catch { sharedCount = 0; }
            _affordableCountCachePlayer = player;
            _affordableCountCachePiece = piece;
            _affordableCountCacheWanted = wantedCount;
            _affordableCountCacheValue = sharedCount;
            _affordableCountCacheExpiresAt = now + AffordableCountCacheLifetimeSeconds;
            return sharedCount;
        }

        // Preserve the existing backpack/third-party path when CFC is absent.
        Recipe requirementProbe = GetRequirementProbeRecipe();
        requirementProbe.m_resources = piece.m_resources;
        int affordable = 0;
        int upper = Mathf.Max(0, wantedCount);
        while (affordable < upper)
        {
            int candidate = affordable + (upper - affordable + 1) / 2;
            if (GameAccess.HaveRequirementItems(player, requirementProbe, false, 0, candidate))
            {
                affordable = candidate;
            }
            else
            {
                upper = candidate - 1;
            }
        }

        _affordableCountCachePlayer = player;
        _affordableCountCachePiece = piece;
        _affordableCountCacheWanted = wantedCount;
        _affordableCountCacheValue = affordable;
        _affordableCountCacheExpiresAt = now + AffordableCountCacheLifetimeSeconds;
        return affordable;
    }

    private static Recipe GetRequirementProbeRecipe()
    {
        if (_requirementProbeRecipe != null)
        {
            return _requirementProbeRecipe;
        }

        _requirementProbeRecipe = ScriptableObject.CreateInstance<Recipe>();
        _requirementProbeRecipe.name = "Groundwork_MassPlantRequirementProbe";
        _requirementProbeRecipe.hideFlags = HideFlags.HideAndDontSave;
        _requirementProbeRecipe.m_requireOnlyOneIngredient = false;
        return _requirementProbeRecipe;
    }

    private static void InvalidateAffordableCountCache()
    {
        _affordableCountCachePlayer = null;
        _affordableCountCachePiece = null;
        _affordableCountCacheExpiresAt = 0f;
    }

    private static PlacementCapacity ResolvePlacementCapacity(
        Player player,
        Piece piece,
        int wantedCount,
        bool forceResourceRefresh)
    {
        int resources = ResolveAffordableCount(player, piece, wantedCount, forceResourceRefresh);
        int stamina = ResolveStaminaCount(player, wantedCount);
        int durability = ResolveDurabilityCount(player, wantedCount);
        int count = Math.Min(wantedCount, Math.Min(resources, Math.Min(stamina, durability)));
        return new PlacementCapacity(count, stamina, durability);
    }

    private static int ResolveStaminaCount(Player player, int wantedCount)
    {
        float staminaCost = GetBuildStamina(player);
        if (staminaCost <= 0.001f)
        {
            return wantedCount;
        }

        return Mathf.Clamp(Mathf.FloorToInt(player.GetStamina() / staminaCost), 0, wantedCount);
    }

    private static int ResolveDurabilityCount(Player player, int wantedCount)
    {
        ItemDrop.ItemData? rightItem = GameAccess.RightItem(player);
        if (rightItem?.m_shared.m_useDurability != true)
        {
            return wantedCount;
        }

        float durabilityCost = GetPlaceDurability(player, rightItem);
        if (durabilityCost <= 0.001f)
        {
            return wantedCount;
        }

        return Mathf.Clamp(Mathf.FloorToInt(rightItem.m_durability / durabilityCost), 0, wantedCount);
    }

    private static void UpdateLimitLabel(Vector3 worldPosition, PlacementCapacity capacity, int wantedCount)
    {
        if (!TryBuildLimitLabelText(capacity, wantedCount, out string text))
        {
            HideLimitLabel();
            return;
        }

        TextMeshProUGUI? label = EnsureLimitLabel();
        Camera mainCamera = Utils.GetMainCamera();
        if (label == null || mainCamera == null)
        {
            HideLimitLabel();
            return;
        }

        Vector3 screenPoint = mainCamera.WorldToScreenPointScaled(worldPosition + Vector3.up * 0.45f);
        bool visible = screenPoint.z > 0f &&
                       screenPoint.x >= 0f &&
                       screenPoint.x <= Screen.width &&
                       screenPoint.y >= 0f &&
                       screenPoint.y <= Screen.height;
        label.gameObject.SetActive(visible);
        if (!visible)
        {
            return;
        }

        label.text = text;
        label.rectTransform.position = screenPoint;
    }

    private static bool TryBuildLimitLabelText(PlacementCapacity capacity, int wantedCount, out string text)
    {
        text = string.Empty;
        if (wantedCount <= 1 || capacity.Count >= wantedCount)
        {
            return false;
        }

        List<string> reasons = [];
        if (capacity.Stamina == capacity.Count)
        {
            reasons.Add(GroundworkLocalization.Text("groundwork_resource_stamina", "stamina"));
        }

        if (capacity.Durability == capacity.Count)
        {
            reasons.Add(GroundworkLocalization.Text("groundwork_resource_durability", "durability"));
        }

        if (reasons.Count == 0)
        {
            return false;
        }

        text = $"{capacity.Count}/{wantedCount} - {string.Join(", ", reasons)}";
        return true;
    }

    private static TextMeshProUGUI? EnsureLimitLabel()
    {
        if (_limitLabelText != null && _limitLabelObject != null)
        {
            return _limitLabelText;
        }

        if (Hud.instance == null || Hud.instance.m_rootObject == null)
        {
            return null;
        }

        _limitLabelObject = new GameObject("Groundwork_MassPlantLimitLabel");
        _limitLabelObject.SetActive(false);
        _limitLabelObject.transform.SetParent(Hud.instance.m_rootObject.transform, false);

        RectTransform rectTransform = _limitLabelObject.AddComponent<RectTransform>();
        rectTransform.anchorMin = new Vector2(0f, 0f);
        rectTransform.anchorMax = new Vector2(0f, 0f);
        rectTransform.pivot = new Vector2(0.5f, 0.5f);
        rectTransform.sizeDelta = new Vector2(240f, 28f);

        _limitLabelText = _limitLabelObject.AddComponent<TextMeshProUGUI>();
        TMP_Text? sourceText = Hud.instance.m_hoverName != null
            ? Hud.instance.m_hoverName
            : Hud.instance.m_pieceDescription;
        if (sourceText != null)
        {
            _limitLabelText.font = sourceText.font;
            _limitLabelText.fontSharedMaterial = sourceText.fontSharedMaterial;
        }

        _limitLabelText.alignment = TextAlignmentOptions.Center;
        _limitLabelText.color = new Color(1f, 0.78f, 0.55f, 0.96f);
        _limitLabelText.fontSize = 18f;
        _limitLabelText.richText = false;
        _limitLabelText.textWrappingMode = TextWrappingModes.NoWrap;
        _limitLabelText.raycastTarget = false;

        Shadow shadow = _limitLabelObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
        shadow.effectDistance = new Vector2(1.25f, -1.25f);

        return _limitLabelText;
    }

    private static void HideLimitLabel()
    {
        if (_limitLabelObject != null)
        {
            _limitLabelObject.SetActive(false);
        }
    }

    private static void TryPayInterruptedPlacementCosts(Player player, Piece piece, int placements)
    {
        if (placements <= 0)
        {
            return;
        }

        try
        {
            PayPlacementCosts(player, piece, placements);
        }
        catch (Exception exception)
        {
            // Preserve the placement exception that interrupted the batch.
            GroundworkPlugin.ModLogger.LogError(
                "Could not settle costs for an interrupted mass planting batch: " +
                exception.GetBaseException().Message);
        }
        finally
        {
            InvalidateAffordableCountCache();
        }
    }

    private static void PayPlacementCosts(Player player, Piece piece, int placements)
    {
        if (placements <= 0)
        {
            return;
        }

        if (!player.NoCostCheat() && !ZoneSystem.instance.GetGlobalKey(piece.FreeBuildKey()))
        {
            player.ConsumeResources(piece.m_resources, 0, multiplier: placements);
        }

        float staminaCost = GetBuildStamina(player);
        if (staminaCost > 0f)
        {
            player.UseStamina(staminaCost * placements);
        }

        ItemDrop.ItemData? rightItem = GameAccess.RightItem(player);
        if (rightItem?.m_shared.m_useDurability == true)
        {
            rightItem.m_durability -= GetPlaceDurability(player, rightItem) * placements;
        }
    }

    private static void RaiseExtraMassPlantSkill(Player player, int extraPlacements)
    {
        if (extraPlacements <= 0)
        {
            return;
        }

        float factor = GroundworkToolsDomain.MassPlantSkillGainFactor;
        if (factor <= 0f)
        {
            return;
        }

        player.RaiseSkill(Skills.SkillType.Farming, extraPlacements * factor);
    }

    private static float GetBuildStamina(Player player)
    {
        return GameAccess.BuildStamina(player);
    }

    private static float GetPlaceDurability(Player player, ItemDrop.ItemData item)
    {
        return GameAccess.PlaceDurability(player, item) * Game.m_durabilityRate;
    }

    private static PlacementFailure ValidatePlantPosition(Player player, Piece piece, Plant? plant, Vector3 position, float tightRadius)
    {
        if (Location.IsInsideNoBuildLocation(position))
        {
            return PlacementFailure.NoBuildZone;
        }

        PrivateArea? privateArea = piece.GetComponent<PrivateArea>();
        if (!PrivateArea.CheckAccess(position, privateArea != null ? privateArea.m_radius : 0f, flash: false, wardCheck: privateArea != null))
        {
            return PlacementFailure.PrivateZone;
        }

        Heightmap? heightmap = Heightmap.FindHeightmap(position);
        bool deepNorth = player.GetCurrentBiome() == Heightmap.Biome.DeepNorth;
        if (!piece.m_allowedInDeepSnow && deepNorth && heightmap != null &&
            heightmap.GetCultivationMask(position) > player.m_deepSnowBuildHeight)
        {
            return PlacementFailure.DeepSnow;
        }

        if (piece.m_requireDeepSnow && (!deepNorth || heightmap == null || heightmap.GetCultivationMask(position) <= 0f))
        {
            return PlacementFailure.NoSnow;
        }

        bool needsCultivatedGround = piece.m_cultivatedGroundOnly || plant != null && plant.m_needCultivatedGround;
        if ((piece.m_groundOnly || piece.m_groundPiece || needsCultivatedGround) && heightmap == null)
        {
            return PlacementFailure.NoGround;
        }

        if (needsCultivatedGround && (heightmap == null || !heightmap.IsCultivated(position)))
        {
            return PlacementFailure.NeedCultivated;
        }

        if (piece.m_vegetationGroundOnly && IsInvalidVegetationGround(heightmap, position))
        {
            return PlacementFailure.NeedDirt;
        }

        if (plant == null && piece.m_noInWater &&
            position.y < Floating.GetLiquidLevel(position, 0f, LiquidType.Water))
        {
            return PlacementFailure.Invalid;
        }

        if (plant && ValheimCuisineCompat.Installed && !ValheimCuisineCompat.Accepts(position, piece.gameObject.name))
            return PlacementFailure.WrongSoil;

        bool biomeAllowed = plant != null
            ? GrowthOverrideSystem.IsPlantBiomeAllowed(plant, piece, heightmap, position)
            : CultivationSystem.IsPlacementBiomeAllowed(piece, heightmap, position);
        if (!biomeAllowed)
        {
            return PlacementFailure.WrongBiome;
        }

        if (Vector3.Distance(player.transform.position, position) > Mathf.Max(player.m_maxPlaceDistance + 3f, player.m_maxPlaceDistance * 2f))
        {
            return PlacementFailure.Invalid;
        }

        return HasPlantSpace(player, piece, plant, position, tightRadius) ? PlacementFailure.None : PlacementFailure.MoreSpace;
    }

    private static bool IsInvalidVegetationGround(Heightmap? heightmap, Vector3 position)
    {
        if (heightmap == null)
        {
            return true;
        }

        Heightmap.Biome biome = heightmap.GetBiome(position);
        float vegetationMask = heightmap.GetVegetationMask(position);
        return biome == Heightmap.Biome.AshLands ? vegetationMask > 0.1f : vegetationMask < 0.25f;
    }

    private static bool HasPlantSpace(Player player, Piece piece, Plant? plant, Vector3 position, float tightRadius)
    {
        GameObject? placementGhost = GameAccess.PlacementGhost(player);
        float radius = plant != null ? plant.m_growRadius : GetPickableMinimumSpacing(piece);
        int count = Physics.OverlapSphereNonAlloc(
            position,
            radius,
            SpaceHits,
            plant != null ? GetSpaceMask() : GetSpaceMask() | LayerMask.GetMask("item"),
            plant != null ? QueryTriggerInteraction.UseGlobal : QueryTriggerInteraction.Collide);

        // A saturated result cannot establish that every blocker was checked.
        if ((plant == null || tightRadius > 0f) && count == SpaceHits.Length)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            Collider hit = SpaceHits[i];
            if (hit == null || IsPlacementGhostCollider(placementGhost, hit))
            {
                continue;
            }

            if (plant == null && hit.GetComponentInParent<Pickable>() is { } otherPickable)
            {
                Vector3 delta = otherPickable.transform.position - position;
                if (delta.x * delta.x + delta.z * delta.z < radius * radius - 0.0001f)
                {
                    return false;
                }

                continue;
            }

            Plant? otherPlant = hit.GetComponentInParent<Plant>();
            if (tightRadius > 0f)
            {
                // Keep the original query for walls, rocks and uncredited neighbours.
                // PoV's Room allows overlapping crop colliders by horizontal centre.
                Transform? neighbour = null;
                if (otherPlant != null && PathOfValheimanCompatSystem.HasTightBedsCredit(otherPlant))
                    neighbour = otherPlant.transform;
                else if (otherPlant == null && hit.GetComponentInParent<Pickable>() is { } crop &&
                         ScytheHarvestSystem.IsCultivatedPickable(crop))
                    neighbour = crop.transform;
                if (neighbour != null)
                {
                    Vector3 delta = neighbour.position - position;
                    if (delta.x * delta.x + delta.z * delta.z < tightRadius * tightRadius - 0.0001f) return false;
                    continue;
                }
            }
            if (otherPlant != null)
            {
                if (otherPlant.GetStatus() == Plant.Status.Healthy)
                {
                    return false;
                }

                continue;
            }

            if (IsBlockingPlantSpaceCollider(hit))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasReservedPlantSpace(
        Piece piece,
        Plant? plant,
        Vector3 position,
        List<Vector3> reservedPositions, float tightRadius)
    {
        if (reservedPositions.Count == 0)
        {
            return true;
        }

        float radius = tightRadius > 0f ? tightRadius :
            plant != null ? Mathf.Max(0.05f, plant.m_growRadius) : GetPickableMinimumSpacing(piece);
        if (plant != null && plant.m_growRadiusVines > 0f)
        {
            radius = Mathf.Max(radius, plant.m_growRadiusVines);
        }

        float radiusSqr = radius * radius - (plant == null || tightRadius > 0f ? 0.0001f : 0f);
        foreach (Vector3 reservedPosition in reservedPositions)
        {
            float x = reservedPosition.x - position.x;
            float z = reservedPosition.z - position.z;
            if (x * x + z * z < radiusSqr)
            {
                return false;
            }
        }

        return true;
    }

    private static float GetPickableMinimumSpacing(Piece piece)
    {
        CultivationSystem.TryGetPlanting(piece, out float spacing);
        return Mathf.Max(0.25f, spacing);
    }

    internal static void TrySynchronizePendingPlant(Plant plant)
    {
        PendingPlantPlacement? pendingPlacement = _pendingPlantPlacement;
        if (pendingPlacement == null ||
            pendingPlacement.Consumed ||
            pendingPlacement.IsPickable ||
            plant == null ||
            !string.Equals(plant.m_name, pendingPlacement.PlantName, StringComparison.Ordinal) ||
            GameAccess.PlantView(plant) == null ||
            !GameAccess.PlantView(plant).IsValid() ||
            !GameAccess.PlantView(plant).IsOwner())
        {
            return;
        }

        ZDO? zdo = GameAccess.PlantView(plant).GetZDO();
        if (zdo == null)
        {
            return;
        }

        pendingPlacement.Created = plant.gameObject;
        pendingPlacement.Consumed = true;
        ConfirmMaterialPlacement(pendingPlacement, zdo);
        SynchronizePlacedPlant(plant.transform, zdo, pendingPlacement.Position, pendingPlacement.Rotation);
    }

    internal static void TrySynchronizePendingPickable(Pickable pickable)
    {
        PendingPlantPlacement? pendingPlacement = _pendingPlantPlacement;
        if (pendingPlacement == null ||
            pendingPlacement.Consumed ||
            !pendingPlacement.IsPickable ||
            pickable == null ||
            !string.Equals(Utils.GetPrefabName(pickable.gameObject), pendingPlacement.PlantName, StringComparison.Ordinal) ||
            GameAccess.PickableView(pickable) == null ||
            !GameAccess.PickableView(pickable).IsValid() ||
            !GameAccess.PickableView(pickable).IsOwner())
        {
            return;
        }

        ZDO? zdo = GameAccess.PickableView(pickable).GetZDO();
        if (zdo == null)
        {
            return;
        }

        pendingPlacement.Created = pickable.gameObject;
        pendingPlacement.Consumed = true;
        ConfirmMaterialPlacement(pendingPlacement, zdo);
        SynchronizePlacedPlant(pickable.transform, zdo, pendingPlacement.Position, pendingPlacement.Rotation);
    }

    internal static bool HasCommittedCultivationSeed(GameObject created)
    {
        var pending = _pendingPlantPlacement;
        return pending != null && pending.IsPickable && pending.Consumed && pending.Created == created && pending.MaterialCommitted;
    }

    private static void SyncPlacedPlantZdoFallback(Piece prefabPiece, Plant? prefabPlant, Vector3 position, Quaternion rotation)
    {
        Physics.SyncTransforms();

        float searchRadius = prefabPlant != null
            ? Mathf.Max(0.5f, prefabPlant.m_growRadius)
            : Mathf.Max(0.5f, GetPickableMinimumSpacing(prefabPiece));
        if (prefabPlant != null && prefabPlant.m_growRadiusVines > 0f)
        {
            searchRadius = Mathf.Max(searchRadius, prefabPlant.m_growRadiusVines);
        }

        int count = Physics.OverlapSphereNonAlloc(
            position,
            searchRadius,
            SpaceHits,
            prefabPlant != null ? GetSpaceMask() : GetSpaceMask() | LayerMask.GetMask("item"),
            prefabPlant != null ? QueryTriggerInteraction.UseGlobal : QueryTriggerInteraction.Collide);

        Transform? placedTransform = null;
        ZDO? placedZdo = null;
        float bestDistance = float.MaxValue;
        float positionToleranceSqr = FallbackPlantPositionTolerance * FallbackPlantPositionTolerance;
        for (int i = 0; i < count; i++)
        {
            Collider hit = SpaceHits[i];
            Component? candidate = hit == null
                ? null
                : prefabPlant != null ? hit.GetComponentInParent<Plant>() : hit.GetComponentInParent<Pickable>();
            ZNetView? candidateView = candidate != null ? candidate.GetComponent<ZNetView>() : null;
            if (candidate == null ||
                candidateView == null ||
                !candidateView.IsValid() ||
                !candidateView.IsOwner() ||
                (candidate is Plant candidatePlant
                    ? !string.Equals(candidatePlant.m_name, prefabPlant!.m_name, StringComparison.Ordinal)
                    : !string.Equals(Utils.GetPrefabName(candidate.gameObject), Utils.GetPrefabName(prefabPiece.gameObject), StringComparison.Ordinal)))
            {
                continue;
            }

            float distance = (candidate.transform.position - position).sqrMagnitude;
            if (distance <= positionToleranceSqr && distance < bestDistance)
            {
                placedTransform = candidate.transform;
                placedZdo = candidateView.GetZDO();
                bestDistance = distance;
            }
        }

        if (placedTransform == null || placedZdo == null)
        {
            return;
        }

        SynchronizePlacedPlant(placedTransform, placedZdo, position, rotation);
    }

    private static void SynchronizePlacedPlant(Transform placedTransform, ZDO zdo, Vector3 position, Quaternion rotation)
    {
        bool transformChanged =
            (placedTransform.position - position).sqrMagnitude > 0.0001f ||
            Quaternion.Angle(placedTransform.rotation, rotation) > 0.01f;
        placedTransform.SetPositionAndRotation(position, rotation);
        zdo.SetPosition(position);
        zdo.SetRotation(rotation);
        if (transformChanged)
        {
            Physics.SyncTransforms();
        }
    }

    private static bool IsPlacementGhostCollider(GameObject? placementGhost, Collider hit)
    {
        return placementGhost != null &&
               hit.transform != null &&
               hit.transform.IsChildOf(placementGhost.transform);
    }

    private static bool IsBlockingPlantSpaceCollider(Collider hit)
    {
        if (hit.isTrigger)
        {
            return false;
        }

        if (hit.GetComponentInParent<Piece>() != null ||
            hit.GetComponentInParent<WearNTear>() != null)
        {
            return true;
        }

        return (GetSpaceMask() & (1 << hit.gameObject.layer)) != 0;
    }

    private static int GetSpaceMask()
    {
        if (_spaceMask == 0)
        {
            _spaceMask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "piece_nonsolid");
        }

        return _spaceMask;
    }

    private static void ShowPlacementFailure(Player player, PlacementFailure failure)
    {
        string message = failure switch
        {
            PlacementFailure.NoBuildZone => "$msg_nobuildzone",
            PlacementFailure.PrivateZone => "$msg_privatezone",
            PlacementFailure.NeedCultivated => "$msg_needcultivated",
            PlacementFailure.WrongSoil => "$groundwork_wrong_soil",
            PlacementFailure.NeedDirt => "$msg_needdirt",
            PlacementFailure.WrongBiome => "$msg_wrongbiome",
            PlacementFailure.MoreSpace => "$msg_needspace",
            PlacementFailure.DeepSnow => "$msg_snowtoodeep",
            PlacementFailure.NoSnow => "$msg_nosnow",
            _ => "$msg_invalidplacement"
        };
        player.Message(MessageHud.MessageType.Center, message);
    }

    private static void EnsureFallbackBuildHint(KeyHints hints)
    {
        if (_fallbackBuildHint != null)
        {
            return;
        }

        GameObject? source = _cycleHintSlot?.Root ??
                             _gridHintSlot?.Root ??
                             _massHintSlot?.Root ??
                             hints.m_cycleSnapKey?.gameObject ??
                             hints.m_buildMenuKey?.gameObject;
        _fallbackBuildHint = KeyHintCell.CloneFrom(source, "Groundwork_MassPlantingHint", hideOnRestore: true);
        _fallbackBuildHint?.MoveToEnd();
    }

    private static TextMeshProUGUI? ResolveGridHint(KeyHints hints)
    {
        if (_gridHint != null)
        {
            return _gridHint;
        }

        _gridHint = ResolveHint(
            hints,
            hints.m_buildAlternativePlacingKey,
            ["toggle snapping", "options", "$hud_altplacement", "$hud_toggle"],
            ["alternative", "alt", "snap", "option"]);
        return _gridHint;
    }

    private static TextMeshProUGUI? ResolveCopyHint(KeyHints hints)
    {
        if (_copyHint != null)
        {
            return _copyHint;
        }

        if (hints.m_buildHints == null)
        {
            return null;
        }

        _copyHint = ResolveHint(
            hints,
            null,
            ["$hud_copy", "copy", "shift + mouse-3", "shift+mouse-3"],
            ["copy"]);
        return _copyHint;
    }

    private static TextMeshProUGUI? ResolveHint(
        KeyHints hints,
        TextMeshProUGUI? preferred,
        string[] textTokens,
        string[] nameTokens)
    {
        if (preferred != null)
        {
            return preferred;
        }

        if (hints.m_buildHints == null)
        {
            return null;
        }

        TextMeshProUGUI[] texts = hints.m_buildHints.GetComponentsInChildren<TextMeshProUGUI>(includeInactive: true);
        foreach (TextMeshProUGUI text in texts)
        {
            if (text == null || text == hints.m_buildMenuKey ||
                text == hints.m_buildRotateKey ||
                _fallbackBuildHint?.Contains(text) == true)
            {
                continue;
            }

            string value = (text.text ?? string.Empty).ToLowerInvariant();
            string objectName = text.name.ToLowerInvariant();
            if (textTokens.Any(token => value.Contains(token)) ||
                nameTokens.Any(token => objectName.Contains(token)))
            {
                return text;
            }
        }

        return null;
    }

    private static void SetHintText(TextMeshProUGUI? text, string value)
    {
        if (text == null)
        {
            return;
        }

        if (!OriginalHintTexts.ContainsKey(text))
        {
            OriginalHintTexts[text] = text.text;
        }

        Localization.instance?.RemoveTextFromCache(text);
        text.text = value;
    }

    private static void RestoreBuildHints()
    {
        RestoreHint(_gridHint);
        if (_copyHint != null)
        {
            RestoreHint(_copyHint);
        }
    }

    private static void RestoreHint(TextMeshProUGUI? text)
    {
        if (text == null || !OriginalHintTexts.TryGetValue(text, out string original))
        {
            return;
        }

        Localization.instance?.RemoveTextFromCache(text);
        text.text = original;
    }

    private static string FormatShortcut(KeyboardShortcut shortcut)
    {
        if (shortcut.MainKey == KeyCode.None)
        {
            return GroundworkLocalization.Text("groundwork_state_none", "None");
        }

        IEnumerable<KeyCode>? modifiers = shortcut.Modifiers;
        if (modifiers == null || !modifiers.Any())
        {
            return shortcut.MainKey.ToString();
        }

        List<string> parts = [];
        foreach (KeyCode modifier in modifiers)
        {
            parts.Add(modifier.ToString());
        }

        parts.Add(shortcut.MainKey.ToString());
        return string.Join(" + ", parts);
    }

    private static string[] FormatMassPlantModifierKeys()
    {
        KeyboardShortcut shortcut = GroundworkToolsDomain.ToolWheelModifierHotkey;
        if (shortcut.MainKey == KeyCode.None)
        {
            return [];
        }

        List<string> parts = shortcut.Modifiers.Select(modifier => modifier.ToString()).ToList();
        parts.Add(shortcut.MainKey.ToString());
        return parts.ToArray();
    }

    private static string FormatMassPlantWheelShortcut()
    {
        return string.Join(" + ", FormatMassPlantModifierKeys().Concat(new[] { GroundworkInputIcons.MouseWheel }));
    }

    private static bool IsMassPlantWheelModifierHeld()
    {
        return GroundworkToolsDomain.ToolWheelModifierHotkey.IsKeyHeld();
    }

    private static void EnsurePreviewGhosts(GameObject sourceGhost, int count)
    {
        bool hasDestroyedPreview = PreviewGhosts.Any(preview => !preview.IsAlive);
        if (!ReferenceEquals(_previewSourceGhost, sourceGhost) || hasDestroyedPreview)
        {
            DestroyPreviewGhosts();
            _previewSourceGhost = sourceGhost;
        }

        while (PreviewGhosts.Count < count)
        {
            PlantPreviewGhost preview = new(sourceGhost, PreviewGhosts.Count);
            if (!preview.HasRenderers)
            {
                preview.Destroy();
                break;
            }

            PreviewGhosts.Add(preview);
        }

        for (int i = count; i < PreviewGhosts.Count; i++)
        {
            PreviewGhosts[i].SetActive(false);
        }
    }

    private static void ClearPlacementPreview()
    {
        SetOriginalGhostInvalid(null, false);
        SetOriginalGhostVisualHidden(null, false);
        HideLimitLabel();
        foreach (PlantPreviewGhost preview in PreviewGhosts)
        {
            preview.SetActive(false);
        }
    }

    private static void DestroyPreviewGhosts()
    {
        foreach (PlantPreviewGhost preview in PreviewGhosts)
        {
            preview.Destroy();
        }

        PreviewGhosts.Clear();
        _previewSourceGhost = null;
    }

    private static void SetOriginalGhostVisualHidden(GameObject? ghost, bool hidden)
    {
        if (!hidden)
        {
            SetOriginalGhostInvalid(null, false);
            foreach (KeyValuePair<Renderer, bool> state in OriginalGhostRendererStates)
            {
                if (state.Key != null)
                {
                    state.Key.enabled = state.Value;
                }
            }

            OriginalGhostRendererStates.Clear();
            _hiddenOriginalGhost = null;
            return;
        }

        if (ghost == null)
        {
            return;
        }

        if (_hiddenOriginalGhost != ghost)
        {
            SetOriginalGhostVisualHidden(null, false);
            _hiddenOriginalGhost = ghost;
        }

        ghost.GetComponentsInChildren(true, GhostRenderers);
        foreach (Renderer renderer in GhostRenderers)
        {
            if (!OriginalGhostRendererStates.ContainsKey(renderer))
            {
                OriginalGhostRendererStates[renderer] = renderer.enabled;
            }

            renderer.enabled = false;
        }
        GhostRenderers.Clear();
    }

    private static void SetOriginalGhostInvalid(GameObject? ghost, bool invalid)
    {
        if (!invalid)
        {
            RestoreOriginalGhostPropertyBlocks();
            return;
        }

        if (ghost == null)
        {
            return;
        }

        if (_invalidOriginalGhost != ghost)
        {
            RestoreOriginalGhostPropertyBlocks();
            _invalidOriginalGhost = ghost;
        }

        InvalidOriginalGhostPropertyBlock.Clear();
        InvalidOriginalGhostPropertyBlock.SetColor(OriginalGhostColorProperty, new Color(1f, 0.15f, 0.1f, 0.55f));
        InvalidOriginalGhostPropertyBlock.SetColor(OriginalGhostEmissionColorProperty, new Color(1f, 0.05f, 0.02f, 0.4f));

        ghost.GetComponentsInChildren(true, GhostRenderers);
        foreach (Renderer renderer in GhostRenderers)
        {
            if (renderer == null)
            {
                continue;
            }

            if (!OriginalGhostPropertyBlocks.ContainsKey(renderer))
            {
                MaterialPropertyBlock original = new();
                renderer.GetPropertyBlock(original);
                OriginalGhostPropertyBlocks[renderer] = original;
            }

            renderer.SetPropertyBlock(InvalidOriginalGhostPropertyBlock);
        }
        GhostRenderers.Clear();
    }

    private static void RestoreOriginalGhostPropertyBlocks()
    {
        foreach (KeyValuePair<Renderer, MaterialPropertyBlock> state in OriginalGhostPropertyBlocks)
        {
            if (state.Key != null)
            {
                state.Key.SetPropertyBlock(state.Value);
            }
        }

        OriginalGhostPropertyBlocks.Clear();
        _invalidOriginalGhost = null;
    }

}
