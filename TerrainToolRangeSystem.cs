using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Groundwork;

internal static class TerrainToolRangeSystem
{
    private const int CustomPreviewSegmentCount = 96;
    private const int CustomPreviewMaxSquareEdgeSegmentCount = 256;
    private const float CustomPreviewTargetSquareSegmentLength = 1f;
    private const float CustomPreviewYOffset = 0.06f;
    private const float CustomPreviewLineWidth = 0.045f;
    private const float CustomRangePreviewRefreshInterval = 0.25f;
    private const float CustomRangePreviewHeightmapEdgeEpsilon = 0.001f;
    private const float CustomGridPreviewMarkerSize = 0.16f;
    private const int CustomGridPreviewMaxMarkers = 2048;
    private const float CustomGridPreviewRadiusEpsilon = 0.001f;
    // Terrain RPC validation also runs without a renderer. Resolve shader IDs on first preview use.
    private static class PreviewShader
    {
        internal static readonly int[] Colors =
            [Shader.PropertyToID("_TintColor"), Shader.PropertyToID("_Color"), Shader.PropertyToID("_BaseColor"), Shader.PropertyToID("_EmissionColor")];
    }
    private static readonly Color FallbackPreviewRingColor = new(1f, 0.95f, 0.78f, 0.86f);
    private static readonly ConditionalWeakTable<ObjectDB, ObjectDbState> ObjectDbStates = new();
    private static readonly Dictionary<Piece, TerrainToolRule> RulesByPiece = new();
    private static readonly Dictionary<Piece, TerrainToolRule> CuisineRules = new();
    private static readonly HashSet<TerrainOp.Settings> CuisineBrushes = new();
    private static readonly Dictionary<string, List<NormalizedTerrainToolConfig>> RuleConfigsByTool = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, float> CurrentRanges = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Player, PendingPlacementCost> PendingPlacementCosts = new();
    private static readonly Dictionary<Player, ActivePlacementContext> ActivePlacements = new();
    private static readonly HashSet<string> ReportedWarnings = new(StringComparer.OrdinalIgnoreCase);
    private static TerrainToolRule? ActiveRangeRule;
    private static GroundworkPlugin.TerrainToolRangePreviewMode? ActivePreviewMode;
    private static GameObject? CachedTerrainOpsGhost;
    private static TerrainOp[] CachedTerrainOps = Array.Empty<TerrainOp>();
    private static readonly List<TerrainOpSettingsState> CachedTerrainOpSettingsStates = [];
    private static readonly HashSet<string> AimHeightHintPiecePrefabNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "mud_road_v2",
        "paved_road_v2"
    };
    private const string AimHeightHint = "Uses your standing height by default.\nShift+Click to use the aimed ground height instead.";
    private static GameObject? ScaledPlacementGhost;
    private static Vector3 ScaledPlacementGhostBaseScale;
    private static readonly List<PreviewTransformScaleState> ScaledPreviewTransforms = [];
    private static readonly List<ParticleSystem> ScaledPreviewParticleSystems = [];
    private static float ScaledPlacementGhostLastVisualScale = -1f;
    private static GameObject? CustomRangePreviewObject;
    private static LineRenderer? CustomRangePreviewLine;
    private static Material? CustomRangePreviewMaterial;
    private static GameObject? CustomGridPreviewObject;
    private static MeshFilter? CustomGridPreviewMeshFilter;
    private static MeshRenderer? CustomGridPreviewRenderer;
    private static Mesh? CustomGridPreviewMesh;
    private static GameObject? CustomRangePreviewGhost;
    private static Color CustomRangePreviewColor = FallbackPreviewRingColor;
    private static int CustomGridPreviewSignature;
    private static bool CustomGridPreviewSignatureValid;
    private static GridPreviewState? LastGridPreviewState;
    private static readonly List<Heightmap> CustomRangePreviewHeightmaps = [];
    private static readonly List<Heightmap> CustomRangeSurfaceHeightmaps = [];
    private static readonly List<Vector3> CustomRangePreviewPositions = [];
    private static Vector3 CustomRangePreviewLastCenter;
    private static float CustomRangePreviewLastRadius;
    private static CustomRangePreviewShape CustomRangePreviewLastShape;
    private static float CustomRangePreviewNextRefreshTime;
    private static bool CustomRangePreviewGeometryValid;
    private static readonly List<Heightmap> CustomGridPreviewHeightmaps = [];
    private static readonly List<Vector3> CustomGridPreviewVertices = [];
    private static readonly List<int> CustomGridPreviewIndices = [];
    private static readonly List<Color> CustomGridPreviewColors = [];
    private static readonly List<PreviewVisualVisibilityState> HiddenPreviewVisuals = [];
    private static GameObject? RangeLabelObject;
    private static TextMeshProUGUI? RangeLabelText;
    private static TextMeshProUGUI? AimHeightLabelText;

    // ObjectDB rule setup and restoration.
    internal static void Shutdown()
    {
        try
        {
            ObjectDB? objectDb = ObjectDB.instance;
            if (objectDb != null && ObjectDbStates.TryGetValue(objectDb, out ObjectDbState? state))
            {
                try
                {
                    RestoreOriginalCosts(state);
                }
                finally
                {
                    ObjectDbStates.Remove(objectDb);
                }
            }
        }
        finally
        {
            ClearRuntimeState();
            CurrentRanges.Clear();
            ReportedWarnings.Clear();
            SuppressCameraZoomThisFrame = false;
            DestroyRuntimeObjects();
        }
    }

    internal static void RestoreObjectDb(ObjectDB objectDb)
    {
        if (objectDb == null)
        {
            return;
        }

        ObjectDbState state = ObjectDbStates.GetValue(objectDb, _ => new ObjectDbState());
        RestoreOriginalCosts(state);
        ClearRuntimeState();
    }

    internal static void ApplyToObjectDb(ObjectDB objectDb, IReadOnlyList<NormalizedTerrainToolConfig> configs)
    {
        if (objectDb == null)
        {
            return;
        }

        ObjectDbState state = ObjectDbStates.GetValue(objectDb, _ => new ObjectDbState());

        if (configs.Count == 0)
        {
            return;
        }

        foreach (NormalizedTerrainToolConfig config in configs)
        {
            if (ValheimCuisineCompat.OwnsSoil(config.PiecePrefabName)) continue;
            if (!RuleConfigsByTool.TryGetValue(config.ToolPrefabName, out List<NormalizedTerrainToolConfig>? toolConfigs))
            {
                toolConfigs = [];
                RuleConfigsByTool[config.ToolPrefabName] = toolConfigs;
            }

            toolConfigs.Add(config);
        }

        foreach (string toolPrefabName in RuleConfigsByTool.Keys)
        {
            GameObject? toolPrefab = objectDb.GetItemPrefab(toolPrefabName);
            PieceTable? pieceTable = toolPrefab?.GetComponent<ItemDrop>()?.m_itemData?.m_shared?.m_buildPieces;
            if (pieceTable != null)
            {
                ApplyToPieceTable(objectDb, state, toolPrefabName, pieceTable);
            }
        }
    }

    internal static void ApplyToPlayerBuildPieces(Player player)
    {
        if (player == null || ObjectDB.instance == null)
        {
            return;
        }

        string toolPrefabName = ResolveCurrentToolPrefabName(player);
        if (string.IsNullOrWhiteSpace(toolPrefabName) ||
            !RuleConfigsByTool.ContainsKey(toolPrefabName) ||
            player.GetBuildTool() == null)
        {
            return;
        }

        ObjectDbState state = ObjectDbStates.GetValue(ObjectDB.instance, _ => new ObjectDbState());
        ApplyToPieceTable(ObjectDB.instance, state, toolPrefabName, player.GetBuildTool());
    }

    // Player input, range selection, and placement lifecycle.
    internal static void UpdateInput(Player player)
    {
        if (player == null || player != Player.m_localPlayer)
        {
            return;
        }

        CleanupExpiredPendingCosts();

        if (!player.InPlaceMode() || !TryGetSelectedRule(player, out TerrainToolRule rule))
        {
            ClearActiveRangeRule();
            ClearRangePreview();
            return;
        }

        if (!rule.RangeEnabled)
        {
            ClearActiveRangeRule();
            ClearRangePreview();
            return;
        }

        SetActiveRangeRule(rule);
        RefreshToolArea(rule);
        TryTogglePreviewMode();
        if (rule.MinRange == rule.MaxRange) return;

        float scroll = ZInput.GetMouseScrollWheel();
        if (Mathf.Abs(scroll) < 0.01f || !IsRangeModifierHeld())
        {
            return;
        }

        float currentRange = GetCurrentRange(rule);
        float step = GroundworkToolsDomain.TerrainToolRangeStep;
        float nextRange = currentRange + Math.Sign(scroll) * step;
        // A partial PoV cap can fall between wheel steps. Round before clipping at that cap.
        if (!rule.PartialArea) nextRange = Mathf.Clamp(nextRange, rule.MinRange, rule.MaxRange);
        nextRange = Mathf.Round(nextRange / step) * step;
        nextRange = Mathf.Clamp(nextRange, rule.MinRange, rule.MaxRange);
        if (Mathf.Abs(nextRange - currentRange) < 0.001f)
        {
            return;
        }

        CurrentRanges[rule.Id] = nextRange;
        ApplyCurrentCostToPiece(rule);
        SuppressCameraZoomThisFrame = true;
    }

    internal static void ApplyCurrentRangeToGhost(Player player)
    {
        if (player == null || player != Player.m_localPlayer)
        {
            return;
        }

        if (GameAccess.PlacementGhost(player) == null || !TryGetSelectedRule(player, out TerrainToolRule rule) || !rule.RangeEnabled)
        {
            ClearActiveRangeRule();
            ClearRangePreview();
            return;
        }

        SetActiveRangeRule(rule);

        GameObject ghost = GameAccess.PlacementGhost(player);
        TerrainOp[] terrainOps = GetCachedTerrainOps(ghost);
        RestoreCachedTerrainOpSettings();
        float range = GetCurrentRange(rule);
        ApplyRangeToTerrainOps(terrainOps, range, rule);
        Vector3? gridPreviewCenter = null;
        if (IsGridRangePreviewEnabled())
        {
            ResetScaledPlacementGhost();
            gridPreviewCenter = ApplyCustomRangePreview(ghost, terrainOps, rule, range);
        }
        else
        {
            ClearCustomRangePreview();
            ApplyRangeToGhostVisual(ghost, rule, range);
        }

        UpdateRangeLabel(ghost, terrainOps, range, gridPreviewCenter);
    }

    internal static void AppendPieceDescription(Piece? piece)
    {
        if (piece == null || !TryRule(piece, out TerrainToolRule rule))
        {
            return;
        }

        if (rule.Alternatives == null && !CuisineRules.ContainsKey(piece)) ApplyCurrentCostToPiece(rule);
        if (!rule.RangeEnabled)
        {
            return;
        }

        float range = GetCurrentRange(rule);
        string rangeInfo = FormatPreviewToggleHint();
        if (rule.AreaLocked)
        {
            rangeInfo += "\n" + GroundworkLocalization.Text("groundwork_terrain_pov_locked", "Changing radius requires a PoV tool area bonus");
        }
        else if (rule.MinRange != rule.MaxRange)
        {
            string shortcut = FormatRangeModifierShortcut();
            string rangeHint = shortcut.Length == 0
                ? GroundworkLocalization.Text("groundwork_terrain_range_hotkey_unbound", "Terrain range adjustment hotkey is unbound")
                : GroundworkLocalization.Format(
                    "groundwork_terrain_range_adjust_hint",
                    "{0} + {1} : adjust terrain range",
                    shortcut,
                    GroundworkInputIcons.MouseWheel);
            rangeInfo += $"\n{rangeHint} ({FormatRange(range)}m)";
        }
        piece.m_description = string.IsNullOrWhiteSpace(piece.m_description)
            ? rangeInfo
            : $"{piece.m_description}\n{rangeInfo}";
    }

    internal static bool ShouldSuppressCameraZoomInput()
    {
        if (Player.m_localPlayer == null ||
            !IsRangeModifierHeld() ||
            !TryGetSelectedRule(Player.m_localPlayer, out TerrainToolRule rule) ||
            !rule.RangeEnabled || rule.MinRange == rule.MaxRange)
        {
            return SuppressCameraZoomThisFrame;
        }

        return true;
    }

    internal static void BeginTryPlacePiece(Player player, Piece piece)
    {
        if (player == null)
        {
            return;
        }

        ActivePlacements.Remove(player);
        if (piece == null || !TryRule(piece, out TerrainToolRule rule))
        {
            return;
        }

        ActivePlacements[player] = new ActivePlacementContext(
            rule,
            GetCurrentRange(rule),
            GameAccess.RightItem(player),
            CreateActiveGridPlacementState(rule));
    }

    internal static bool ControlsSoil(Player player, Piece piece) =>
        player && player == Player.m_localPlayer && piece && ActivePlacements.TryGetValue(player, out var placement) &&
        placement.Rule.ManagedSoil && placement.Rule.Piece == piece && placement.ExpectedTool != null &&
        ReferenceEquals(placement.ExpectedTool, GameAccess.RightItem(player)) &&
        placement.Rule.ToolName.Equals(ResolveCurrentToolPrefabName(player), StringComparison.OrdinalIgnoreCase);

    internal static void EndTryPlacePiece(Player player, Piece piece, bool placed)
    {
        if (player == null)
        {
            return;
        }

        if (placed && ActivePlacements.TryGetValue(player, out ActivePlacementContext placement))
        {
            PendingPlacementCosts[player] = new PendingPlacementCost(
                placement.Rule,
                placement.Range,
                Time.frameCount,
                placement.ExpectedTool);
            InvalidateCustomRangePreviewGeometry();
            InvalidateCustomGridPreview();
        }

        ActivePlacements.Remove(player);
    }

    internal static TerrainOpSettingsState? PrepareTerrainOp(TerrainOp terrainOp)
    {
        if (terrainOp == null || Player.m_localPlayer == null ||
            !ActivePlacements.TryGetValue(Player.m_localPlayer, out ActivePlacementContext placement) ||
            !placement.Rule.RangeEnabled)
        {
            return null;
        }

        TerrainToolRule rule = placement.Rule;
        bool cuisineStroke = CuisineRules.ContainsKey(rule.Piece);
        if (cuisineStroke && Utils.GetPrefabName(terrainOp.gameObject) != rule.PiecePrefabName) return null;
        TerrainOpSettingsState state = TerrainOpSettingsState.Capture(terrainOp.m_settings);
        ApplyTerrainOpOverrides(terrainOp.m_settings, rule);
        ApplyRangeToSettings(terrainOp.m_settings, placement.Range);
        ApplyCapturedGridPreviewPosition(placement.GridPlacementState, terrainOp);
        if (cuisineStroke && !TerrainOp.m_forceDisableTerrainOps && terrainOp.m_settings.m_paintCleared)
        {
            var center = terrainOp.transform.position;
            var map = Heightmap.FindHeightmap(center);
            if (map)
            {
                var sample = terrainOp.m_settings.m_halfOffset ? center - new Vector3(0.5f, 0f, 0.5f) : center;
                map.WorldToVertexMask(sample, out int x, out int z);
                var corner = map.VertexMaskToWorld(x, z);
                center = new Vector3(corner.x + 0.5f * map.m_scale, center.y, corner.z + 0.5f * map.m_scale);
            }
            placement.SoilCenter = center;
            placement.SoilRadius = terrainOp.m_settings.m_paintRadius;
            ActivePlacements[Player.m_localPlayer] = placement;
        }
        return state;
    }

    internal static void RestoreTerrainOp(TerrainOp terrainOp, TerrainOpSettingsState? state)
    {
        if (terrainOp == null || state == null)
        {
            return;
        }

        state.Restore(terrainOp.m_settings);
    }

    internal static void CheckDynamicStamina(Character character, ref bool result)
    {
        if (!result ||
            character is not Player player ||
            player != Player.m_localPlayer ||
            !IsPlacementButtonDown() ||
            !TryGetSelectedRule(player, out TerrainToolRule rule) ||
            !rule.RangeEnabled)
        {
            return;
        }

        float requiredStamina = GameAccess.BuildStamina(player) * rule.GetStaminaCostMultiplier(GetCurrentRange(rule));
        if (player.GetStamina() + 0.001f < requiredStamina)
        {
            result = false;
        }
    }

    internal static void CheckDynamicRequirements(Player player, Piece piece, Player.RequirementMode mode, ref bool result)
    {
        if (!result ||
            mode != Player.RequirementMode.CanBuild ||
            player == null ||
            piece == null ||
            player.NoCostCheat() ||
            ZoneSystem.instance.GetGlobalKey(piece.FreeBuildKey()) ||
            !TryRule(piece, out TerrainToolRule rule))
        {
            return;
        }

        ItemDrop.ItemData? rightItem = GameAccess.RightItem(player);
        if (rightItem?.m_shared?.m_useDurability != true)
        {
            return;
        }

        float requiredDurability = GetScaledPlaceDurability(player, rightItem, rule, GetCurrentRange(rule));
        if (requiredDurability > 0f && rightItem.m_durability + 0.001f < requiredDurability)
        {
            result = false;
        }
    }

    internal static void ApplyDynamicBuildStamina(Player player, ref float stamina)
    {
        if (player == null ||
            !TryGetCurrentPendingPlacementCost(player, out PendingPlacementCost? pendingCost) ||
            !pendingCost.TryConsumeStamina(out float multiplier))
        {
            return;
        }

        stamina *= multiplier;
        RemoveCompletedPendingPlacementCost(player, pendingCost);
    }

    internal static void ApplyDynamicPlaceDurability(Player player, ItemDrop.ItemData tool, ref float durability)
    {
        if (player == null ||
            tool == null ||
            !TryGetCurrentPendingPlacementCost(player, out PendingPlacementCost? pendingCost) ||
            !pendingCost.TryConsumeDurability(tool, out float multiplier))
        {
            return;
        }

        durability *= multiplier;
        RemoveCompletedPendingPlacementCost(player, pendingCost);
    }

    private static void ApplyToPieceTable(ObjectDB objectDb, ObjectDbState state, string toolPrefabName, PieceTable pieceTable)
    {
        if (!RuleConfigsByTool.TryGetValue(toolPrefabName, out List<NormalizedTerrainToolConfig>? configs))
        {
            return;
        }

        foreach (NormalizedTerrainToolConfig config in configs)
        {
            Piece? piece = FindPiece(pieceTable, config.PiecePrefabName);
            if (piece == null)
            {
                continue;
            }
            if (config.UseAlternativeCost && !piece.GetComponentInChildren<TerrainOp>(true) &&
                !piece.GetComponentInChildren<TerrainModifier>(true))
            {
                WarnOnce($"non_terrain_or:{piece.name}", $"Ignoring 'cost: !or' on '{piece.name}': alternative costs apply to terrain operations.");
                continue;
            }

            if (!state.OriginalCosts.ContainsKey(piece))
            {
                state.OriginalCosts[piece] = CloneRequirements(piece.m_resources);
            }

            Piece.Requirement[] baseRequirements = config.HasCostOverride
                ? BuildRequirements(objectDb, config)
                : CloneRequirements(state.OriginalCosts[piece]);
            piece.m_resources = CloneRequirements(baseRequirements);

            TerrainToolRule rule = TerrainToolRule.Create(config, piece, DetectBaseRange(piece), baseRequirements);
            RulesByPiece[piece] = rule;
            if (CurrentRanges.TryGetValue(rule.Id, out float current))
            {
                CurrentRanges[rule.Id] = Mathf.Clamp(current, rule.MinRange, rule.MaxRange);
            }

            ApplyCurrentCostToPiece(rule);
        }
    }

    internal static Piece? FindPiece(PieceTable pieceTable, string piecePrefabName)
    {
        foreach (GameObject piecePrefab in pieceTable.m_pieces)
        {
            if (piecePrefab == null)
            {
                continue;
            }

            Piece? piece = piecePrefab.GetComponent<Piece>();
            if (piece == null)
            {
                continue;
            }

            if (piecePrefab.name.Equals(piecePrefabName, StringComparison.OrdinalIgnoreCase) ||
                piece.name.Equals(piecePrefabName, StringComparison.OrdinalIgnoreCase) ||
                piece.m_name.Equals(piecePrefabName, StringComparison.OrdinalIgnoreCase))
            {
                return piece;
            }
        }

        return null;
    }

    internal static Piece.Requirement[] BuildRequirements(ObjectDB objectDb, NormalizedTerrainToolConfig config)
    {
        List<Piece.Requirement> requirements = new();
        string configId = $"{config.ToolPrefabName}:{config.PiecePrefabName}";
        foreach ((string itemPrefabName, int amount) in config.Cost)
        {
            if (amount <= 0)
            {
                continue;
            }

            ItemDrop? itemDrop = objectDb.GetItemPrefab(itemPrefabName)?.GetComponent<ItemDrop>();
            if (itemDrop == null)
            {
                WarnOnce($"missing_cost_item:{configId}:{itemPrefabName}",
                    $"Terrain tool '{configId}' skipped cost item '{itemPrefabName}': item prefab was not found in ObjectDB.");
                continue;
            }

            requirements.Add(new Piece.Requirement
            {
                m_resItem = itemDrop,
                m_amount = amount,
                m_recover = false
            });
        }

        return requirements.ToArray();
    }

    private static void ApplyCurrentCostToPiece(TerrainToolRule rule)
    {
        if (rule.Piece == null)
        {
            return;
        }

        var rows = BuildScaledRequirements(rule.BaseRequirements, rule.GetMaterialCostMultiplier(GetCurrentRange(rule)));
        if (rule.Alternatives != null) rule.Alternatives.SetPrices(rows);
        else rule.Piece.m_resources = rows;
    }

    private static bool TryRule(Piece piece, out TerrainToolRule rule) =>
        RulesByPiece.TryGetValue(piece, out rule) || CuisineRules.TryGetValue(piece, out rule);

    internal static TerrainAlternativeCost? AlternativesFor(Piece? piece) =>
        piece && TryRule(piece!, out var rule) ? rule.Alternatives : null;

    // Reprice before the HUD or CraftFrom reads the bill, including alternative rows.
    // Do not republish a bill from inside a payment callback.
    internal static TerrainAlternativeCost? RefreshQuote(Piece? piece)
    {
        if (!piece || !TryRule(piece!, out var rule)) return null;
        RefreshToolArea(rule);
        return rule.Alternatives;
    }

    private static void RefreshToolArea(TerrainToolRule rule)
    {
        if (!rule.ManagedSoil || !Player.m_localPlayer || ActivePlacements.ContainsKey(Player.m_localPlayer)) return;
        float before = GetCurrentRange(rule);
        if (!rule.SetAreaRank(PathOfValheimanCompatSystem.ToolAreaRank())) return;
        float range = GetCurrentRange(rule);
        if (CurrentRanges.ContainsKey(rule.Id)) CurrentRanges[rule.Id] = range;
        if (range != before) ApplyCurrentCostToPiece(rule);
    }

    internal static void SetCuisineRule(NormalizedTerrainToolConfig config, Piece piece, float nativeRadius,
        Piece.Requirement[] rows, TerrainOp.Settings? brush)
    {
        if (brush != null) CuisineBrushes.Add(brush);
        if (!config.RangeEnabled && !config.HasCostOverride) return;
        var rule = TerrainToolRule.Create(config, piece, nativeRadius, rows);
        CuisineRules[piece] = rule;
        if (CurrentRanges.TryGetValue(rule.Id, out float range)) CurrentRanges[rule.Id] = Mathf.Clamp(range, rule.MinRange, rule.MaxRange);
        ApplyCurrentCostToPiece(rule);
    }

    internal static void ClearCuisineRules(bool leavingWorld)
    {
        if (ActiveRangeRule != null && CuisineRules.ContainsKey(ActiveRangeRule.Piece))
        {
            ActiveRangeRule = null;
            ClearRangePreview();
        }
        if (leavingWorld) foreach (var rule in CuisineRules.Values) CurrentRanges.Remove(rule.Id);
        CuisineRules.Clear();
        CuisineBrushes.Clear();
    }

    // The placer commits Cuisine's marker and pays under its current synced rule. A terrain owner
    // may receive the corresponding paint after a YAML reload. Retain that issued footprint.
    internal static bool AcceptsPaintRadius(TerrainOp.Settings settings, float radius) =>
        !CuisineBrushes.Contains(settings) || (radius >= 1f - 0.001f && radius <= ValheimCuisineCompat.MaxBrushRadius + 0.001f);

    internal static void TakeCuisineFootprint(string prefab, ref Vector3 position, ref float radius)
    {
        var player = Player.m_localPlayer;
        if (player && ActivePlacements.TryGetValue(player, out var placement) &&
            placement.Rule.PiecePrefabName == prefab && placement.SoilRadius > 0f)
        {
            position = placement.SoilCenter;
            radius = placement.SoilRadius;
            placement.SoilRadius = 0f;
            ActivePlacements[player] = placement;
        }
    }

    private static Piece.Requirement[] BuildScaledRequirements(Piece.Requirement[] baseRequirements, float multiplier)
    {
        if (baseRequirements.Length == 0)
        {
            return Array.Empty<Piece.Requirement>();
        }

        Piece.Requirement[] scaled = new Piece.Requirement[baseRequirements.Length];
        for (int index = 0; index < baseRequirements.Length; index++)
        {
            Piece.Requirement requirement = baseRequirements[index];
            scaled[index] = new Piece.Requirement
            {
                m_resItem = requirement.m_resItem,
                m_amount = Mathf.CeilToInt(requirement.m_amount * Mathf.Max(1f, multiplier)),
                m_upgraderResource = requirement.m_upgraderResource,
                m_amountPerLevel = requirement.m_amountPerLevel,
                m_extraAmountOnlyOneIngredient = requirement.m_extraAmountOnlyOneIngredient,
                m_recover = requirement.m_recover
            };
        }

        return scaled;
    }

    private static void ClearRuntimeState()
    {
        RulesByPiece.Clear();
        RuleConfigsByTool.Clear();
        PendingPlacementCosts.Clear();
        ActivePlacements.Clear();
        LastGridPreviewState = null;
        ActiveRangeRule = null;
        ActivePreviewMode = null;
        ClearRangePreview();
        HideAimHeightLabel();
    }

    private static void DestroyRuntimeObjects()
    {
        if (CustomRangePreviewObject != null)
        {
            UnityEngine.Object.Destroy(CustomRangePreviewObject);
        }

        if (CustomGridPreviewObject != null)
        {
            UnityEngine.Object.Destroy(CustomGridPreviewObject);
        }

        if (RangeLabelObject != null)
        {
            UnityEngine.Object.Destroy(RangeLabelObject);
        }

        if (AimHeightLabelText != null)
        {
            UnityEngine.Object.Destroy(AimHeightLabelText.gameObject);
        }

        if (CustomGridPreviewMesh != null)
        {
            UnityEngine.Object.Destroy(CustomGridPreviewMesh);
        }

        if (CustomRangePreviewMaterial != null)
        {
            UnityEngine.Object.Destroy(CustomRangePreviewMaterial);
        }

        CustomRangePreviewObject = null;
        CustomRangePreviewLine = null;
        CustomRangePreviewMaterial = null;
        CustomGridPreviewObject = null;
        CustomGridPreviewMeshFilter = null;
        CustomGridPreviewRenderer = null;
        CustomGridPreviewMesh = null;
        CustomRangePreviewGhost = null;
        CustomRangePreviewColor = FallbackPreviewRingColor;
        InvalidateCustomRangePreviewGeometry();
        CustomGridPreviewSignature = 0;
        CustomGridPreviewSignatureValid = false;
        LastGridPreviewState = null;
        RangeLabelObject = null;
        RangeLabelText = null;
        AimHeightLabelText = null;
        CustomRangePreviewHeightmaps.Clear();
        CustomGridPreviewHeightmaps.Clear();
        CustomGridPreviewVertices.Clear();
        CustomGridPreviewIndices.Clear();
        CustomGridPreviewColors.Clear();
    }

    private static void RestoreOriginalCosts(ObjectDbState state)
    {
        foreach ((Piece piece, Piece.Requirement[] requirements) in state.OriginalCosts)
        {
            if (piece != null)
            {
                piece.m_resources = CloneRequirements(requirements);
            }
        }
    }

    private static Piece.Requirement[] CloneRequirements(Piece.Requirement[]? requirements)
    {
        if (requirements == null || requirements.Length == 0)
        {
            return Array.Empty<Piece.Requirement>();
        }

        Piece.Requirement[] clone = new Piece.Requirement[requirements.Length];
        for (int index = 0; index < requirements.Length; index++)
        {
            Piece.Requirement requirement = requirements[index];
            clone[index] = new Piece.Requirement
            {
                m_resItem = requirement.m_resItem,
                m_amount = requirement.m_amount,
                m_amountPerLevel = requirement.m_amountPerLevel,
                m_extraAmountOnlyOneIngredient = requirement.m_extraAmountOnlyOneIngredient,
                m_recover = requirement.m_recover
            };
        }

        return clone;
    }

    private static bool TryGetSelectedRule(Player player, out TerrainToolRule rule)
    {
        rule = null!;
        Piece? piece = player.GetBuildTool() != null ? player.GetBuildTool().GetSelectedPiece() : null;
        return piece != null && TryRule(piece, out rule);
    }

    private static string ResolveCurrentToolPrefabName(Player player)
    {
        ItemDrop.ItemData? rightItem = GameAccess.RightItem(player);
        return rightItem?.m_dropPrefab != null ? rightItem.m_dropPrefab.name : "";
    }

    private static float GetCurrentRange(TerrainToolRule rule)
    {
        return Mathf.Clamp(CurrentRanges.TryGetValue(rule.Id, out float range) ? range : rule.DefaultRange,
            rule.MinRange, rule.MaxRange);
    }

    private static void SetActiveRangeRule(TerrainToolRule rule)
    {
        if (ActiveRangeRule != null && ActiveRangeRule.Id.Equals(rule.Id, StringComparison.OrdinalIgnoreCase))
        {
            ActiveRangeRule = rule;
            ActivePreviewMode ??= GetDefaultPreviewMode();
            return;
        }

        ClearActiveRangeRule();
        ActiveRangeRule = rule;
        ActivePreviewMode = GetDefaultPreviewMode();
    }

    private static void ClearActiveRangeRule()
    {
        if (ActiveRangeRule == null)
        {
            return;
        }

        ResetCurrentRangeToDefault(ActiveRangeRule);
        ActiveRangeRule = null;
        ActivePreviewMode = null;
    }

    private static void ResetCurrentRangeToDefault(TerrainToolRule rule)
    {
        CurrentRanges.Remove(rule.Id);
        ApplyCurrentCostToPiece(rule);
    }

    private static GroundworkPlugin.TerrainToolRangePreviewMode GetDefaultPreviewMode()
    {
        return GroundworkToolsDomain.TerrainToolDefaultPreviewMode;
    }

    private static GroundworkPlugin.TerrainToolRangePreviewMode GetCurrentPreviewMode()
    {
        ActivePreviewMode ??= GetDefaultPreviewMode();
        return ActivePreviewMode.Value;
    }

    private static void TryTogglePreviewMode()
    {
        if (!CanHandlePreviewToggleInput() ||
            !GroundworkToolsDomain.TerrainToolPreviewToggleHotkey.IsKeyDown())
        {
            return;
        }

        ActivePreviewMode = GetCurrentPreviewMode() == GroundworkPlugin.TerrainToolRangePreviewMode.Grid
            ? GroundworkPlugin.TerrainToolRangePreviewMode.Vanilla
            : GroundworkPlugin.TerrainToolRangePreviewMode.Grid;
        ClearRangePreview();
    }

    private static bool CanHandlePreviewToggleInput()
    {
        return !Hud.IsPieceSelectionVisible() &&
               !Hud.InRadial() &&
               !InventoryGui.IsVisible() &&
               !Menu.IsVisible() &&
               !Console.IsVisible() &&
               (Chat.instance == null || !Chat.instance.HasFocus());
    }

    private static float DetectBaseRange(Piece piece)
    {
        float radius = 0f;
        foreach (TerrainOp terrainOp in piece.GetComponentsInChildren<TerrainOp>(includeInactive: true))
        {
            radius = Mathf.Max(radius, DetectRepresentativeRange(terrainOp.m_settings));
        }

        return radius;
    }

    private static void ApplyRangeToTerrainOps(IEnumerable<TerrainOp> terrainOps, float range, TerrainToolRule rule)
    {
        foreach (TerrainOp terrainOp in terrainOps)
        {
            if (terrainOp != null)
            {
                ApplyTerrainOpOverrides(terrainOp.m_settings, rule);
                ApplyRangeToSettings(terrainOp.m_settings, range);
            }
        }
    }

    private static TerrainOp[] GetCachedTerrainOps(GameObject ghost)
    {
        if (ghost == null)
        {
            ClearCachedTerrainOps();
            return Array.Empty<TerrainOp>();
        }

        if (CachedTerrainOpsGhost == ghost)
        {
            return CachedTerrainOps;
        }

        ClearCachedTerrainOps();
        CachedTerrainOpsGhost = ghost;
        CachedTerrainOps = ghost.GetComponentsInChildren<TerrainOp>(includeInactive: true);
        CachedTerrainOpSettingsStates.Clear();
        foreach (TerrainOp terrainOp in CachedTerrainOps)
        {
            if (terrainOp?.m_settings != null)
            {
                CachedTerrainOpSettingsStates.Add(TerrainOpSettingsState.Capture(terrainOp.m_settings));
            }
        }

        InvalidateCustomGridPreview();
        return CachedTerrainOps;
    }

    private static void ClearCachedTerrainOps()
    {
        RestoreCachedTerrainOpSettings();
        CachedTerrainOpsGhost = null;
        CachedTerrainOps = Array.Empty<TerrainOp>();
        CachedTerrainOpSettingsStates.Clear();
    }

    private static void RestoreCachedTerrainOpSettings()
    {
        foreach (TerrainOpSettingsState state in CachedTerrainOpSettingsStates)
        {
            state.Restore();
        }
    }

    private static void ApplyTerrainOpOverrides(TerrainOp.Settings settings, TerrainToolRule rule)
    {
        if (settings == null || rule == null)
        {
            return;
        }

        if (!ShouldKeepPavedRoadSmoothHeight(rule))
        {
            settings.m_smooth = false;
        }
    }

    private static bool ShouldKeepPavedRoadSmoothHeight(TerrainToolRule rule)
    {
        return !rule.PiecePrefabName.Equals("paved_road_v2", StringComparison.OrdinalIgnoreCase) ||
               GroundworkToolsDomain.PavedRoadSmoothHeight;
    }

    private static void ApplyRangeToSettings(TerrainOp.Settings settings, float range)
    {
        float representativeRange = DetectRepresentativeRange(settings);
        if (representativeRange <= 0.001f)
        {
            return;
        }

        float scale = Mathf.Max(0f, range) / representativeRange;
        if (settings.m_levelRadius > 0f)
        {
            settings.m_levelRadius *= scale;
        }

        if (settings.m_raiseRadius > 0f)
        {
            settings.m_raiseRadius *= scale;
        }

        if (settings.m_smoothRadius > 0f)
        {
            settings.m_smoothRadius *= scale;
        }

        if (settings.m_paintRadius > 0f)
        {
            settings.m_paintRadius *= scale;
        }
    }

    private static float DetectRepresentativeRange(TerrainOp.Settings settings)
    {
        if (settings.m_level && settings.m_levelRadius > 0f)
        {
            return settings.m_levelRadius;
        }

        if (settings.m_raise && settings.m_raiseRadius > 0f)
        {
            return settings.m_raiseRadius;
        }

        if (settings.m_smooth && settings.m_smoothRadius > 0f)
        {
            return settings.m_smoothRadius;
        }

        if (settings.m_paintRadius > 0f)
        {
            return settings.m_paintRadius;
        }

        return Mathf.Max(settings.m_levelRadius, settings.m_raiseRadius, settings.m_smoothRadius, settings.m_paintRadius);
    }

    private static bool IsGridRangePreviewEnabled()
    {
        return GetCurrentPreviewMode() == GroundworkPlugin.TerrainToolRangePreviewMode.Grid;
    }

    private static void ApplyRangeToGhostVisual(GameObject ghost, TerrainToolRule rule, float range)
    {
        if (ghost == null)
        {
            ResetScaledPlacementGhost();
            return;
        }

        if (ScaledPlacementGhost != ghost)
        {
            ResetScaledPlacementGhost();
            ScaledPlacementGhost = ghost;
            ScaledPlacementGhostBaseScale = ghost.transform.localScale;
            CapturePreviewVisuals(ghost);
        }

        float scale = rule.GetVisualRangeScale(range);
        ghost.transform.localScale = ScaledPlacementGhostBaseScale;
        if (ScaledPreviewTransforms.Count == 0)
        {
            ghost.transform.localScale = new Vector3(
                ScaledPlacementGhostBaseScale.x * scale,
                ScaledPlacementGhostBaseScale.y,
                ScaledPlacementGhostBaseScale.z * scale);
        }
        else
        {
            foreach (PreviewTransformScaleState transformState in ScaledPreviewTransforms)
            {
                transformState.Apply(scale);
            }
        }

        if (Mathf.Abs(ScaledPlacementGhostLastVisualScale - scale) > 0.001f)
        {
            RestartPreviewParticles();
            ScaledPlacementGhostLastVisualScale = scale;
        }
    }

    private static void CapturePreviewVisuals(GameObject ghost)
    {
        ScaledPreviewTransforms.Clear();
        ScaledPreviewParticleSystems.Clear();

        foreach (Transform transform in ghost.GetComponentsInChildren<Transform>(includeInactive: true))
        {
            if (transform == null || !transform.name.Equals("_GhostOnly", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CaptureGhostOnlyVisualTransform(transform);
        }

        ScaledPreviewParticleSystems.AddRange(ghost.GetComponentsInChildren<ParticleSystem>(includeInactive: true));
    }

    private static void CaptureGhostOnlyVisualTransform(Transform ghostOnlyTransform)
    {
        if (HasScalablePreviewVisual(ghostOnlyTransform))
        {
            ScaledPreviewTransforms.Add(new PreviewTransformScaleState(ghostOnlyTransform));
            return;
        }

        foreach (Transform child in ghostOnlyTransform.GetComponentsInChildren<Transform>(includeInactive: true))
        {
            if (child == null || child == ghostOnlyTransform || !HasScalablePreviewVisual(child))
            {
                continue;
            }

            ScaledPreviewTransforms.Add(new PreviewTransformScaleState(child));
        }
    }

    private static bool HasScalablePreviewVisual(Transform transform)
    {
        if (transform.GetComponent<ParticleSystem>() != null)
        {
            return true;
        }

        Renderer? renderer = transform.GetComponent<Renderer>();
        return renderer != null && renderer.enabled;
    }

    private static void ResetScaledPlacementGhost()
    {
        foreach (PreviewTransformScaleState transformState in ScaledPreviewTransforms)
        {
            transformState.Restore();
        }

        if (ScaledPlacementGhost != null)
        {
            ScaledPlacementGhost.transform.localScale = ScaledPlacementGhostBaseScale;
        }

        ScaledPlacementGhost = null;
        ScaledPlacementGhostBaseScale = Vector3.one;
        ScaledPreviewTransforms.Clear();
        ScaledPreviewParticleSystems.Clear();
        ScaledPlacementGhostLastVisualScale = -1f;
    }

    private static void RestartPreviewParticles()
    {
        foreach (ParticleSystem particleSystem in ScaledPreviewParticleSystems)
        {
            if (particleSystem == null || !particleSystem.gameObject.activeInHierarchy)
            {
                continue;
            }

            particleSystem.Clear(withChildren: false);
            particleSystem.Play(withChildren: false);
        }
    }

    // Custom terrain range and grid preview rendering.
    private static Vector3? ApplyCustomRangePreview(GameObject ghost, IReadOnlyList<TerrainOp> terrainOps, TerrainToolRule rule, float range)
    {
        if (ghost == null)
        {
            ClearCustomRangePreview();
            return null;
        }

        if (CustomRangePreviewGhost != ghost)
        {
            RestoreHiddenPreviewVisuals();
            CustomRangePreviewGhost = ghost;
            CustomRangePreviewColor = SamplePreviewRingColor(ghost);
            InvalidateCustomRangePreviewGeometry();
            HideVanillaPreviewVisuals(ghost);
        }

        KeepVanillaPreviewVisualsHidden();
        CaptureLastGridPreviewState(ghost, terrainOps, rule);

        LineRenderer? lineRenderer = EnsureCustomRangePreviewLine();
        if (lineRenderer == null)
        {
            return null;
        }

        Vector3 center = ResolveRangePreviewWorldPoint(ghost, terrainOps);
        float previewRange = Mathf.Max(0.01f, range);
        CustomRangePreviewShape shape = ResolveCustomRangePreviewShape(terrainOps);
        Color ringColor = CustomRangePreviewColor;
        ringColor.a = Mathf.Clamp(ringColor.a <= 0.001f ? 0.28f : ringColor.a * 0.45f, 0.16f, 0.55f);
        UpdateCustomRangePreview(
            lineRenderer,
            center + Vector3.up * CustomPreviewYOffset,
            previewRange,
            shape,
            ringColor);
        UpdateCustomGridPreview(terrainOps, CustomRangePreviewColor);
        lineRenderer.gameObject.SetActive(true);
        return center;
    }

    private static LineRenderer? EnsureCustomRangePreviewLine()
    {
        if (CustomRangePreviewLine != null && CustomRangePreviewObject != null)
        {
            return CustomRangePreviewLine;
        }

        CustomRangePreviewObject = new GameObject("Groundwork_TerrainToolRangePreview");
        CustomRangePreviewObject.hideFlags = HideFlags.DontSave;
        CustomRangePreviewLine = CustomRangePreviewObject.AddComponent<LineRenderer>();
        Material? material = GetCustomRangePreviewMaterial();
        if (material != null)
        {
            CustomRangePreviewLine.material = material;
        }

        CustomRangePreviewLine.useWorldSpace = true;
        CustomRangePreviewLine.positionCount = CustomPreviewSegmentCount + 1;
        CustomRangePreviewLine.widthMultiplier = CustomPreviewLineWidth;
        CustomRangePreviewLine.numCapVertices = 2;
        CustomRangePreviewLine.numCornerVertices = 2;
        CustomRangePreviewLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        CustomRangePreviewLine.receiveShadows = false;
        CustomRangePreviewObject.SetActive(false);
        InvalidateCustomRangePreviewGeometry();
        return CustomRangePreviewLine;
    }

    private static Material? GetCustomRangePreviewMaterial()
    {
        if (CustomRangePreviewMaterial != null)
        {
            return CustomRangePreviewMaterial;
        }

        Shader shader = Shader.Find("Sprites/Default") ??
                        Shader.Find("Legacy Shaders/Particles/Alpha Blended") ??
                        Shader.Find("Standard");
        if (shader == null)
        {
            return null;
        }

        CustomRangePreviewMaterial = new Material(shader)
        {
            color = Color.white,
            hideFlags = HideFlags.DontSave
        };
        return CustomRangePreviewMaterial;
    }

    private static MeshRenderer? EnsureCustomGridPreview()
    {
        if (CustomGridPreviewRenderer != null && CustomGridPreviewMeshFilter != null && CustomGridPreviewObject != null)
        {
            return CustomGridPreviewRenderer;
        }

        CustomGridPreviewObject = new GameObject("Groundwork_TerrainToolGridPreview");
        CustomGridPreviewObject.hideFlags = HideFlags.DontSave;
        CustomGridPreviewMeshFilter = CustomGridPreviewObject.AddComponent<MeshFilter>();
        CustomGridPreviewRenderer = CustomGridPreviewObject.AddComponent<MeshRenderer>();
        Material? material = GetCustomRangePreviewMaterial();
        if (material != null)
        {
            CustomGridPreviewRenderer.sharedMaterial = material;
        }

        CustomGridPreviewRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        CustomGridPreviewRenderer.receiveShadows = false;
        CustomGridPreviewMesh = new Mesh
        {
            name = "Groundwork_TerrainToolGridPreviewMesh",
            hideFlags = HideFlags.DontSave
        };
        CustomGridPreviewMesh.MarkDynamic();
        CustomGridPreviewMeshFilter.sharedMesh = CustomGridPreviewMesh;
        CustomGridPreviewObject.SetActive(false);
        return CustomGridPreviewRenderer;
    }

    private static void UpdateCustomRangePreview(LineRenderer lineRenderer, Vector3 center, float radius, CustomRangePreviewShape shape, Color color)
    {
        color.a = Mathf.Clamp(color.a <= 0.001f ? FallbackPreviewRingColor.a : color.a, 0.2f, 1f);
        lineRenderer.startColor = color;
        lineRenderer.endColor = color;
        lineRenderer.widthMultiplier = CustomPreviewLineWidth;

        float currentTime = Time.realtimeSinceStartup;
        bool geometryUnchanged = CustomRangePreviewGeometryValid &&
                                 CustomRangePreviewLastCenter.x == center.x &&
                                 CustomRangePreviewLastCenter.y == center.y &&
                                 CustomRangePreviewLastCenter.z == center.z &&
                                 CustomRangePreviewLastRadius == radius &&
                                 CustomRangePreviewLastShape == shape;
        if (geometryUnchanged && currentTime < CustomRangePreviewNextRefreshTime)
        {
            return;
        }

        CustomRangePreviewLastCenter = center;
        CustomRangePreviewLastRadius = radius;
        CustomRangePreviewLastShape = shape;
        CustomRangePreviewNextRefreshTime = currentTime + CustomRangePreviewRefreshInterval;
        CustomRangePreviewGeometryValid = true;

        if (!TryBuildTerrainFollowingCustomRangePreview(center, radius, shape))
        {
            BuildFlatCustomRangePreview(center, radius, shape);
        }

        lineRenderer.positionCount = CustomRangePreviewPositions.Count;
        for (int index = 0; index < CustomRangePreviewPositions.Count; index++)
        {
            lineRenderer.SetPosition(index, CustomRangePreviewPositions[index]);
        }
    }

    private static bool TryBuildTerrainFollowingCustomRangePreview(Vector3 center, float radius, CustomRangePreviewShape shape)
    {
        CustomRangePreviewPositions.Clear();
        CustomRangeSurfaceHeightmaps.Clear();
        Heightmap.FindHeightmap(center, radius + 1f, CustomRangeSurfaceHeightmaps);
        for (int index = CustomRangeSurfaceHeightmaps.Count - 1; index >= 0; index--)
        {
            if (!IsCustomRangeSurfaceHeightmapReady(CustomRangeSurfaceHeightmaps[index]))
            {
                CustomRangeSurfaceHeightmaps.RemoveAt(index);
            }
        }

        try
        {
            if (CustomRangeSurfaceHeightmaps.Count == 0)
            {
                return false;
            }

            if (shape == CustomRangePreviewShape.Square)
            {
                int edgeSegmentCount = GetCustomRangeSquareEdgeSegmentCount(radius);
                for (int edge = 0; edge < 4; edge++)
                {
                    Vector3 from = GetCustomRangeSquareCorner(center, radius, edge);
                    Vector3 to = GetCustomRangeSquareCorner(center, radius, edge + 1);
                    for (int segment = 0; segment < edgeSegmentCount; segment++)
                    {
                        Vector3 point = Vector3.Lerp(from, to, segment / (float)edgeSegmentCount);
                        if (!TryAddTerrainFollowingCustomRangePoint(point))
                        {
                            return false;
                        }
                    }
                }
            }
            else
            {
                for (int index = 0; index < CustomPreviewSegmentCount; index++)
                {
                    float angle = index / (float)CustomPreviewSegmentCount * Mathf.PI * 2f;
                    Vector3 point = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                    if (!TryAddTerrainFollowingCustomRangePoint(point))
                    {
                        return false;
                    }
                }
            }

            if (CustomRangePreviewPositions.Count == 0)
            {
                return false;
            }

            CustomRangePreviewPositions.Add(CustomRangePreviewPositions[0]);
            return true;
        }
        finally
        {
            CustomRangeSurfaceHeightmaps.Clear();
        }
    }

    private static bool TryAddTerrainFollowingCustomRangePoint(Vector3 point)
    {
        if (!TryGetCustomRangeSurfaceHeight(point, out float terrainHeight))
        {
            return false;
        }

        point.y = terrainHeight + CustomPreviewYOffset;
        CustomRangePreviewPositions.Add(point);
        return true;
    }

    private static bool TryGetCustomRangeSurfaceHeight(Vector3 point, out float height)
    {
        Heightmap? selectedHeightmap = null;
        Vector3 selectedLocalPoint = default;
        float selectedGridX = 0f;
        float selectedGridZ = 0f;
        float selectedInteriorMargin = float.NegativeInfinity;
        foreach (Heightmap heightmap in CustomRangeSurfaceHeightmaps)
        {
            Vector3 localPoint = heightmap.transform.InverseTransformPoint(point);
            float halfWidth = heightmap.m_width * heightmap.m_scale * 0.5f;
            float gridX = (localPoint.x + halfWidth) / heightmap.m_scale;
            float gridZ = (localPoint.z + halfWidth) / heightmap.m_scale;
            if (float.IsNaN(gridX) || float.IsInfinity(gridX) ||
                float.IsNaN(gridZ) || float.IsInfinity(gridZ) ||
                gridX < -CustomRangePreviewHeightmapEdgeEpsilon ||
                gridZ < -CustomRangePreviewHeightmapEdgeEpsilon ||
                gridX > heightmap.m_width + CustomRangePreviewHeightmapEdgeEpsilon ||
                gridZ > heightmap.m_width + CustomRangePreviewHeightmapEdgeEpsilon)
            {
                continue;
            }

            gridX = Mathf.Clamp(gridX, 0f, heightmap.m_width);
            gridZ = Mathf.Clamp(gridZ, 0f, heightmap.m_width);
            float interiorMargin = Mathf.Min(
                Mathf.Min(gridX, heightmap.m_width - gridX),
                Mathf.Min(gridZ, heightmap.m_width - gridZ)) * heightmap.m_scale;
            // Near a shared edge, prefer the tile that contains the point most deeply.
            if (selectedHeightmap != null && interiorMargin <= selectedInteriorMargin)
            {
                continue;
            }

            selectedHeightmap = heightmap;
            selectedLocalPoint = localPoint;
            selectedGridX = gridX;
            selectedGridZ = gridZ;
            selectedInteriorMargin = interiorMargin;
        }

        if (selectedHeightmap == null)
        {
            height = 0f;
            return false;
        }

        int cellX = Mathf.Min(Mathf.FloorToInt(selectedGridX), selectedHeightmap.m_width - 1);
        int cellZ = Mathf.Min(Mathf.FloorToInt(selectedGridZ), selectedHeightmap.m_width - 1);
        float cellXFactor = selectedGridX - cellX;
        float cellZFactor = selectedGridZ - cellZ;
        float height00 = selectedHeightmap.GetHeight(cellX, cellZ);
        float height10 = selectedHeightmap.GetHeight(cellX + 1, cellZ);
        float height01 = selectedHeightmap.GetHeight(cellX, cellZ + 1);
        float height11 = selectedHeightmap.GetHeight(cellX + 1, cellZ + 1);
        // Match Heightmap.RebuildCollisionMesh's v00-v01-v10 / v10-v01-v11 diagonal.
        float localHeight = cellXFactor + cellZFactor <= 1f
            ? height00 + (height10 - height00) * cellXFactor + (height01 - height00) * cellZFactor
            : height11 + (height01 - height11) * (1f - cellXFactor) +
              (height10 - height11) * (1f - cellZFactor);
        height = selectedHeightmap.transform.TransformPoint(
            new Vector3(selectedLocalPoint.x, localHeight, selectedLocalPoint.z)).y;
        return true;
    }

    private static bool IsCustomRangeSurfaceHeightmapReady(Heightmap? heightmap)
    {
        if (heightmap == null || !heightmap.isActiveAndEnabled || heightmap.IsDistantLod ||
            heightmap.m_width <= 0 || heightmap.m_scale <= 0f ||
            float.IsNaN(heightmap.m_scale) || float.IsInfinity(heightmap.m_scale))
        {
            return false;
        }

        int vertexWidth = heightmap.m_width + 1;
        return GameAccess.Heights(heightmap).Count == vertexWidth * vertexWidth;
    }

    private static void BuildFlatCustomRangePreview(Vector3 center, float radius, CustomRangePreviewShape shape)
    {
        CustomRangePreviewPositions.Clear();
        if (shape == CustomRangePreviewShape.Square)
        {
            int edgeSegmentCount = GetCustomRangeSquareEdgeSegmentCount(radius);
            for (int edge = 0; edge < 4; edge++)
            {
                Vector3 from = GetCustomRangeSquareCorner(center, radius, edge);
                Vector3 to = GetCustomRangeSquareCorner(center, radius, edge + 1);
                for (int segment = 0; segment < edgeSegmentCount; segment++)
                {
                    CustomRangePreviewPositions.Add(Vector3.Lerp(from, to, segment / (float)edgeSegmentCount));
                }
            }
        }
        else
        {
            for (int index = 0; index < CustomPreviewSegmentCount; index++)
            {
                float angle = index / (float)CustomPreviewSegmentCount * Mathf.PI * 2f;
                CustomRangePreviewPositions.Add(
                    center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius));
            }
        }

        if (CustomRangePreviewPositions.Count > 0)
        {
            CustomRangePreviewPositions.Add(CustomRangePreviewPositions[0]);
        }
    }

    private static int GetCustomRangeSquareEdgeSegmentCount(float radius)
    {
        return Mathf.Clamp(
            Mathf.CeilToInt(radius * 2f / CustomPreviewTargetSquareSegmentLength),
            1,
            CustomPreviewMaxSquareEdgeSegmentCount);
    }

    private static Vector3 GetCustomRangeSquareCorner(Vector3 center, float radius, int corner)
    {
        return (corner % 4) switch
        {
            0 => center + new Vector3(-radius, 0f, -radius),
            1 => center + new Vector3(-radius, 0f, radius),
            2 => center + new Vector3(radius, 0f, radius),
            _ => center + new Vector3(radius, 0f, -radius)
        };
    }

    private static void InvalidateCustomRangePreviewGeometry()
    {
        CustomRangePreviewGeometryValid = false;
        CustomRangePreviewNextRefreshTime = 0f;
        CustomRangeSurfaceHeightmaps.Clear();
        CustomRangePreviewPositions.Clear();
    }

    private static void UpdateCustomGridPreview(IReadOnlyList<TerrainOp> terrainOps, Color color)
    {
        MeshRenderer? renderer = EnsureCustomGridPreview();
        if (renderer == null || CustomGridPreviewMesh == null || CustomGridPreviewObject == null)
        {
            return;
        }

        if (!ShouldRebuildCustomGridPreview(terrainOps, color))
        {
            if (CustomGridPreviewMesh.vertexCount > 0)
            {
                CustomGridPreviewObject.SetActive(true);
            }

            return;
        }

        CustomGridPreviewVertices.Clear();
        CustomGridPreviewIndices.Clear();
        CustomGridPreviewColors.Clear();
        CustomGridPreviewHeightmaps.Clear();

        Color markerColor = color;
        markerColor.a = Mathf.Clamp(markerColor.a <= 0.001f ? 0.28f : markerColor.a * 0.45f, 0.16f, 0.5f);

        foreach (TerrainOp terrainOp in terrainOps)
        {
            if (terrainOp == null ||
                !TryResolveRepresentativeOperation(
                    terrainOp,
                    out Vector3 center,
                    out float radius,
                    out CustomRangePreviewShape shape,
                    out bool usePaintGrid,
                    out bool includeBoundary))
            {
                continue;
            }

            AddCustomGridPreviewOperation(center, radius, shape, usePaintGrid, includeBoundary, markerColor);

            if (CustomGridPreviewVertices.Count / 4 >= CustomGridPreviewMaxMarkers)
            {
                break;
            }
        }

        CustomGridPreviewMesh.Clear();
        if (CustomGridPreviewVertices.Count == 0)
        {
            CustomGridPreviewObject.SetActive(false);
            return;
        }

        CustomGridPreviewMesh.SetVertices(CustomGridPreviewVertices);
        CustomGridPreviewMesh.SetColors(CustomGridPreviewColors);
        CustomGridPreviewMesh.SetIndices(CustomGridPreviewIndices, MeshTopology.Triangles, 0);
        CustomGridPreviewMesh.RecalculateBounds();
        CustomGridPreviewObject.SetActive(true);
    }

    private static bool ShouldRebuildCustomGridPreview(IReadOnlyList<TerrainOp> terrainOps, Color color)
    {
        int signature = BuildCustomGridPreviewSignature(terrainOps, color);
        if (CustomGridPreviewSignatureValid && signature == CustomGridPreviewSignature)
        {
            return false;
        }

        CustomGridPreviewSignature = signature;
        CustomGridPreviewSignatureValid = true;
        return true;
    }

    private static int BuildCustomGridPreviewSignature(IReadOnlyList<TerrainOp> terrainOps, Color color)
    {
        HashCode hash = new();
        hash.Add(Mathf.RoundToInt(color.r * 255f));
        hash.Add(Mathf.RoundToInt(color.g * 255f));
        hash.Add(Mathf.RoundToInt(color.b * 255f));
        hash.Add(Mathf.RoundToInt(color.a * 255f));

        foreach (TerrainOp terrainOp in terrainOps)
        {
            if (terrainOp == null ||
                !TryResolveRepresentativeOperation(
                    terrainOp,
                    out Vector3 center,
                    out float radius,
                    out CustomRangePreviewShape shape,
                    out bool usePaintGrid,
                    out bool includeBoundary))
            {
                continue;
            }

            hash.Add(Mathf.RoundToInt(radius / CustomGridPreviewRadiusEpsilon));
            hash.Add(shape);
            hash.Add(usePaintGrid);
            hash.Add(includeBoundary);
            AddCustomGridPreviewOperationSignature(center, radius, usePaintGrid, ref hash);
        }

        return hash.ToHashCode();
    }

    private static void AddCustomGridPreviewOperationSignature(Vector3 center, float radius, bool usePaintGrid, ref HashCode hash)
    {
        CustomGridPreviewHeightmaps.Clear();
        Heightmap.FindHeightmap(center, radius + 1f, CustomGridPreviewHeightmaps);
        hash.Add(CustomGridPreviewHeightmaps.Count);
        foreach (Heightmap heightmap in CustomGridPreviewHeightmaps)
        {
            if (heightmap == null)
            {
                hash.Add(0);
                continue;
            }

            hash.Add(heightmap.GetInstanceID());
            hash.Add(Mathf.RoundToInt(heightmap.m_scale * 1000f));
            GetGridPreviewCenterVertex(heightmap, center, usePaintGrid, out int x, out int y);
            hash.Add(x);
            hash.Add(y);
        }
    }

    private static void GetGridPreviewCenterVertex(Heightmap heightmap, Vector3 center, bool usePaintGrid, out int x, out int y)
    {
        if (usePaintGrid)
        {
            center.x -= 0.5f;
            center.z -= 0.5f;
            heightmap.WorldToVertexMask(center, out x, out y);
        }
        else
        {
            heightmap.WorldToVertex(center, out x, out y);
        }
    }

    private static void InvalidateCustomGridPreview()
    {
        CustomGridPreviewSignatureValid = false;
    }

    private static void CaptureLastGridPreviewState(GameObject ghost, IReadOnlyList<TerrainOp> terrainOps, TerrainToolRule rule)
    {
        if (ghost == null ||
            rule == null ||
            Player.m_localPlayer == null ||
            ActivePlacements.ContainsKey(Player.m_localPlayer))
        {
            return;
        }

        List<GridPreviewOperationState> operations = [];
        Transform root = ghost.transform;
        foreach (TerrainOp terrainOp in terrainOps)
        {
            if (terrainOp == null ||
                !TryResolveRepresentativeOperation(
                    terrainOp,
                    out _,
                    out _,
                    out _,
                    out _,
                    out _))
            {
                continue;
            }

            operations.Add(new GridPreviewOperationState(
                GetRelativeTransformPath(terrainOp.transform, root),
                terrainOp.transform.position));
        }

        LastGridPreviewState = operations.Count > 0
            ? new GridPreviewState(rule.Id, operations)
            : null;
    }

    private static ActiveGridPlacementState? CreateActiveGridPlacementState(TerrainToolRule rule)
    {
        if (rule == null ||
            GetCurrentPreviewMode() != GroundworkPlugin.TerrainToolRangePreviewMode.Grid ||
            LastGridPreviewState == null ||
            !string.Equals(LastGridPreviewState.RuleId, rule.Id, StringComparison.Ordinal) ||
            LastGridPreviewState.Operations.Count == 0)
        {
            return null;
        }

        return new ActiveGridPlacementState(LastGridPreviewState);
    }

    private static void ApplyCapturedGridPreviewPosition(ActiveGridPlacementState? state, TerrainOp terrainOp)
    {
        if (state == null ||
            terrainOp == null ||
            !TryResolveRepresentativeOperation(
                terrainOp,
                out _,
                out _,
                out _,
                out _,
                out _))
        {
            return;
        }

        Transform root = ResolveTerrainOpRoot(terrainOp);
        string path = GetRelativeTransformPath(terrainOp.transform, root);
        if (state.TryConsume(path, out Vector3 previewPosition))
        {
            terrainOp.transform.position = previewPosition;
        }
    }

    private static Transform ResolveTerrainOpRoot(TerrainOp terrainOp)
    {
        Piece? piece = terrainOp.GetComponentInParent<Piece>();
        return piece != null ? piece.transform : terrainOp.transform.root;
    }

    private static string GetRelativeTransformPath(Transform transform, Transform root)
    {
        if (transform == null || root == null || transform == root)
        {
            return string.Empty;
        }

        List<string> segments = [];
        Transform? current = transform;
        while (current != null && current != root)
        {
            segments.Add(current.GetSiblingIndex().ToString(CultureInfo.InvariantCulture) + ":" + current.name);
            current = current.parent;
        }

        segments.Reverse();
        return string.Join("/", segments);
    }

    private static void AddCustomGridPreviewOperation(
        Vector3 center,
        float radius,
        CustomRangePreviewShape shape,
        bool usePaintGrid,
        bool includeBoundary,
        Color color)
    {
        if (radius <= 0.001f || CustomGridPreviewVertices.Count / 4 >= CustomGridPreviewMaxMarkers)
        {
            return;
        }

        CustomGridPreviewHeightmaps.Clear();
        Heightmap.FindHeightmap(center, radius + 1f, CustomGridPreviewHeightmaps);
        foreach (Heightmap heightmap in CustomGridPreviewHeightmaps)
        {
            if (heightmap == null)
            {
                continue;
            }

            GetGridPreviewCenterVertex(heightmap, center, usePaintGrid, out int centerX, out int centerY);
            AddCustomGridPreviewHeightmapMarkers(heightmap, centerX, centerY, radius,
                usePaintGrid ? CustomRangePreviewShape.Circle : shape, includeBoundary, color);

            if (CustomGridPreviewVertices.Count / 4 >= CustomGridPreviewMaxMarkers)
            {
                break;
            }
        }
    }

    private static void AddCustomGridPreviewHeightmapMarkers(
        Heightmap heightmap,
        int centerX,
        int centerY,
        float radius,
        CustomRangePreviewShape shape,
        bool includeBoundary,
        Color color)
    {
        float vertexRadius = radius / Mathf.Max(0.001f, heightmap.m_scale);
        int width = heightmap.m_width + 1;
        GetClampedGridPreviewIndexRange(centerX, vertexRadius, width, out int minX, out int maxX);
        GetClampedGridPreviewIndexRange(centerY, vertexRadius, width, out int minY, out int maxY);
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                if (!IsAffectedGridPoint(centerX, centerY, x, y, vertexRadius, shape, includeBoundary))
                {
                    continue;
                }

                AddCustomGridPreviewMarker(heightmap, x, y, color);
                if (CustomGridPreviewVertices.Count / 4 >= CustomGridPreviewMaxMarkers)
                {
                    break;
                }
            }

            if (CustomGridPreviewVertices.Count / 4 >= CustomGridPreviewMaxMarkers)
            {
                break;
            }
        }
    }

    private static void GetClampedGridPreviewIndexRange(
        int centerIndex,
        float vertexRadius,
        int width,
        out int minIndex,
        out int maxIndex)
    {
        if (width <= 0 || float.IsNaN(vertexRadius))
        {
            minIndex = 0;
            maxIndex = -1;
            return;
        }

        double indexRadius = Math.Ceiling(Math.Max(0d, vertexRadius));
        double lower = centerIndex - indexRadius;
        double upper = centerIndex + indexRadius;
        minIndex = lower <= 0d ? 0 : lower >= width ? width : (int)lower;
        maxIndex = upper < 0d ? -1 : upper >= width - 1d ? width - 1 : (int)upper;
    }

    private static void AddCustomGridPreviewMarker(Heightmap heightmap, int x, int y, Color color)
    {
        Vector3 center = heightmap.transform.TransformPoint(GameAccess.CalcVertex(heightmap, x, y)) +
                         Vector3.up * CustomPreviewYOffset;
        int vertexStart = CustomGridPreviewVertices.Count;
        float halfSize = CustomGridPreviewMarkerSize * 0.5f;
        CustomGridPreviewVertices.Add(center + new Vector3(-halfSize, 0f, -halfSize));
        CustomGridPreviewVertices.Add(center + new Vector3(-halfSize, 0f, halfSize));
        CustomGridPreviewVertices.Add(center + new Vector3(halfSize, 0f, halfSize));
        CustomGridPreviewVertices.Add(center + new Vector3(halfSize, 0f, -halfSize));
        CustomGridPreviewColors.Add(color);
        CustomGridPreviewColors.Add(color);
        CustomGridPreviewColors.Add(color);
        CustomGridPreviewColors.Add(color);
        CustomGridPreviewIndices.Add(vertexStart);
        CustomGridPreviewIndices.Add(vertexStart + 1);
        CustomGridPreviewIndices.Add(vertexStart + 2);
        CustomGridPreviewIndices.Add(vertexStart);
        CustomGridPreviewIndices.Add(vertexStart + 2);
        CustomGridPreviewIndices.Add(vertexStart + 3);
    }

    private static CustomRangePreviewShape ResolveCustomRangePreviewShape(IReadOnlyList<TerrainOp> terrainOps)
    {
        foreach (TerrainOp terrainOp in terrainOps)
        {
            if (terrainOp != null &&
                TryResolveRepresentativeOperation(
                    terrainOp,
                    out _,
                    out _,
                    out CustomRangePreviewShape shape,
                    out _,
                    out _))
            {
                return shape;
            }
        }

        return CustomRangePreviewShape.Circle;
    }

    private static bool IsRepresentativeRadius(float radius, float representativeRange)
    {
        return radius > 0.001f && Mathf.Abs(radius - representativeRange) <= 0.001f;
    }

    private enum CustomRangePreviewShape
    {
        Circle,
        Square
    }

    private static Vector3 ResolveRangePreviewWorldPoint(GameObject ghost, IReadOnlyList<TerrainOp> terrainOps)
    {
        if (TryResolveSnappedRangePreviewWorldPoint(terrainOps, 0f, out Vector3 snappedWorldPoint))
        {
            return snappedWorldPoint;
        }

        foreach (TerrainOp terrainOp in terrainOps)
        {
            if (terrainOp != null)
            {
                return terrainOp.transform.position;
            }
        }

        return ghost != null
            ? ghost.transform.position
            : Vector3.zero;
    }

    private static bool TryResolveSnappedRangePreviewWorldPoint(IReadOnlyList<TerrainOp> terrainOps, float yOffset, out Vector3 worldPoint)
    {
        foreach (TerrainOp terrainOp in terrainOps)
        {
            if (terrainOp == null ||
                !TryResolveRepresentativeOperation(
                    terrainOp,
                    out Vector3 center,
                    out float radius,
                    out CustomRangePreviewShape shape,
                    out bool usePaintGrid,
                    out bool includeBoundary))
            {
                continue;
            }

            if (TrySnapRangePreviewCenter(center, radius, shape, usePaintGrid, includeBoundary, yOffset, out worldPoint))
            {
                return true;
            }
        }

        worldPoint = default;
        return false;
    }

    private static bool TryResolveRepresentativeOperation(
        TerrainOp terrainOp,
        out Vector3 center,
        out float radius,
        out CustomRangePreviewShape shape,
        out bool usePaintGrid,
        out bool includeBoundary)
    {
        TerrainOp.Settings settings = terrainOp.m_settings;
        Vector3 position = terrainOp.transform.position;
        float representativeRange = DetectRepresentativeRange(settings);

        if (representativeRange <= 0.001f)
        {
            center = default;
            radius = 0f;
            shape = CustomRangePreviewShape.Circle;
            usePaintGrid = false;
            includeBoundary = true;
            return false;
        }

        if (settings.m_level && IsRepresentativeRadius(settings.m_levelRadius, representativeRange))
        {
            center = position + Vector3.up * settings.m_levelOffset;
            radius = settings.m_levelRadius;
            shape = settings.m_square ? CustomRangePreviewShape.Square : CustomRangePreviewShape.Circle;
            usePaintGrid = false;
            includeBoundary = true;
            return true;
        }

        if (settings.m_raise && IsRepresentativeRadius(settings.m_raiseRadius, representativeRange))
        {
            center = position;
            radius = settings.m_raiseRadius;
            shape = settings.m_square ? CustomRangePreviewShape.Square : CustomRangePreviewShape.Circle;
            usePaintGrid = false;
            includeBoundary = settings.m_square;
            return true;
        }

        if (settings.m_paintCleared && settings.m_paintRadius > 0.001f)
        {
            center = position;
            radius = settings.m_paintRadius;
            shape = CustomRangePreviewShape.Circle;
            usePaintGrid = true;
            includeBoundary = false;
            return true;
        }

        if (settings.m_smooth && IsRepresentativeRadius(settings.m_smoothRadius, representativeRange))
        {
            center = position + Vector3.up * settings.m_levelOffset;
            radius = settings.m_smoothRadius;
            shape = settings.m_square ? CustomRangePreviewShape.Square : CustomRangePreviewShape.Circle;
            usePaintGrid = false;
            includeBoundary = false;
            return true;
        }

        center = default;
        radius = 0f;
        shape = CustomRangePreviewShape.Circle;
        usePaintGrid = false;
        includeBoundary = true;
        return false;
    }

    private static bool TrySnapRangePreviewCenter(
        Vector3 center,
        float radius,
        CustomRangePreviewShape shape,
        bool usePaintGrid,
        bool includeBoundary,
        float yOffset,
        out Vector3 worldPoint)
    {
        CustomRangePreviewHeightmaps.Clear();
        Heightmap.FindHeightmap(center, radius + 1f, CustomRangePreviewHeightmaps);

        bool found = false;
        int remainingTraversalBudget = CustomGridPreviewMaxMarkers;
        Vector3 min = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        Vector3 max = new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        foreach (Heightmap heightmap in CustomRangePreviewHeightmaps)
        {
            if (heightmap == null)
            {
                continue;
            }

            GetGridPreviewCenterVertex(heightmap, center, usePaintGrid, out int centerX, out int centerY);
            found |= AccumulateAffectedGridPreviewBounds(
                heightmap,
                centerX,
                centerY,
                radius,
                usePaintGrid ? CustomRangePreviewShape.Circle : shape,
                includeBoundary,
                yOffset,
                ref remainingTraversalBudget,
                out bool limitExceeded,
                ref min,
                ref max);
            if (limitExceeded)
            {
                WarnOnce(
                    "grid_preview_bounds_limit",
                    $"Terrain grid preview bounds exceeded the {CustomGridPreviewMaxMarkers}-point safety limit. " +
                    "The preview center is using the operation center fallback.");
                worldPoint = center + Vector3.up * yOffset;
                if (Heightmap.GetHeight(center, out float centerHeight))
                {
                    worldPoint.y = centerHeight + yOffset;
                }

                return true;
            }
        }

        worldPoint = found ? (min + max) * 0.5f : default;
        return found;
    }

    private static bool AccumulateAffectedGridPreviewBounds(
        Heightmap heightmap,
        int centerX,
        int centerY,
        float radius,
        CustomRangePreviewShape shape,
        bool includeBoundary,
        float yOffset,
        ref int remainingTraversalBudget,
        out bool limitExceeded,
        ref Vector3 min,
        ref Vector3 max)
    {
        limitExceeded = false;
        float vertexRadius = radius / Mathf.Max(0.001f, heightmap.m_scale);
        int width = heightmap.m_width + 1;
        GetClampedGridPreviewIndexRange(centerX, vertexRadius, width, out int minX, out int maxX);
        GetClampedGridPreviewIndexRange(centerY, vertexRadius, width, out int minY, out int maxY);
        bool found = false;
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                if (remainingTraversalBudget <= 0)
                {
                    limitExceeded = true;
                    return found;
                }

                remainingTraversalBudget--;
                if (!IsAffectedGridPoint(centerX, centerY, x, y, vertexRadius, shape, includeBoundary))
                {
                    continue;
                }

                Vector3 worldPoint = heightmap.transform.TransformPoint(GameAccess.CalcVertex(heightmap, x, y)) + Vector3.up * yOffset;
                min = Vector3.Min(min, worldPoint);
                max = Vector3.Max(max, worldPoint);
                found = true;
            }
        }

        return found;
    }

    private static bool IsAffectedGridPoint(
        int centerX,
        int centerY,
        int x,
        int y,
        float vertexRadius,
        CustomRangePreviewShape shape,
        bool includeBoundary)
    {
        if (shape == CustomRangePreviewShape.Square)
        {
            return true;
        }

        float deltaX = x - centerX;
        float deltaY = y - centerY;
        float distance = Mathf.Sqrt(deltaX * deltaX + deltaY * deltaY);
        return includeBoundary ? distance <= vertexRadius : distance < vertexRadius;
    }

    private static Color SamplePreviewRingColor(GameObject ghost)
    {
        foreach (Transform ghostOnlyTransform in EnumerateGhostOnlyTransforms(ghost))
        {
            foreach (Renderer renderer in ghostOnlyTransform.GetComponentsInChildren<Renderer>(includeInactive: true))
            {
                if (renderer != null && TrySampleRendererColor(renderer, out Color color))
                {
                    return NormalizePreviewColor(color);
                }
            }

            foreach (ParticleSystem particleSystem in ghostOnlyTransform.GetComponentsInChildren<ParticleSystem>(includeInactive: true))
            {
                if (particleSystem == null)
                {
                    continue;
                }

                Color color = particleSystem.main.startColor.color;
                if (HasVisibleColor(color))
                {
                    return NormalizePreviewColor(color);
                }
            }
        }

        return FallbackPreviewRingColor;
    }

    private static bool TrySampleRendererColor(Renderer renderer, out Color color)
    {
        MaterialPropertyBlock propertyBlock = new();
        renderer.GetPropertyBlock(propertyBlock);
        foreach (int propertyId in PreviewShader.Colors)
        {
            Color blockColor = propertyBlock.GetColor(propertyId);
            if (HasVisibleColor(blockColor))
            {
                color = blockColor;
                return true;
            }
        }

        foreach (Material material in renderer.sharedMaterials)
        {
            if (material == null)
            {
                continue;
            }

            foreach (int propertyId in PreviewShader.Colors)
            {
                if (!material.HasProperty(propertyId))
                {
                    continue;
                }

                Color materialColor = material.GetColor(propertyId);
                if (HasVisibleColor(materialColor))
                {
                    color = materialColor;
                    return true;
                }
            }

        }

        color = default;
        return false;
    }

    private static bool HasVisibleColor(Color color)
    {
        return color.a > 0.001f && Mathf.Max(color.r, color.g, color.b) > 0.001f;
    }

    private static Color NormalizePreviewColor(Color color)
    {
        if (!HasVisibleColor(color))
        {
            return FallbackPreviewRingColor;
        }

        color.a = Mathf.Clamp(color.a, 0.2f, 1f);
        return color;
    }

    private static IEnumerable<Transform> EnumerateGhostOnlyTransforms(GameObject ghost)
    {
        if (ghost == null)
        {
            yield break;
        }

        foreach (Transform transform in ghost.GetComponentsInChildren<Transform>(includeInactive: true))
        {
            if (transform != null && transform.name.Equals("_GhostOnly", StringComparison.OrdinalIgnoreCase))
            {
                yield return transform;
            }
        }
    }

    private static void HideVanillaPreviewVisuals(GameObject ghost)
    {
        HiddenPreviewVisuals.Clear();
        foreach (Transform ghostOnlyTransform in EnumerateGhostOnlyTransforms(ghost))
        {
            foreach (Renderer renderer in ghostOnlyTransform.GetComponentsInChildren<Renderer>(includeInactive: true))
            {
                if (renderer == null)
                {
                    continue;
                }

                HiddenPreviewVisuals.Add(new PreviewVisualVisibilityState(renderer));
                renderer.enabled = false;
            }
        }
    }

    private static void ClearCustomRangePreview()
    {
        RestoreHiddenPreviewVisuals();
        CustomRangePreviewGhost = null;
        LastGridPreviewState = null;
        InvalidateCustomRangePreviewGeometry();
        InvalidateCustomGridPreview();
        if (CustomRangePreviewObject != null)
        {
            CustomRangePreviewObject.SetActive(false);
        }

        if (CustomGridPreviewObject != null)
        {
            CustomGridPreviewObject.SetActive(false);
        }
    }

    private static void RestoreHiddenPreviewVisuals()
    {
        foreach (PreviewVisualVisibilityState visualState in HiddenPreviewVisuals)
        {
            visualState.Restore();
        }

        HiddenPreviewVisuals.Clear();
    }

    private static void KeepVanillaPreviewVisualsHidden()
    {
        foreach (PreviewVisualVisibilityState visualState in HiddenPreviewVisuals)
        {
            visualState.Hide();
        }
    }

    // HUD labels and formatting.
    internal static void UpdateAimHeightHud(Hud hud)
    {
        Player? player = Player.m_localPlayer;
        if (!GroundworkToolsDomain.TerrainHeightHintEnabled || player == null ||
            !player.InPlaceMode() || player.IsDead() || !hud.IsVisible() ||
            hud.m_buildHud == null || !hud.m_buildHud.activeInHierarchy ||
            !CanHandlePreviewToggleInput() ||
            !TryGetSelectedRule(player, out TerrainToolRule rule) || !rule.RangeEnabled ||
            !AimHeightHintPiecePrefabNames.Contains(rule.PiecePrefabName) ||
            !ShouldKeepPavedRoadSmoothHeight(rule))
        {
            HideAimHeightLabel();
            return;
        }

        TextMeshProUGUI? label = EnsureAimHeightLabel(hud);
        if (label == null)
        {
            HideAimHeightLabel();
            return;
        }

        string text = GroundworkLocalization.Text("groundwork_terrain_aim_height_hint", AimHeightHint);
        if (label.text != text)
        {
            Localization.instance?.RemoveTextFromCache(label);
            label.text = text;
        }

        label.gameObject.SetActive(true);
    }

    private static TextMeshProUGUI? EnsureAimHeightLabel(Hud hud)
    {
        TMP_Text source = hud.m_pieceDescription;
        if (source == null)
        {
            return null;
        }

        // BuildHud spans the screen. Its direct child containing the description is the actual panel.
        Transform panel = source.transform;
        while (panel.parent != null && panel.parent != hud.m_buildHud.transform)
        {
            panel = panel.parent;
        }

        if (panel.parent != hud.m_buildHud.transform || panel is not RectTransform)
        {
            return null;
        }

        if (AimHeightLabelText != null && AimHeightLabelText.transform.parent == panel)
        {
            return AimHeightLabelText;
        }

        if (AimHeightLabelText != null)
        {
            UnityEngine.Object.Destroy(AimHeightLabelText.gameObject);
        }

        GameObject labelObject = new("Groundwork_TerrainHeightHint", typeof(RectTransform));
        // Assign the source font before first activation so TMP does not try its removed
        // LiberationSans fallback while AddComponent initializes the label.
        labelObject.SetActive(false);
        labelObject.layer = panel.gameObject.layer;
        RectTransform rect = (RectTransform)labelObject.transform;
        rect.SetParent(panel, false);
        // Anchor to the build panel, not screen pixels, so UI scaling and panel moves stay aligned.
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0f, 0f);
        rect.anchoredPosition = new Vector2(0f, 8f);
        rect.sizeDelta = new Vector2(0f, 44f);
        labelObject.AddComponent<LayoutElement>().ignoreLayout = true;

        AimHeightLabelText = labelObject.AddComponent<TextMeshProUGUI>();
        AimHeightLabelText.font = source.font;
        AimHeightLabelText.fontSharedMaterial = source.fontSharedMaterial;
        AimHeightLabelText.fontSize = 12f;
        AimHeightLabelText.alignment = TextAlignmentOptions.BottomLeft;
        AimHeightLabelText.color = new Color(1f, 0.95f, 0.78f, 0.96f);
        AimHeightLabelText.richText = false;
        AimHeightLabelText.textWrappingMode = TextWrappingModes.NoWrap;
        AimHeightLabelText.overflowMode = TextOverflowModes.Overflow;
        AimHeightLabelText.raycastTarget = false;
        Shadow shadow = labelObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
        shadow.effectDistance = new Vector2(1.25f, -1.25f);
        return AimHeightLabelText;
    }

    private static void HideAimHeightLabel()
    {
        if (AimHeightLabelText != null)
        {
            AimHeightLabelText.gameObject.SetActive(false);
        }
    }

    private static void UpdateRangeLabel(GameObject ghost, IReadOnlyList<TerrainOp> terrainOps, float range, Vector3? gridPreviewCenter)
    {
        if (!GroundworkToolsDomain.ToolHudEnabled)
        {
            HideRangeLabel();
            return;
        }

        TextMeshProUGUI? label = EnsureRangeLabel();
        Camera mainCamera = Utils.GetMainCamera();
        if (label == null || mainCamera == null)
        {
            HideRangeLabel();
            return;
        }

        // Share this update's grid traversal with the outline, without caching
        // terrain heights across frames or changing the click-time snapshot.
        Vector3 worldPoint = gridPreviewCenter.HasValue
            ? gridPreviewCenter.Value + Vector3.up * 0.08f
            : ResolveRangeLabelWorldPoint(ghost, terrainOps);
        Vector3 screenPoint = mainCamera.WorldToScreenPointScaled(worldPoint);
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

        label.text = GroundworkLocalization.Format("groundwork_terrain_range_label", "r: {0}m", FormatRange(range));
        label.rectTransform.position = screenPoint;
    }

    private static Vector3 ResolveRangeLabelWorldPoint(GameObject ghost, IReadOnlyList<TerrainOp> terrainOps)
    {
        if (IsGridRangePreviewEnabled() &&
            TryResolveSnappedRangePreviewWorldPoint(terrainOps, 0.08f, out Vector3 snappedWorldPoint))
        {
            return snappedWorldPoint;
        }

        foreach (TerrainOp terrainOp in terrainOps)
        {
            if (terrainOp != null)
            {
                return terrainOp.transform.position + Vector3.up * 0.08f;
            }
        }

        return ghost != null
            ? ghost.transform.position + Vector3.up * 0.08f
            : Vector3.zero;
    }

    private static TextMeshProUGUI? EnsureRangeLabel()
    {
        if (RangeLabelText != null && RangeLabelObject != null)
        {
            return RangeLabelText;
        }

        if (Hud.instance == null || Hud.instance.m_rootObject == null)
        {
            return null;
        }

        RangeLabelObject = new GameObject("Groundwork_TerrainToolRangeLabel");
        // Keep the object inactive until its font is assigned; Valheim no longer ships
        // TMP's LiberationSans fallback and logs a warning if OnEnable runs first.
        RangeLabelObject.SetActive(false);
        RangeLabelObject.transform.SetParent(Hud.instance.m_rootObject.transform, false);

        RectTransform rectTransform = RangeLabelObject.AddComponent<RectTransform>();
        rectTransform.anchorMin = new Vector2(0f, 0f);
        rectTransform.anchorMax = new Vector2(0f, 0f);
        rectTransform.pivot = new Vector2(0.5f, 0.5f);
        rectTransform.sizeDelta = new Vector2(100f, 26f);

        RangeLabelText = RangeLabelObject.AddComponent<TextMeshProUGUI>();
        TMP_Text? sourceText = Hud.instance.m_hoverName != null
            ? Hud.instance.m_hoverName
            : Hud.instance.m_pieceDescription;
        if (sourceText != null)
        {
            RangeLabelText.font = sourceText.font;
            RangeLabelText.fontSharedMaterial = sourceText.fontSharedMaterial;
        }

        RangeLabelText.alignment = TextAlignmentOptions.Center;
        RangeLabelText.color = new Color(1f, 0.95f, 0.78f, 0.96f);
        RangeLabelText.fontSize = 18f;
        RangeLabelText.richText = false;
        RangeLabelText.textWrappingMode = TextWrappingModes.NoWrap;
        RangeLabelText.raycastTarget = false;

        Shadow shadow = RangeLabelObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
        shadow.effectDistance = new Vector2(1.25f, -1.25f);

        return RangeLabelText;
    }

    private static void ClearRangePreview()
    {
        ResetScaledPlacementGhost();
        ClearCachedTerrainOps();
        ClearCustomRangePreview();
        HideRangeLabel();
    }

    private static void HideRangeLabel()
    {
        if (RangeLabelObject != null)
        {
            RangeLabelObject.SetActive(false);
        }
    }

    private static bool IsPlacementButtonDown()
    {
        return ZInput.GetButtonDown("Attack") || ZInput.GetButtonDown("JoyPlace");
    }

    // Cost and durability scaling.
    private static float GetScaledPlaceDurability(Player player, ItemDrop.ItemData tool, TerrainToolRule rule, float range)
    {
        if (tool?.m_shared == null)
        {
            return 0f;
        }

        float durability = tool.m_shared.m_useDurabilityDrain;
        if (tool.m_shared.m_placementDurabilitySkill != Skills.SkillType.None)
        {
            float skillFactor = player.GetSkillFactor(tool.m_shared.m_placementDurabilitySkill);
            durability -= durability * tool.m_shared.m_placementDurabilityMax * skillFactor;
        }

        return durability * rule.GetDurabilityMultiplier(range);
    }

    private static bool SuppressCameraZoomThisFrame { get; set; }

    private static bool IsRangeModifierHeld()
    {
        return GroundworkToolsDomain.ToolWheelModifierHotkey.IsKeyHeld();
    }

    private static string FormatRangeModifierShortcut()
    {
        return FormatShortcut(GroundworkToolsDomain.ToolWheelModifierHotkey);
    }

    private static string FormatPreviewToggleHint()
    {
        string shortcut = FormatShortcut(GroundworkToolsDomain.TerrainToolPreviewToggleHotkey);
        return shortcut.Length == 0
            ? GroundworkLocalization.Text("groundwork_terrain_preview_toggle_unbound", "Preview toggle hotkey is unbound")
            : GroundworkLocalization.Format("groundwork_terrain_preview_toggle_hint", "{0}: Toggle Preview", shortcut);
    }

    private static string FormatRange(float range)
    {
        return range.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string FormatShortcut(KeyboardShortcut shortcut)
    {
        if (shortcut.MainKey == KeyCode.None)
        {
            return "";
        }

        List<string> parts = shortcut.Modifiers.Select(modifier => modifier.ToString()).ToList();
        parts.Add(shortcut.MainKey.ToString());
        return string.Join(" + ", parts);
    }

    internal static void ClearCameraZoomSuppression()
    {
        SuppressCameraZoomThisFrame = false;
    }

    private static void CleanupExpiredPendingCosts()
    {
        if (PendingPlacementCosts.Count == 0)
        {
            return;
        }

        int currentFrame = Time.frameCount;
        foreach (Player player in PendingPlacementCosts.Keys.ToList())
        {
            if (!PendingPlacementCosts[player].IsValidForFrame(currentFrame))
            {
                PendingPlacementCosts.Remove(player);
            }
        }
    }

    private static bool TryGetCurrentPendingPlacementCost(
        Player player,
        [NotNullWhen(true)] out PendingPlacementCost? pendingCost)
    {
        if (!PendingPlacementCosts.TryGetValue(player, out pendingCost))
        {
            return false;
        }

        if (pendingCost.IsCurrentFrame)
        {
            return true;
        }

        PendingPlacementCosts.Remove(player);
        pendingCost = null;
        return false;
    }

    private static void RemoveCompletedPendingPlacementCost(Player player, PendingPlacementCost pendingCost)
    {
        if (pendingCost.IsComplete &&
            PendingPlacementCosts.TryGetValue(player, out PendingPlacementCost current) &&
            ReferenceEquals(current, pendingCost))
        {
            PendingPlacementCosts.Remove(player);
        }
    }

    private static void WarnOnce(string key, string message)
    {
        if (ReportedWarnings.Add($"terrain_tool:{key}"))
        {
            GroundworkPlugin.ModLogger.LogWarning(message);
        }
    }

    internal sealed class TerrainOpSettingsState
    {
        private readonly TerrainOp.Settings _settings;

        private TerrainOpSettingsState(TerrainOp.Settings settings)
        {
            _settings = settings;
            Smooth = settings.m_smooth;
            LevelRadius = settings.m_levelRadius;
            RaiseRadius = settings.m_raiseRadius;
            SmoothRadius = settings.m_smoothRadius;
            PaintRadius = settings.m_paintRadius;
        }

        private bool Smooth { get; }

        private float LevelRadius { get; }

        private float RaiseRadius { get; }

        private float SmoothRadius { get; }

        private float PaintRadius { get; }

        internal static TerrainOpSettingsState Capture(TerrainOp.Settings settings)
        {
            return new TerrainOpSettingsState(settings);
        }

        internal void Restore(TerrainOp.Settings settings)
        {
            settings.m_smooth = Smooth;
            settings.m_levelRadius = LevelRadius;
            settings.m_raiseRadius = RaiseRadius;
            settings.m_smoothRadius = SmoothRadius;
            settings.m_paintRadius = PaintRadius;
        }

        internal void Restore()
        {
            Restore(_settings);
        }
    }

    private sealed class ObjectDbState
    {
        internal Dictionary<Piece, Piece.Requirement[]> OriginalCosts { get; } = new();
    }

    private sealed class PreviewTransformScaleState
    {
        private readonly Transform _transform;
        private readonly Vector3 _baseLocalScale;

        internal PreviewTransformScaleState(Transform transform)
        {
            _transform = transform;
            _baseLocalScale = transform.localScale;
        }

        internal void Apply(float scale)
        {
            if (_transform == null)
            {
                return;
            }

            _transform.localScale = _baseLocalScale * scale;
        }

        internal void Restore()
        {
            if (_transform != null)
            {
                _transform.localScale = _baseLocalScale;
            }
        }
    }

    private sealed class PreviewVisualVisibilityState
    {
        private readonly Renderer _renderer;
        private readonly bool _enabled;

        internal PreviewVisualVisibilityState(Renderer renderer)
        {
            _renderer = renderer;
            _enabled = renderer.enabled;
        }

        internal void Restore()
        {
            if (_renderer != null)
            {
                _renderer.enabled = _enabled;
            }
        }

        internal void Hide()
        {
            if (_renderer != null)
            {
                _renderer.enabled = false;
            }
        }
    }

    private sealed class PendingPlacementCost
    {
        private readonly ItemDrop.ItemData? _expectedTool;
        private readonly bool _expectsDurability;
        private bool _staminaConsumed;
        private bool _durabilityConsumed;

        internal PendingPlacementCost(
            TerrainToolRule rule,
            float range,
            int frame,
            ItemDrop.ItemData? expectedTool)
        {
            Rule = rule;
            Range = range;
            Frame = frame;
            _expectedTool = expectedTool;
            _expectsDurability = expectedTool?.m_shared?.m_useDurability == true;
        }

        internal TerrainToolRule Rule { get; }

        internal float Range { get; }

        private int Frame { get; }

        internal bool IsCurrentFrame => IsValidForFrame(Time.frameCount);

        internal bool IsComplete => _staminaConsumed && (!_expectsDurability || _durabilityConsumed);

        internal bool IsValidForFrame(int frame)
        {
            return frame - Frame <= 1;
        }

        internal bool TryConsumeStamina(out float multiplier)
        {
            if (_staminaConsumed)
            {
                multiplier = 1f;
                return false;
            }

            _staminaConsumed = true;
            multiplier = Rule.GetStaminaCostMultiplier(Range);
            return true;
        }

        internal bool TryConsumeDurability(ItemDrop.ItemData tool, out float multiplier)
        {
            if (!_expectsDurability ||
                _durabilityConsumed ||
                !ReferenceEquals(_expectedTool, tool))
            {
                multiplier = 1f;
                return false;
            }

            _durabilityConsumed = true;
            multiplier = Rule.GetDurabilityMultiplier(Range);
            return true;
        }
    }

    private struct ActivePlacementContext(
        TerrainToolRule rule,
        float range,
        ItemDrop.ItemData? expectedTool,
        ActiveGridPlacementState? gridPlacementState)
    {
        internal readonly TerrainToolRule Rule = rule;
        internal readonly float Range = range;
        internal readonly ItemDrop.ItemData? ExpectedTool = expectedTool;
        internal readonly ActiveGridPlacementState? GridPlacementState = gridPlacementState;
        internal Vector3 SoilCenter;
        internal float SoilRadius;
    }

    private sealed class GridPreviewState
    {
        internal GridPreviewState(string ruleId, IReadOnlyList<GridPreviewOperationState> operations)
        {
            RuleId = ruleId;
            Operations = operations.ToArray();
        }

        internal string RuleId { get; }

        internal IReadOnlyList<GridPreviewOperationState> Operations { get; }
    }

    private readonly struct GridPreviewOperationState(string path, Vector3 transformPosition)
    {
        internal readonly string Path = path;

        internal readonly Vector3 TransformPosition = transformPosition;
    }

    private sealed class ActiveGridPlacementState
    {
        private readonly IReadOnlyList<GridPreviewOperationState> _operations;
        private readonly bool[] _usedOperations;

        internal ActiveGridPlacementState(GridPreviewState previewState)
        {
            // GridPreviewState owns an immutable copy. Only consumption belongs to this click.
            _operations = previewState.Operations;
            _usedOperations = new bool[_operations.Count];
        }

        internal bool TryConsume(string path, out Vector3 transformPosition)
        {
            for (int index = 0; index < _operations.Count; index++)
            {
                if (!_usedOperations[index] &&
                    string.Equals(_operations[index].Path, path, StringComparison.Ordinal))
                {
                    _usedOperations[index] = true;
                    transformPosition = _operations[index].TransformPosition;
                    return true;
                }
            }

            int unusedIndex = -1;
            for (int index = 0; index < _operations.Count; index++)
            {
                if (_usedOperations[index])
                {
                    continue;
                }

                if (unusedIndex >= 0)
                {
                    transformPosition = default;
                    return false;
                }

                unusedIndex = index;
            }

            if (unusedIndex >= 0)
            {
                _usedOperations[unusedIndex] = true;
                transformPosition = _operations[unusedIndex].TransformPosition;
                return true;
            }

            transformPosition = default;
            return false;
        }
    }

    private sealed class TerrainToolRule
    {
        private TerrainToolRule(
            NormalizedTerrainToolConfig config,
            Piece piece,
            Piece.Requirement[] baseRequirements,
            float baseRange,
            float minRange,
            float maxRange,
            float defaultRange)
        {
            Id = $"{config.ToolPrefabName}:{config.PiecePrefabName}";
            ToolName = config.ToolPrefabName;
            ManagedSoil = config.RangeEnabled &&
                (ToolName.Equals("Hoe", StringComparison.OrdinalIgnoreCase) || ToolName.Equals("Cultivator", StringComparison.OrdinalIgnoreCase));
            PiecePrefabName = config.PiecePrefabName;
            Piece = piece;
            BaseRequirements = baseRequirements;
            if (config.UseAlternativeCost) Alternatives = new TerrainAlternativeCost(piece);
            RangeEnabled = config.RangeEnabled;
            BaseRange = baseRange;
            MinRange = configuredMin = minRange;
            MaxRange = configuredMax = maxRange;
            DefaultRange = defaultRange;
            // The build menu can query a newly equipped tool before its first placement frame.
            if (ManagedSoil) SetAreaRank(PathOfValheimanCompatSystem.ToolAreaRank());
            MaterialCostFactor = config.MaterialCostFactor;
            StaminaCostFactor = config.StaminaCostFactor;
            DurabilityFactor = config.DurabilityFactor;
        }

        internal string Id { get; }

        internal string PiecePrefabName { get; }

        internal Piece Piece { get; }

        internal Piece.Requirement[] BaseRequirements { get; }

        internal TerrainAlternativeCost? Alternatives { get; }

        internal bool RangeEnabled { get; }

        private float BaseRange { get; }

        internal string ToolName { get; }
        internal bool ManagedSoil { get; }
        private readonly float configuredMin, configuredMax;
        private int rank = 4;
        internal float MinRange { get; private set; }
        internal float MaxRange { get; private set; }
        internal bool AreaLocked => rank == 0 && configuredMin < configuredMax;
        internal bool PartialArea => rank is > 0 and < 4;

        internal bool SetAreaRank(int value)
        {
            if (rank == value) return false;
            rank = value;
            float start = Mathf.Clamp(BaseRange, configuredMin, configuredMax);
            MaxRange = Mathf.Lerp(start, configuredMax, rank / 4f);
            MinRange = rank == 0 ? start : configuredMin;
            return true;
        }

        internal float DefaultRange { get; }

        private float MaterialCostFactor { get; }

        private float StaminaCostFactor { get; }

        private float DurabilityFactor { get; }

        internal static TerrainToolRule Create(NormalizedTerrainToolConfig config, Piece piece, float detectedBaseRange, Piece.Requirement[] baseRequirements)
        {
            float baseRange = detectedBaseRange > 0.05f
                ? detectedBaseRange
                : config.DefaultRange > 0.05f
                    ? config.DefaultRange
                    : config.MinRange > 0.05f
                        ? config.MinRange
                        : 1f;
            float minRange = config.MinRange > 0.05f ? config.MinRange : baseRange;
            float maxRange = config.MaxRange > 0.05f ? config.MaxRange : Math.Max(minRange, baseRange);
            if (maxRange < minRange)
            {
                maxRange = minRange;
            }

            float defaultRange = config.DefaultRange > 0.05f ? config.DefaultRange : baseRange;
            defaultRange = Mathf.Clamp(defaultRange, minRange, maxRange);
            return new TerrainToolRule(config, piece, baseRequirements, baseRange, minRange, maxRange, defaultRange);
        }

        internal float GetMaterialCostMultiplier(float range)
        {
            return GetCostMultiplier(range, MaterialCostFactor);
        }

        internal float GetStaminaCostMultiplier(float range)
        {
            return GetCostMultiplier(range, StaminaCostFactor);
        }

        internal float GetDurabilityMultiplier(float range)
        {
            return GetCostMultiplier(range, DurabilityFactor);
        }

        internal float GetVisualRangeScale(float range)
        {
            return Mathf.Max(0.01f, Math.Max(0f, range) / Math.Max(0.01f, BaseRange));
        }

        private float GetCostMultiplier(float range, float factor)
        {
            if (!RangeEnabled || factor <= 0f)
            {
                return 1f;
            }

            float rangeRatio = Math.Max(0f, range) / Math.Max(0.01f, BaseRange);
            float areaRatio = rangeRatio * rangeRatio;
            float increase = Math.Max(0f, areaRatio - 1f);
            return 1f + increase * factor;
        }
    }
}

// Harmony patches.
[HarmonyPatch(typeof(Player), "SetPlaceMode")]
internal static class PlayerSetPlaceModeTerrainToolRangePatch
{
    private static void Postfix(Player __instance)
    {
        TerrainToolRangeSystem.ApplyToPlayerBuildPieces(__instance);
    }
}

[HarmonyPatch(typeof(TerrainOp), "Awake")]
internal static class TerrainOpAwakeTerrainToolRangePatch
{
    private static void Prefix(TerrainOp __instance, out TerrainToolRangeSystem.TerrainOpSettingsState? __state)
    {
        __state = TerrainToolRangeSystem.PrepareTerrainOp(__instance);
        ValheimCuisineCompat.CaptureRetill(__instance);
    }

    private static void Finalizer(TerrainOp __instance, TerrainToolRangeSystem.TerrainOpSettingsState? __state)
    {
        TerrainToolRangeSystem.RestoreTerrainOp(__instance, __state);
    }
}

[HarmonyPatch(typeof(Player), nameof(Player.HaveRequirements), typeof(Piece), typeof(Player.RequirementMode))]
internal static class PlayerHaveRequirementsTerrainToolRangePatch
{
    private static void Postfix(Player __instance, Piece piece, Player.RequirementMode mode, ref bool __result)
    {
        TerrainToolRangeSystem.CheckDynamicRequirements(__instance, piece, mode, ref __result);
    }
}

[HarmonyPatch(typeof(Character), nameof(Character.HaveStamina))]
internal static class CharacterHaveStaminaTerrainToolRangePatch
{
    private static void Postfix(Character __instance, ref bool __result)
    {
        TerrainToolRangeSystem.CheckDynamicStamina(__instance, ref __result);
    }
}

[HarmonyPatch(typeof(Player), "GetBuildStamina")]
internal static class PlayerGetBuildStaminaTerrainToolRangePatch
{
    private static void Postfix(Player __instance, ref float __result)
    {
        TerrainToolRangeSystem.ApplyDynamicBuildStamina(__instance, ref __result);
    }
}

[HarmonyPatch(typeof(Player), "GetPlaceDurability")]
internal static class PlayerGetPlaceDurabilityTerrainToolRangePatch
{
    private static void Postfix(Player __instance, ItemDrop.ItemData tool, ref float __result)
    {
        TerrainToolRangeSystem.ApplyDynamicPlaceDurability(__instance, tool, ref __result);
    }
}
