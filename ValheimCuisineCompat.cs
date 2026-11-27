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
    internal const float MaxBrushRadius = 8f;
    private static FieldInfo? soilPrefabName;
    internal static bool PlantingAvailable => !Installed || canPlant != null;
    // Existing markers retain their saved radius even if a server later reduces its brush limits.
    internal static float MarkerSearchRadius => soilRadius == null ? 0f : Mathf.Max(MaxBrushRadius, soilRadius());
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
        if (soilRadius != null)
        {
            BindMarkerPlacement(harmony, soils!);
            BindDepletion(harmony, soils);
        }
        if (PlantingAvailable && CanProtectSoil && isOrdinaryCultivate != null)
            CuisineCells.Install(harmony, assembly);
        CuisineSoilOverlay.Install(harmony, assembly);
    }

    private static void BindMarkerPlacement(Harmony harmony, Type soils)
    {
        try
        {
            var assembly = soils.Assembly;
            var definition = assembly.GetType("ValheimCuisine.SoilDefinition", true);
            var marker = assembly.GetType("ValheimCuisine.SoilMarker", true);
            var name = AccessTools.DeclaredField(definition, "PrefabName");
            var create = AccessTools.DeclaredMethod(marker, "Create", [definition, typeof(Vector3), typeof(float)]);
            var remove = AccessTools.DeclaredMethod(marker, "RemoveCovered", [typeof(Vector3), typeof(float)]);
            var radius = AccessTools.DeclaredField(soils, "KeySoilRadius");
            var radiusGetter = AccessTools.DeclaredPropertyGetter(soils, "SoilRadius");
            var placement = Harmony.GetPatchInfo(AccessTools.DeclaredMethod(typeof(Player), "PlacePiece"));
            if (name?.FieldType != typeof(string) || name.IsStatic || create?.IsStatic != true ||
                create.ReturnType != typeof(void) || remove == null || !Calls(create, assembly, remove) ||
                !PatchProcessor.GetOriginalInstructions(create).Any(i => i.LoadsField(radius)) ||
                placement?.Postfixes.Any(p => Calls(p.PatchMethod, assembly, create) && Calls(p.PatchMethod, assembly, radiusGetter)) != true)
                throw new MissingMethodException("Cuisine soil marker placement and radius storage");
            harmony.Patch(create, prefix: new HarmonyMethod(typeof(ValheimCuisineCompat), nameof(MatchTerrainStroke)));
            soilPrefabName = name;
        }
        catch (Exception e) { GroundworkPlugin.ModLogger.LogWarning($"Cuisine soil brush integration unavailable: {e.GetBaseException().Message}"); }
    }

    private static void MatchTerrainStroke(object __0, ref Vector3 __1, ref float __2)
    {
        if (soilPrefabName?.GetValue(__0) is string prefab)
            TerrainToolRangeSystem.TakeCuisineFootprint(prefab, ref __1, ref __2);
    }

    private static bool Calls(MethodInfo patch, Assembly assembly, MethodInfo target) =>
        target != null && patch.DeclaringType?.Assembly == assembly &&
        PatchProcessor.GetOriginalInstructions(patch).Any(i => i.Calls(target));

    internal static bool HasSoilControlledBiomes(string prefab)
    {
        if (prefab != "VC_Sapling_Toadstool" || canPlant == null || ignoreBiome == null) return false;
        try
        {
            var soils = ignoreBiome.Method.DeclaringType!;
            var definition = soils.Assembly.GetType("ValheimCuisine.SoilDefinition");
            if (definition == null) return false;
            var getSoil = AccessTools.DeclaredMethod(soils, "GetSoilOf", [typeof(Component)]);
            var ignores = AccessTools.DeclaredMethod(definition, "IgnoresBiomeFor", [typeof(string)]);
            var mask = AccessTools.DeclaredField(typeof(Plant), nameof(Plant.m_biome));
            var health = AccessTools.DeclaredMethod(typeof(Plant), "UpdateHealth", [typeof(float)]);
            var hooks = health == null ? null : Harmony.GetPatchInfo(health);
            if (hooks == null || getSoil?.ReturnType != definition || ignores?.ReturnType != typeof(bool) || mask == null) return false;

            foreach (var prefix in hooks.Prefixes)
            {
                var method = prefix.PatchMethod;
                if (method.DeclaringType?.Assembly != soils.Assembly) continue;
                var code = PatchProcessor.GetOriginalInstructions(method);
                if (code.Any(i => i.Calls(getSoil)) && code.Any(i => i.Calls(ignores)) && code.Any(i => i.StoresField(mask)) &&
                    hooks.Finalizers.Any(f => f.PatchMethod.DeclaringType == method.DeclaringType &&
                        PatchProcessor.GetOriginalInstructions(f.PatchMethod).Any(i => i.StoresField(mask)))) return true;
            }
        }
        catch (Exception)
        {
            // An unrecognized growth hook falls through to the reference generator's normal biome warning.
        }
        return false;
    }

    internal static bool Accepts(Vector3 at, string piece) => !Installed || canPlant?.Invoke(at, piece) == true;
    internal static bool IgnoresBiome(Vector3 at, string piece) => ignoreBiome?.Invoke(at, piece) == true;

    internal static void Shutdown()
    {
        CuisineCells.Shutdown();
        CuisineSoilOverlay.Clear();
        ClearDepletion();
        ShutdownCosts();
        Installed = false;
        canPlant = ignoreBiome = null;
        soilRadius = null;
        soilPrefabName = null;
    }
}
