using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using ServerSync;
using UnityEngine;

namespace Groundwork;

internal static partial class CuisineCells
{
    private static readonly Dictionary<int, object> Definitions = new();
    private static readonly Dictionary<int, int> PrefabKinds = new();
    private static FieldInfo? overlayMaterial;
    private static ConfigEntry<bool>? overlayOption;
    private static ConfigEntry<bool>? debugLogging;
    private static Action<string>? trace;
    private static readonly Dictionary<int, string> DisplayNames = new();
    private static Func<bool>? hasGraphics;
    private static int plantSoilKey;
    private static CustomSyncedValue<bool>? cellMode;
    private static bool bound, worldSupportsCells;
    private static Type? markerType;
    private static MethodInfo? markerStart, destroyOverlay;
    internal static bool Active => bound && worldSupportsCells && cellMode?.Value == true;
    internal static void InitializeModeSync()
    {
        cellMode = new(GroundworkPlugin.ConfigSync, "groundwork_cuisine_cell_soils", false);
        cellMode.ValueChanged += ModeReceived;
    }
    internal static bool HasGraphics => hasGraphics?.Invoke() == true;
    internal static bool ShowOverlay => overlayOption?.Value == true;
    internal static Material? MaterialFor(int kind) => Definitions.TryGetValue(kind, out var value) ? overlayMaterial?.GetValue(value) as Material : null;
    internal static int KindForPrefab(int hash) => PrefabKinds.TryGetValue(hash, out var kind) ? kind : 0;

    internal static void ClearBinding()
    {
        bound = worldSupportsCells = false;
        markerType = null;
        markerStart = destroyOverlay = null;
        Definitions.Clear();
        PrefabKinds.Clear();
        overlayMaterial = null;
        overlayOption = null;
        debugLogging = null;
        trace = null;
        DisplayNames.Clear();
        hasGraphics = null;
    }

    internal static void Shutdown()
    {
        ResetWorld();
        ClearBinding();
        if (cellMode != null) cellMode.ValueChanged -= ModeReceived;
        cellMode = null;
    }

    // A joining client can stream a terrain compiler before ServerSync delivers the
    // host's choice. Reconcile existing instances once at the sync boundary.
    private static void ModeReceived()
    {
        if (!bound || !worldSupportsCells || !ZNet.instance || ZNet.instance.IsServer()) return;
        if (!Active) ResetWorld();
        foreach (MonoBehaviour marker in UnityEngine.Object.FindObjectsByType(markerType!, FindObjectsSortMode.None))
        {
            if (!marker.TryGetComponent<ZNetView>(out var view) || !view.IsValid()) continue;
            marker.CancelInvoke("CheckStillCultivated");
            if (Active) destroyOverlay!.Invoke(marker, null);
            else markerStart!.Invoke(marker, null);
        }
        if (!Active) return;
        foreach (var compiler in UnityEngine.Object.FindObjectsByType<TerrainComp>(FindObjectsSortMode.None))
        {
            var map = Heightmap.FindHeightmap(compiler.transform.position);
            if (map && compiler.TryGetComponent<ZNetView>(out var view) && view.IsValid()) ReadTile(map, view.GetZDO());
        }
    }

    internal static void Install(Harmony harmony, Assembly assembly)
    {
        var installed = new List<(MethodInfo Original, MethodInfo Callback)>();
        void Hook(MethodInfo original, MethodInfo callback, HarmonyPatchType kind)
        {
            var patch = new HarmonyMethod(callback);
            // HarmonyX can register a callback before rebuilding the wrapper throws.
            installed.Add((original, callback));
            switch (kind)
            {
                case HarmonyPatchType.Prefix: harmony.Patch(original, prefix: patch); break;
                case HarmonyPatchType.Postfix: harmony.Patch(original, postfix: patch); break;
                case HarmonyPatchType.Transpiler: harmony.Patch(original, transpiler: patch); break;
                case HarmonyPatchType.Finalizer: harmony.Patch(original, finalizer: patch); break;
                default: throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }
        try
        {
            var soils = assembly.GetType("ValheimCuisine.CultivatorSoils", true)!;
            var definition = assembly.GetType("ValheimCuisine.SoilDefinition", true)!;
            var marker = assembly.GetType("ValheimCuisine.SoilMarker", true)!;
            static FieldInfo Field(Type type, string name, Type expected, bool isStatic)
            {
                var field = AccessTools.DeclaredField(type, name);
                if (field?.FieldType != expected || field.IsStatic != isStatic) throw new MissingFieldException(type.FullName, name);
                return field;
            }
            static MethodInfo Method(Type type, string name, params Type[] args) =>
                AccessTools.DeclaredMethod(type, name, args) ?? throw new MissingMethodException(type.FullName, name);
            static MethodInfo Callback(string name) => AccessTools.DeclaredMethod(typeof(CuisineCells), name);
            static bool Calls(MethodInfo method, MethodInfo target) => PatchProcessor.GetOriginalInstructions(method).Any(i => i.Calls(target));
            var array = (Array)Field(soils, "All", definition.MakeArrayType(), true).GetValue(null);
            var index = Field(definition, "Index", typeof(int), false);
            var name = Field(definition, "PrefabName", typeof(string), false);
            var label = Field(definition, "DisplayName", typeof(string), false);
            debugLogging = (ConfigEntry<bool>)Field(soils, "DebugLogging", typeof(ConfigEntry<bool>), true).GetValue(null);
            trace = (Action<string>)Method(soils, "Trace", typeof(string)).CreateDelegate(typeof(Action<string>));
            overlayMaterial = Field(definition, "OverlayMaterial", typeof(Material), false);
            overlayOption = (ConfigEntry<bool>)Field(soils, "ShowOverlay", typeof(ConfigEntry<bool>), true).GetValue(null);
            if (overlayOption == null) throw new InvalidOperationException("Cuisine soil config is not bound");
            hasGraphics = (Func<bool>)Method(soils, "get_HasGraphics").CreateDelegate(typeof(Func<bool>));
            var soilKey = Field(soils, "KeySoilIndex", typeof(int), true);
            plantSoilKey = (int)soilKey.GetValue(null);
            foreach (object item in array)
            {
                int kind = (int)index.GetValue(item);
                if (kind < 1 || kind >= Spent) throw new InvalidOperationException("Unsupported soil index " + kind);
                Definitions.Add(kind, item);
                DisplayNames.Add(kind, (string)label.GetValue(item));
                PrefabKinds.Add(((string)name.GetValue(item)).GetStableHashCode(), kind);
            }
            if (Definitions.Count == 0) throw new MissingMemberException("Cuisine soil definitions");
            var find = Method(marker, "FindAt", typeof(Vector3));
            var resolve = Method(soils, "SoilAt", typeof(Vector3));
            var create = Method(marker, "Create", definition, typeof(Vector3), typeof(float));
            var covered = Method(marker, "RemoveCovered", typeof(Vector3), typeof(float));
            var start = Method(marker, "Start");
            var redraw = Method(marker, "RebuildOverlay");
            destroyOverlay = Method(marker, "DestroyOverlay");
            markerType = marker;
            markerStart = start;
            var plant = assembly.GetType("ValheimCuisine.CultivatorSoils_Plant_Awake_Patch", true)!;
            var before = Method(plant, "Prefix", typeof(Plant), typeof(bool).MakeByRefType());
            var after = Method(plant, "Postfix", typeof(Plant), typeof(bool));
            var plantBindings = Harmony.GetPatchInfo(Method(typeof(Plant), "Awake"));
            var place = Method(typeof(Player), "PlacePiece", typeof(Piece), typeof(Vector3), typeof(Quaternion), typeof(bool), typeof(bool));
            if (resolve.ReturnType != definition || find.ReturnType != marker || !Calls(resolve, find) ||
                !Calls(resolve, Method(soils, "GetByIndex", typeof(int))) || !Calls(start, Method(marker, "Load")) ||
                plantBindings?.Prefixes.Any(p => p.PatchMethod == before) != true || plantBindings.Postfixes.All(p => p.PatchMethod != after) ||
                !Calls(before, Method(typeof(ZNetView), nameof(ZNetView.IsOwner))) ||
                !PatchProcessor.GetOriginalInstructions(before).Any(i => i.LoadsField(AccessTools.DeclaredField(typeof(ZDOVars), "s_plantTime"))) ||
                !Calls(after, find) || !Calls(after, Method(typeof(ZDO), nameof(ZDO.Set), typeof(int), typeof(int), typeof(bool))) ||
                !PatchProcessor.GetOriginalInstructions(after).Any(i => i.LoadsField(soilKey)) ||
                !Calls(create, covered) || !Calls(covered, Method(marker, "Remove")) ||
                Harmony.GetPatchInfo(place)?.Postfixes.Any(p => p.PatchMethod.DeclaringType?.Assembly == assembly && Calls(p.PatchMethod, create) && Calls(p.PatchMethod, covered)) != true)
                throw new MissingMethodException("Cuisine soil placement, lookup or new-plant ownership contract");
            BindStorage(Hook);
            CuisineCellPaint.ValidateAndPatch(Hook);
            CuisineCellRenderer.ValidateAndPatch(assembly, Hook);
            Hook(resolve, Callback(nameof(ResolveDefinition)).MakeGenericMethod(definition), HarmonyPatchType.Prefix);
            Hook(after, Callback(nameof(RecordNewPlant)), HarmonyPatchType.Prefix);
            // Preserve legacy ZDOs. Start registers the marker, builds its disc and starts the destruction timer.
            foreach (var target in new[] { create, covered, start, redraw, Method(marker, "CheckStillCultivated") })
                Hook(target, Callback(nameof(UseNativeMarker)), HarmonyPatchType.Prefix);
            bound = true;
        }
        catch (Exception e)
        {
            ClearBinding();
            for (int i = installed.Count - 1; i >= 0; --i)
            {
                var (original, callback) = installed[i];
                try { harmony.Unpatch(original, callback); }
                catch (Exception cleanup)
                {
                    GroundworkPlugin.ModLogger.LogWarning($"Could not remove Cuisine hook {callback.Name} from {original.Name}: {cleanup.GetBaseException().Message}");
                }
            }
            GroundworkPlugin.ModLogger.LogWarning($"Keeping Cuisine marker soils: {e.GetBaseException().Message}");
        }
    }

    private static bool UseNativeMarker() => !Active;
    private static bool ResolveDefinition<T>(Vector3 __0, ref T? __result) where T : class
    {
        if (!Active) return true;
        __result = Definitions.TryGetValue(At(__0), out var value) ? (T)value : null;
        return false;
    }

    // Cuisine's prefix already captured owner and fresh plantTime before the vanilla Awake.
    private static bool RecordNewPlant(Plant __0, bool __1)
    {
        if (!Active) return true;
        if (__1 && __0)
        {
            var view = __0.GetComponent<ZNetView>();
            if (!view || !view.IsValid() || !view.IsOwner()) return false;
            var at = __0.transform.position;
            int kind = At(at);
            if (DisplayNames.TryGetValue(kind, out var soil))
            {
                view.GetZDO().Set(plantSoilKey, kind);
                if (debugLogging?.Value == true) trace?.Invoke($"{Utils.GetPrefabName(__0.gameObject)} planted in {soil}.");
            }
            else if (debugLogging?.Value == true) trace?.Invoke($"{Utils.GetPrefabName(__0.gameObject)} planted on plain ground (no special soil at {at}).");
        }
        return false;
    }
}
