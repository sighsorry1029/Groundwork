using System;
using System.Collections;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace Groundwork.Tests;

// Test-only plugin, installed only in a disposable graphical client by TestCuisineSoil.ps1.
[BepInPlugin("groundwork.tests.cuisinesurface", "Cuisine surface probe", "1.0.0")]
[BepInDependency("sighsorry.Groundwork"), BepInDependency("XutzBR.ValheimCuisine")]
public sealed class CuisineSoilProbe : BaseUnityPlugin
{
    private IEnumerator Start()
    {
        if (!Environment.GetCommandLineArgs().Contains("-gw-soil-probe") ||
            !new DirectoryInfo(Paths.GameRootPath).Name.StartsWith("gw-soil-client-", StringComparison.Ordinal)) yield break;
        while (!UnityEngine.Object.FindFirstObjectByType<FejdStartup>()) yield return null;
        var saves = Path.Combine(Paths.GameRootPath, "savedata");
        Utils.SetSaveDataPath(saves);
        var profile = new PlayerProfile("gw_surface", FileHelpers.FileSource.Local) { m_firstSpawn = false };
        profile.SetName("Surface test");
        profile.Save();
        Game.SetProfile("gw_surface", FileHelpers.FileSource.Local);
        ZNet.SetServer(true, false, false, "Groundwork surface test", "", World.GetCreateWorld("SurfaceTest", FileHelpers.FileSource.Local));
        AccessTools.DeclaredMethod(typeof(FejdStartup), "LoadMainScene").Invoke(UnityEngine.Object.FindFirstObjectByType<FejdStartup>(), null);
        while (!Player.m_localPlayer || !ObjectDB.instance || !Heightmap.FindHeightmap(Player.m_localPlayer.transform.position))
            yield return null;
        yield return new WaitForSecondsRealtime(1);
        try { Measure(); Logger.LogInfo("GW_SOIL_RENDER_PASS"); }
        catch (Exception e) { Logger.LogError("GW_SOIL_RENDER_FAIL " + e); }
        Application.Quit();
    }

    private void Measure()
    {
        // Fix the world coordinates as well as the paint. The displacement phase
        // is world-space and a random player's spawn is a poor regression control.
        var zone = ZoneSystem.GetZonePos(ZoneSystem.GetZone(Vector3.zero));
        var tile = Heightmap.FindHeightmap(zone);
        if (!tile) tile = Instantiate(ZoneSystem.instance.m_zonePrefab, zone, Quaternion.identity).GetComponentInChildren<Heightmap>();
        tile.Poke(0, false);
        int middle = tile.m_width / 2;
        var center = tile.transform.position + new Vector3(0, 60, 0);
        var paint = tile.GetPaintMask();
        var terrain = tile.GetComponent<MeshRenderer>();
        tile.gameObject.layer = 30;
        var cam = new GameObject("surface probe camera").AddComponent<Camera>();
        cam.enabled = false;
        cam.orthographic = true;
        cam.orthographicSize = 3;
        cam.cullingMask = 1 << 30;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.black;
        cam.allowHDR = false;
        cam.useOcclusionCulling = false;
        cam.targetTexture = new RenderTexture(192, 192, 24, RenderTextureFormat.ARGB32);
        var vc = Chainloader.PluginInfos["XutzBR.ValheimCuisine"].Instance.GetType().Assembly;
        var soils = vc.GetType("ValheimCuisine.CultivatorSoils", true);
        var markerType = vc.GetType("ValheimCuisine.SoilMarker", true);
        var soil = AccessTools.DeclaredMethod(soils, "GetByIndex").Invoke(null, new object[] { 3 });
        var original = (Material)(AccessTools.Field(soil.GetType(), "OverlayMaterial")?.GetValue(soil) ??
            AccessTools.Property(soil.GetType(), "OverlayMaterial").GetValue(soil));
        // Cyan also distinguishes the soil from Unity's magenta shader-error fallback.
        original.color = Color.cyan;
        original.mainTexture = Texture2D.whiteTexture;
        if (original.HasProperty("_Glow")) original.SetFloat("_Glow", 1f);
        var marker = new GameObject("surface probe marker").AddComponent(markerType);
        marker.transform.position = center;
        AccessTools.Property(markerType, "SoilIndex").SetValue(marker, 3);
        AccessTools.Property(markerType, "Radius").SetValue(marker, 5f);
        var rebuild = AccessTools.DeclaredMethod(markerType, "RebuildOverlay");
        MeshRenderer Rebuild()
        {
            var field = AccessTools.Field(markerType, "_overlay");
            var old = (GameObject)field.GetValue(marker);
            // Camera.Render below is synchronous, before Unity processes Destroy at end of frame.
            if (old) old.SetActive(false);
            rebuild.Invoke(marker, null);
            var output = ((GameObject)field.GetValue(marker)).GetComponent<MeshRenderer>();
            output.gameObject.layer = 30;
            return output;
        }
        var flush = AccessTools.DeclaredMethod(Chainloader.PluginInfos["sighsorry.Groundwork"].Instance.GetType().Assembly
            .GetType("Groundwork.CuisineSoilOverlay", true), "Flush");
        var pixels = new Texture2D(192, 192, TextureFormat.RGB24, false);
        void Mode(bool enabled)
        {
            if (enabled) Shader.EnableKeyword("TESSELATION_ON"); else Shader.DisableKeyword("TESSELATION_ON");
            terrain.sharedMaterial.shader.maximumLOD = enabled ? 250 : 200;
            flush.Invoke(null, null);
        }
        Color32[] Capture()
        {
            cam.Render();
            var previous = RenderTexture.active;
            RenderTexture.active = cam.targetTexture;
            pixels.ReadPixels(new Rect(0, 0, 192, 192), 0, 0);
            RenderTexture.active = previous;
            return pixels.GetPixels32();
        }
        float Coverage()
        {
            var image = Capture();
            int count = 0;
            for (int y = 48; y < 144; y++)
            for (int x = 48; x < 144; x++)
            {
                var c = image[y * 192 + x];
                if (c.g > 75 && c.b > 75 && c.r < .5f * Mathf.Min(c.g,c.b)) count++;
            }
            return count / (96f * 96);
        }
        for (int slope = 0; slope <= 1; slope++)
        {
            for (int z = -10; z <= 10; z++)
            for (int x = -10; x <= 10; x++)
            {
                tile.SetHeight(middle+x, middle+z, 60 + slope * (.18f*x + .12f*z));
                paint.SetPixel(middle+x, middle+z, Color.green);
            }
            paint.Apply();
            AccessTools.DeclaredMethod(typeof(Heightmap), "RebuildCollisionMesh").Invoke(tile, null);
            AccessTools.DeclaredMethod(typeof(Heightmap), "RebuildRenderMesh").Invoke(tile, null);
            var terrainMesh = tile.GetComponent<MeshFilter>().sharedMesh;
            terrainMesh.colors32 = new Color32[terrainMesh.vertexCount]; // Uniform Meadows vertex colors.
            terrain.enabled = true;
            Mode(false);
            var overlay = Rebuild();
            var control = new GameObject("undraped control");
            control.layer = 30; control.transform.position = center;
            control.AddComponent<MeshFilter>().sharedMesh = overlay.GetComponent<MeshFilter>().sharedMesh;
            control.AddComponent<MeshRenderer>().sharedMaterial = original;
            control.SetActive(false);
            foreach (int distance in new[] { 8, 32, 60 })
            {
                cam.transform.position = center + new Vector3(.2f, 1, -.45f).normalized * distance;
                cam.transform.LookAt(center);
                Mode(false);
                float off = Coverage();
                Mode(true);
                if (overlay.sharedMaterial.shader.name != "Groundwork/CuisineSoil") throw new Exception("Tessellation fallback: " + overlay.sharedMaterial.shader.name);
                float on = Coverage();
                overlay.enabled = false; control.SetActive(true);
                float before = Coverage();
                control.SetActive(false); overlay.enabled = true;
                Logger.LogInfo($"GW_SOIL_PIXEL slope={slope} distance={distance} off={off:P2} before={before:P2} on={on:P2}");
                if (off < .99f || on < .99f || (slope == 0 && distance == 8 && before > .96f))
                    throw new Exception("Terrain exposure or missing regression control");
                if (slope == 0 && distance == 8)
                {
                    // Slice the displaced surface. A mesh simply raised above the
                    // highest bump would paint over the foreground side of this slice.
                    var slice = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    slice.layer = 30;
                    slice.transform.position = center;
                    slice.transform.localScale = new Vector3(7, .02f, 7);
                    var sliceRenderer = slice.GetComponent<MeshRenderer>();
                    sliceRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    sliceRenderer.receiveShadows = false;
                    var opaque = ObjectDB.instance.GetItemPrefab("Wood").GetComponentsInChildren<Renderer>(true)
                        .SelectMany(r => r.sharedMaterials).First(m => m && m.shader.isSupported && m.renderQueue <= 2500);
                    var red = new Material(opaque);
                    if (red.HasProperty("_Color")) red.color = Color.red;
                    if (red.HasProperty("_EmissionColor"))
                    {
                        red.EnableKeyword("_EMISSION");
                        red.SetColor("_EmissionColor", Color.red);
                    }
                    sliceRenderer.sharedMaterial = red;
                    overlay.enabled = false;
                    terrain.enabled = false;
                    var sliceAlone = Capture();
                    terrain.enabled = true;
                    var bare = Capture();
                    overlay.enabled = true;
                    var draped = Capture();
                    int exposed = 0, after = 0, changed = 0;
                    bool Matches(Color32 a, Color32 b) =>
                        Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) < 10;
                    for (int y = 48; y < 144; y++)
                    for (int x = 48; x < 144; x++)
                    {
                        int pixel = x + y * 192;
                        bool visible = Matches(bare[pixel], sliceAlone[pixel]);
                        bool soilVisible = Matches(draped[pixel], sliceAlone[pixel]);
                        if (visible) exposed++;
                        if (soilVisible) after++;
                        if (visible != soilVisible) changed++;
                    }
                    Logger.LogInfo($"GW_SOIL_DEPTH foreground={exposed / 9216f:P2} after={after / 9216f:P2} contourDifference={changed / 9216f:P2} sliceColor={sliceAlone[96*193]}");
                    if (exposed < 1200 || exposed > 8000 || changed > 750) throw new Exception("Soil did not follow the visible terrain depth");
                    slice.SetActive(false);
                    Destroy(slice); Destroy(red);
                }
            }
            UnityEngine.Object.Destroy(control);
        }
        paint.SetPixel(middle, middle, Color.black);
        paint.Apply();
        Rebuild();
        cam.orthographicSize = tile.m_scale * .3f;
        cam.transform.position = center + Vector3.up * 8;
        cam.transform.rotation = Quaternion.Euler(90, 0, 0);
        float exhausted = Coverage();
        if (exhausted > .01f) throw new Exception($"Depleted center remains painted ({exhausted:P2})");
        paint.SetPixel(middle, middle, Color.green);
        paint.Apply();
        Rebuild();
        if (Coverage() < .99f) throw new Exception("Re-tilled center is missing");

        // One marker can straddle two different terrain paint textures.
        float span = tile.m_scale * tile.m_width;
        var nextZone = zone + Vector3.right * span;
        var neighbor = Heightmap.FindHeightmap(nextZone);
        if (!neighbor) neighbor = Instantiate(ZoneSystem.instance.m_zonePrefab, nextZone, Quaternion.identity).GetComponentInChildren<Heightmap>();
        neighbor.Poke(0, false);
        foreach (var map in new[] { tile, neighbor })
        {
            map.gameObject.layer = 30;
            int x0 = map == tile ? map.m_width - 8 : 0;
            for (int z = middle - 8; z <= middle + 8; z++)
            for (int x = x0; x <= x0 + 8; x++)
            {
                map.SetHeight(x, z, 60);
                map.GetPaintMask().SetPixel(x, z, Color.green);
            }
            map.GetPaintMask().Apply();
            AccessTools.DeclaredMethod(typeof(Heightmap), "RebuildCollisionMesh").Invoke(map, null);
            AccessTools.DeclaredMethod(typeof(Heightmap), "RebuildRenderMesh").Invoke(map, null);
            var geometry = map.GetComponent<MeshFilter>().sharedMesh;
            geometry.colors32 = new Color32[geometry.vertexCount];
        }
        center += Vector3.right * (span * .5f);
        marker.transform.position = center;
        var crossing = Rebuild();
        cam.orthographicSize = 3;
        cam.transform.position = center + Vector3.up * 8;
        if (crossing.GetComponent<MeshFilter>().sharedMesh.subMeshCount != 2 || Coverage() < .99f)
            throw new Exception("Gap at terrain tile boundary");
    }
}
