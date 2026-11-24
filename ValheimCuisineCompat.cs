using System;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace Groundwork;

internal static partial class ValheimCuisineCompat
{
    internal const string Guid = "XutzBR.ValheimCuisine";
    internal static bool Installed { get; private set; }
    private static Func<Vector3, string, bool>? canPlant, ignoreBiome;
    private static Func<float>? soilRadius;
    internal static bool PlantingAvailable => !Installed || canPlant != null;
    internal static float MarkerSearchRadius => soilRadius == null ? 0f : Mathf.Max(3f, soilRadius());
    internal static bool CanProtectSoil => !Installed || soilRadius != null;
    internal static readonly int MarkerHash = "VC_SoilMarker".GetStableHashCode();
    internal static readonly int RadiusKey = "VC_SoilRadius".GetStableHashCode();

    internal static void Initialize(Harmony harmony)
    {
        InitializeCostSync();
        if (!Chainloader.PluginInfos.TryGetValue(Guid, out var info) || !info.Instance) return;
        Installed = true;
        var assembly = info.Instance.GetType().Assembly;
        var soils = assembly.GetType("ValheimCuisine.CultivatorSoils");
        BindCostRefresh(harmony, soils);
        try
        {
            if (soils == null) throw new MissingMemberException("CultivatorSoils");
            var can = AccessTools.DeclaredMethod(soils, "CanPlantAt", [typeof(Vector3), typeof(string)]);
            var biome = AccessTools.DeclaredMethod(soils, "BiomeIgnoredAt", [typeof(Vector3), typeof(string)]);
            var placement = Harmony.GetPatchInfo(AccessTools.DeclaredMethod(typeof(Player), nameof(Player.TryPlacePiece)));
            var ghost = Harmony.GetPatchInfo(AccessTools.DeclaredMethod(typeof(Player), "UpdatePlacementGhost"));
            // Use the same predicates as Cuisine's live single-placement callbacks.
            if (placement?.Prefixes.Any(p => Calls(p.PatchMethod, assembly, can)) != true ||
                ghost?.Postfixes.Any(p => Calls(p.PatchMethod, assembly, biome)) != true)
                throw new MissingMethodException("active Cuisine planting predicates");
            ignoreBiome = (Func<Vector3, string, bool>)biome.CreateDelegate(typeof(Func<Vector3, string, bool>));
            canPlant = (Func<Vector3, string, bool>)can.CreateDelegate(typeof(Func<Vector3, string, bool>));
        }
        catch (Exception e) { GroundworkPlugin.ModLogger.LogWarning($"Cuisine grid and mass planting unavailable: {e.GetBaseException().Message}"); }
        try
        {
            if (soils == null || AccessTools.DeclaredField(soils, "MarkerPrefabName")?.GetRawConstantValue() as string != "VC_SoilMarker" ||
                !Equals(AccessTools.DeclaredField(soils, "KeySoilRadius")?.GetValue(null), RadiusKey))
                throw new MissingMemberException("soil marker storage");
            soilRadius = (Func<float>)AccessTools.DeclaredPropertyGetter(soils, "SoilRadius").CreateDelegate(typeof(Func<float>));
        }
        catch (Exception e) { GroundworkPlugin.ModLogger.LogWarning($"Soil depletion suspended while Cuisine soil cannot be identified: {e.GetBaseException().Message}"); }
    }

    private static bool Calls(MethodInfo patch, Assembly assembly, MethodInfo target) =>
        target != null && patch.DeclaringType?.Assembly == assembly &&
        PatchProcessor.GetOriginalInstructions(patch).Any(i => i.Calls(target));

    internal static bool Accepts(Vector3 at, string piece) => !Installed || canPlant?.Invoke(at, piece) == true;
    internal static bool IgnoresBiome(Vector3 at, string piece) => ignoreBiome?.Invoke(at, piece) == true;

    internal static void Shutdown()
    {
        ShutdownCosts();
        Installed = false;
        canPlant = ignoreBiome = null;
        soilRadius = null;
    }
}
