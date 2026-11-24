using System;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

[HarmonyPatch(typeof(ObjectDB), "Awake")]
internal static class ObjectDbAwakeGroundworkPatch
{
    [HarmonyAfter(PathOfValheimanCompatSystem.PluginGuid)]
    private static void Postfix(ObjectDB __instance)
    {
        GroundworkPlugin.ApplyToObjectDb(__instance);
    }
}

[HarmonyPatch(typeof(ObjectDB), nameof(ObjectDB.CopyOtherDB))]
internal static class ObjectDbCopyOtherDbGroundworkPatch
{
    [HarmonyAfter(PathOfValheimanCompatSystem.PluginGuid)]
    private static void Postfix(ObjectDB __instance)
    {
        GroundworkPlugin.ApplyToObjectDb(__instance);
    }
}

[HarmonyPatch(typeof(Player), "Update")]
internal static class PlayerUpdateGroundworkPatch
{
    private static void Prefix(Player __instance)
    {
        MassPlantingSystem.BeginPlayerUpdateInput(__instance);
    }

    private static void Postfix(Player __instance)
    {
        MassPlantingSystem.EndPlayerUpdateInputSuppression();
        try
        {
            GroundworkPlugin.TryApplyPendingConfig();
            if (__instance == Player.m_localPlayer)
            {
                MassPlantingSystem.UpdateInput(__instance);
                TerrainToolRangeSystem.UpdateInput(__instance);
                PickaxeTerrainScalingSystem.UpdateInput(__instance);
                TerrainDigFloatingTextSystem.Update();
                BeehivePollinationSystem.UpdateHoverPreview(__instance);
            }
        }
        finally
        {
            MassPlantingSystem.ClearPlayerUpdateInput();
        }
    }

    private static void Finalizer(Player __instance)
    {
        ForageSeedRefund.EndPlayerUpdate(__instance);
        MassPlantingSystem.ClearPlayerUpdateInput();
    }
}

[HarmonyPatch(typeof(Player), "UpdatePlacementGhost")]
internal static class PlayerUpdatePlacementGhostGroundworkPatch
{
    [HarmonyAfter(PathOfValheimanCompatSystem.PluginGuid, ValheimCuisineCompat.Guid)]
    private static void Prefix(
        Player __instance,
        out GrowthOverrideSystem.PieceBiomeOverrideState __state)
    {
        __state = GrowthOverrideSystem.BeginPlacementBiomeOverride(__instance);
    }

    [HarmonyAfter(PathOfValheimanCompatSystem.PluginGuid, ValheimCuisineCompat.Guid)]
    private static void Postfix(Player __instance)
    {
        MassPlantingSystem.TrySnapPlacementGhost(__instance);
        GrowthOverrideSystem.CheckCultivationPlacementBiome(__instance);
        MassPlantingSystem.UpdatePlacementPreview(__instance);
        TerrainToolRangeSystem.ApplyCurrentRangeToGhost(__instance);
    }

    private static Exception? Finalizer(
        GrowthOverrideSystem.PieceBiomeOverrideState __state,
        Exception? __exception)
    {
        GrowthOverrideSystem.EndPlacementBiomeOverride(__state);
        return __exception;
    }
}

[HarmonyPatch(typeof(Player), nameof(Player.TryPlacePiece))]
internal static class PlayerTryPlacePieceGroundworkPatch
{
    private static bool Prefix(Player __instance, Piece piece, ref bool __result)
    {
        if (TerrainToolRangeSystem.AlternativesFor(piece) is { Rows.Length: 0 }) { __result = false; return false; }
        TerrainToolRangeSystem.BeginTryPlacePiece(__instance, piece);
        return MassPlantingSystem.TryInterceptPlace(__instance, piece, ref __result);
    }

    private static System.Exception? Finalizer(
        Player __instance,
        Piece piece,
        bool __result,
        System.Exception? __exception)
    {
        TerrainToolRangeSystem.EndTryPlacePiece(__instance, piece, __exception == null && __result);
        return __exception;
    }
}

[HarmonyPatch(typeof(Player), "Start")]
internal static class PlayerStartGroundworkPatch
{
    private static void Postfix(Player __instance)
    {
        ScytheToolCompatSystem.NotifyPendingJewelcraftingEffectRecalcIfNeeded(__instance);
    }
}

[HarmonyPatch(typeof(ZNetScene), "Awake")]
internal static class ZNetSceneAwakeGroundworkPatch
{
    [HarmonyAfter(PathOfValheimanCompatSystem.PluginGuid, ValheimCuisineCompat.Guid)]
    private static void Postfix(ZNetScene __instance)
    {
        ValheimCuisineCompat.WorldReady();
        GroundworkSeedItems.EnsureItems(ObjectDB.instance, __instance);
        PickedVisualSystem.InvalidateCache();
        GrowthOverrideSystem.OnZNetSceneReady(__instance);
        CultivationSystem.OnZNetSceneReady(__instance);
        ScytheHarvestSystem.RefreshCultivatedPickables(__instance);
        FarmingSkillSystem.RefreshForagingBonusEffectFallback(__instance);
    }
}

[HarmonyPatch(typeof(Player), nameof(Player.PlacePiece))]
internal static class PlayerPlacePieceGroundworkPatch
{
    private static bool _recordPlantPlanter;
    private static bool _recordBeehiveBuilder;
    internal static Player? PlacingPlayer { get; private set; }
    internal static Player? PlantPlanter => _recordPlantPlanter ? PlacingPlayer : null;
    internal static Player? BeehiveBuilder => _recordBeehiveBuilder ? PlacingPlayer : null;

    private static void Prefix(Player __instance, Piece piece)
    {
        PlacingPlayer = __instance;
        // Keep each feature's eligibility at the same point before PlacePiece runs.
        _recordPlantPlanter = GroundworkToolsDomain.PlantGrowFeatureEnabled;
        _recordBeehiveBuilder = __instance != null &&
                                piece != null &&
                                GroundworkToolsDomain.BeehiveCapacityFarmingLevelsPerBonusHoney > 0 &&
                                piece.GetComponentInChildren<Beehive>(includeInactive: true) != null;
    }

    private static void Finalizer()
    {
        ClearContext();
    }

    internal static void ClearContext()
    {
        PlacingPlayer = null;
        _recordPlantPlanter = false;
        _recordBeehiveBuilder = false;
    }
}

[HarmonyPatch(typeof(Piece), nameof(Piece.SetCreator))]
internal static class PieceSetCreatorCultivationPatch
{
    private static void Postfix(Piece __instance)
    {
        Player? player = PlayerPlacePieceGroundworkPatch.PlacingPlayer;
        if (player == null)
        {
            return;
        }

        Pickable? pickable = __instance.GetComponent<Pickable>();
        if (pickable != null)
        {
            MassPlantingSystem.TrySynchronizePendingPickable(pickable);
            CultivationSystem.InitializePlacedPickable(__instance, player);
        }
    }
}

[HarmonyPatch(typeof(Plant), nameof(Plant.Awake))]
internal static class PlantAwakeGroundworkPatch
{
    private static void Postfix(Plant __instance)
    {
        MassPlantingSystem.TrySynchronizePendingPlant(__instance);
        BeehivePollinationSystem.TrackLoadedTarget(__instance);
        FarmingSkillSystem.TryStorePlanterSkill(__instance);
    }
}

[HarmonyPatch(typeof(Plant), "UpdateHealth")]
internal static class PlantUpdateHealthGroundworkPatch
{
    [HarmonyAfter(ValheimCuisineCompat.Guid)]
    private static void Prefix(
        Plant __instance,
        out GrowthOverrideSystem.PlantBiomeOverrideState __state)
    {
        __state = GrowthOverrideSystem.BeginPlantHealthBiomeOverride(__instance);
    }

    [HarmonyBefore(ValheimCuisineCompat.Guid)]
    private static Exception? Finalizer(
        GrowthOverrideSystem.PlantBiomeOverrideState __state,
        Exception? __exception)
    {
        GrowthOverrideSystem.EndPlantHealthBiomeOverride(__state);
        return __exception;
    }
}

[HarmonyPatch(typeof(Hud), "Update")]
internal static class HudUpdateGroundworkPatch
{
    private static void Postfix(Hud __instance)
    {
        TerrainToolRangeSystem.UpdateAimHeightHud(__instance);
        PieceDescriptionPager.PollWheel();
    }
}

[HarmonyPatch(typeof(Hud), "SetupPieceInfo")]
internal static class HudSetupPieceInfoGroundworkPatch
{
    [HarmonyBefore("sighsorry.CraftFrom.Building", PathOfValheimanCompatSystem.PluginGuid)]
    private static void Prefix(ref Piece? piece, Piece? ___m_hoveredPiece, out PieceDescriptionState? __state)
    {
        PieceDescriptionPager.ChooseDisplay(___m_hoveredPiece, ref piece);
        __state = piece != null ? new PieceDescriptionState(piece, piece.m_description) : null;
        if (Player.m_localPlayer) TerrainToolRangeSystem.AlternativesFor(piece)?.Refresh(Player.m_localPlayer);
        TerrainToolRangeSystem.AppendPieceDescription(piece);
        MassPlantingSystem.AppendPieceDescription(piece);
    }

    [HarmonyAfter(TerrainCostProviders.AzuGuid)]
    private static void Postfix(Hud __instance, Piece? piece)
    {
        TerrainCostHud.Show(__instance, piece);
        PieceDescriptionPager.Show(__instance, piece);
    }

    private static void Finalizer(PieceDescriptionState? __state)
    {
        if (__state?.Piece != null)
        {
            __state.Piece.m_description = __state.Description;
        }
    }

    private sealed class PieceDescriptionState(Piece piece, string description)
    {
        internal Piece Piece { get; } = piece;
        internal string Description { get; } = description;
    }
}

[HarmonyPatch(typeof(GameCamera), "UpdateCamera")]
internal static class GameCameraUpdateCameraGroundworkPatch
{
    private static void Prefix()
    {
        CameraZoomInputSuppressionSystem.BeginGameCameraUpdate();
    }

    private static void Finalizer()
    {
        CameraZoomInputSuppressionSystem.EndGameCameraUpdate();
        TerrainToolRangeSystem.ClearCameraZoomSuppression();
        PickaxeTerrainScalingSystem.ClearCameraZoomSuppression();
    }
}

internal static class CameraZoomInputSuppressionSystem
{
    private static bool InsideGameCameraUpdate { get; set; }

    internal static void Shutdown()
    {
        InsideGameCameraUpdate = false;
    }

    internal static void BeginGameCameraUpdate()
    {
        InsideGameCameraUpdate = true;
    }

    internal static void EndGameCameraUpdate()
    {
        InsideGameCameraUpdate = false;
    }

    internal static bool ShouldBlockZInputMouseScrollWheel()
    {
        return InsideGameCameraUpdate && ShouldSuppressCameraZoomInput();
    }

    private static bool ShouldSuppressCameraZoomInput()
    {
        return TerrainToolRangeSystem.ShouldSuppressCameraZoomInput() ||
               MassPlantingSystem.ShouldSuppressCameraZoomInput() ||
               PickaxeTerrainScalingSystem.ShouldSuppressCameraZoomInput();
    }

}

[HarmonyPatch(typeof(ZInput), nameof(ZInput.GetMouseScrollWheel))]
internal static class ZInputGetMouseScrollWheelGroundworkPatch
{
    private static void Postfix(ref float __result)
    {
        if (PieceDescriptionPager.ConsumeWheel(__result)) __result = 0f;
    }
    private static bool Prefix(ref float __result)
    {
        if (MassPlantingSystem.ShouldBlockPlayerUpdateMouseScrollWheel())
        {
            __result = 0f;
            return false;
        }

        if (!CameraZoomInputSuppressionSystem.ShouldBlockZInputMouseScrollWheel())
        {
            return true;
        }

        __result = 0f;
        return false;
    }
}

[HarmonyPatch(typeof(KeyHints), "Awake")]
internal static class KeyHintsAwakeGroundworkPatch
{
    private static void Postfix(KeyHints __instance)
    {
        GroundworkInputIcons.Initialize(__instance);
        try
        {
            MassPlantingSystem.InitializeBuildHints(__instance);
        }
        finally
        {
            PickaxeTerrainScalingSystem.InitializeKeyHints(__instance);
        }
    }
}

[HarmonyPatch(typeof(KeyHints), "UpdateHints")]
internal static class KeyHintsUpdateGroundworkPatch
{
    private static void Postfix(KeyHints __instance)
    {
        try
        {
            MassPlantingSystem.UpdateBuildHint(__instance);
        }
        finally
        {
            PickaxeTerrainScalingSystem.UpdateKeyHint(__instance);
        }
    }
}
