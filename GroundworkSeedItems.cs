using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Groundwork;

internal static class GroundworkSeedItems
{
    private const string ResourcePrefix = "Groundwork.Seeds.";
    private static readonly Dictionary<string, string> Models = new(StringComparer.Ordinal)
    {
        ["GW_SeedRaspberry"] = "Raspberry",
        ["GW_SeedBlueberry"] = "Blueberry",
        ["GW_SeedCloudberry"] = "Cloudberry",
        ["GW_SeedLingonberry"] = "Lingonberry",
        ["GW_SeedDandelion"] = "Dandelion",
        ["GW_SporeMushroom"] = "Mushroom",
        ["GW_SporeYellowMushroom"] = "YellowMushroom",
        ["GW_SporeBlueMushroom"] = "BlueMushroom",
        ["GW_SeedThistle"] = "Thistle",
        ["GW_SporeSmokePuff"] = "SmokePuff",
        ["GW_SporeFiddlehead"] = "Fiddlehead"
    };
    private static readonly Dictionary<int, string> NamesByHash = Models.Keys.ToDictionary(id => id.GetStableHashCode());

    // ObjectDB.UpdateRegisters populates both private indices, including the SharedData reverse lookup.
    private static readonly AccessTools.FieldRef<ObjectDB, Dictionary<int, GameObject>> ItemsByHash =
        AccessTools.FieldRefAccess<ObjectDB, Dictionary<int, GameObject>>("m_itemByHash");
    private static readonly AccessTools.FieldRef<ObjectDB, Dictionary<ItemDrop.ItemData.SharedData, GameObject>> ItemsByData =
        AccessTools.FieldRefAccess<ObjectDB, Dictionary<ItemDrop.ItemData.SharedData, GameObject>>("m_itemByData");
    private static readonly Dictionary<string, GameObject> Prefabs = new(StringComparer.Ordinal);
    private static readonly HashSet<ObjectDB> Databases = [];
    private static readonly HashSet<ZNetScene> Scenes = [];
    // CopyOtherDB shares its source asset's list. That list can outlive the menu ObjectDB that exposed it.
    private static readonly List<WeakReference<List<GameObject>>> ItemLists = [];
    private static readonly List<Object> Assets = [];
    private static readonly HashSet<string> Reported = new(StringComparer.Ordinal);
    private static GameObject? _root;
    private static Material? _paletteMaterial;

    internal static bool IsBuiltIn(string id) => Models.ContainsKey(id);

    internal static GameObject? Resolve(string id, ObjectDB? db, ZNetScene? scene)
    {
        if (db == null || scene == null || !Prefabs.TryGetValue(id, out GameObject prefab) || prefab == null)
            return null;
        int hash = id.GetStableHashCode();
        return db.GetItemPrefab(hash) == prefab && scene.GetPrefab(hash) == prefab ? prefab : null;
    }

    internal static void EnsureItems(ObjectDB? db, ZNetScene? scene)
    {
        Databases.RemoveWhere(item => item == null);
        Scenes.RemoveWhere(item => item == null);
        if (db != null) Databases.Add(db);
        if (scene != null) Scenes.Add(scene);
        GameObject? template = db != null ? db.GetItemPrefab("CarrotSeeds") : null;
        if (template == null && scene != null) template = scene.GetPrefab("CarrotSeeds");
        // The menu creates an empty ObjectDB before calling CopyOtherDB.
        if (template == null) return;
        if (template.GetComponent<ItemDrop>()?.m_itemData?.m_shared == null || template.GetComponent<ZNetView>() == null)
        {
            WarnOnce("template", "Cannot register seeds: CarrotSeeds is not a networked item prefab.");
            return;
        }
        if (db != null)
        {
            ItemLists.RemoveAll(reference => !reference.TryGetTarget(out _));
            if (!ItemLists.Exists(reference => reference.TryGetTarget(out var list) && list == db.m_items))
                ItemLists.Add(new WeakReference<List<GameObject>>(db.m_items));
        }

        // Other mods can append to the public lists before updating their indices. Inspect each list once.
        var collisions = new HashSet<int>();
        if (db != null) FindCollisions(db.m_items, collisions);
        if (scene != null)
        {
            FindCollisions(scene.m_prefabs, collisions);
            FindCollisions(scene.m_nonNetViewPrefabs, collisions);
        }
        foreach (var entry in Models)
        {
            string id = entry.Key;
            int hash = id.GetStableHashCode();
            Prefabs.TryGetValue(id, out GameObject prefab);
            GameObject? dbItem = db != null ? db.GetItemPrefab(hash) : null;
            GameObject? sceneItem = scene != null ? scene.GetPrefab(hash) : null;
            if (collisions.Contains(hash) || (dbItem != null && dbItem != prefab) ||
                (sceneItem != null && sceneItem != prefab))
            {
                if (prefab != null) Unregister(prefab);
                WarnOnce("collision:" + id, $"Cannot register seed '{id}': its prefab name or stable hash is already in use.");
                continue;
            }

            if (prefab == null)
            {
                prefab = CreatePrefab(id, entry.Value, template);
                Prefabs[id] = prefab;
            }
            if (db != null)
            {
                if (!db.m_items.Contains(prefab)) db.m_items.Add(prefab);
                ItemsByHash(db)[hash] = prefab;
                ItemsByData(db)[prefab.GetComponent<ItemDrop>().m_itemData.m_shared] = prefab;
            }
            if (scene != null)
            {
                if (!scene.m_prefabs.Contains(prefab)) scene.m_prefabs.Add(prefab);
                GameAccess.NamedPrefabs(scene)[hash] = prefab;
            }
        }
    }

    private static void FindCollisions(List<GameObject> listed, HashSet<int> collisions)
    {
        foreach (GameObject item in listed)
        {
            if (item == null) continue;
            int hash = item.name.GetStableHashCode();
            if (NamesByHash.TryGetValue(hash, out string id) && (!Prefabs.TryGetValue(id, out GameObject ours) || ours != item))
                collisions.Add(hash);
        }
    }

    private static GameObject CreatePrefab(string id, string model, GameObject template)
    {
        if (_root == null)
        {
            _root = new GameObject("Groundwork seed prefabs");
            _root.SetActive(false);
            Object.DontDestroyOnLoad(_root);
        }
        // Instantiate directly below the inactive root so ItemDrop/ZNetView.Awake never runs on a prototype.
        // The child itself must be active so the game's normal Instantiate(prefab) produces a live network item.
        GameObject prefab = Object.Instantiate(template, _root.transform, false);
        prefab.name = id;
        prefab.SetActive(true);
        ItemDrop drop = prefab.GetComponent<ItemDrop>();
        var original = drop.m_itemData.m_shared;
        var shared = new ItemDrop.ItemData.SharedData
        {
            m_name = "$groundwork_item_" + id.ToLowerInvariant(),
            m_description = id.StartsWith("GW_Spore", StringComparison.Ordinal)
                ? "$groundwork_item_spore_description" : "$groundwork_item_seed_description",
            m_itemType = ItemDrop.ItemData.ItemType.Material,
            m_maxStackSize = original.m_maxStackSize,
            m_weight = original.m_weight,
            m_icons = (Sprite[])original.m_icons.Clone(),
            m_variants = 1
        };
        drop.m_itemData = new ItemDrop.ItemData { m_shared = shared, m_dropPrefab = prefab };

        try
        {
            SetDropModel(prefab, model, shared);
        }
        catch (Exception error)
        {
            WarnOnce("visual:" + id, $"Using the vanilla seed model for '{id}': {error.GetBaseException().Message}");
        }
        return prefab;
    }

    private static void SetDropModel(GameObject prefab, string model, ItemDrop.ItemData.SharedData shared)
    {
        using var reader = new BinaryReader(OpenResource(model + ".mesh"));
        if (reader.ReadUInt32() != 0x32535747) throw new InvalidDataException(model + " mesh header");
        int triangles = reader.ReadUInt16();
        if (triangles == 0 || triangles > 21845 || reader.BaseStream.Length != 30 + 37L * triangles)
            throw new InvalidDataException(model + " mesh size");
        Vector3 min = ReadVector(reader);
        Vector3 size = ReadVector(reader) - min;
        if (!(size.x > 0f && size.y > 0f && size.z > 0f && size.sqrMagnitude < 1f))
            throw new InvalidDataException(model + " mesh bounds");

        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
            SetVisuals(prefab, model, shared, ReadMesh(reader, model, triangles));

        // The CarrotSeeds physical collider is on the root. Owners must simulate the same
        // resting height even on a headless server, which only needs the packed bounds.
        if (prefab.TryGetComponent(out BoxCollider collider))
        {
            collider.center = min + size * 0.5f;
            collider.size = size;
        }
    }

    private static void SetVisuals(GameObject prefab, string model, ItemDrop.ItemData.SharedData shared, Mesh mesh)
    {
        Texture2D texture = ReadTexture(model, FilterMode.Bilinear);
        Sprite icon = Track(Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
            new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect));
        icon.name = prefab.name;
        if (_paletteMaterial == null)
        {
            Shader shader = Shader.Find("Standard") ?? Shader.Find("Legacy Shaders/Diffuse") ??
                            prefab.GetComponentInChildren<MeshRenderer>(true)?.sharedMaterial?.shader ??
                            throw new InvalidOperationException("No shader for the seed palette.");
            Texture2D palette = ReadTexture("Palette", FilterMode.Point);
            _paletteMaterial = Track(new Material(shader) { name = "Groundwork seed palette", mainTexture = palette });
            if (_paletteMaterial.HasProperty("_Glossiness")) _paletteMaterial.SetFloat("_Glossiness", 0.12f);
        }
        foreach (LODGroup group in prefab.GetComponentsInChildren<LODGroup>(true)) group.enabled = false;
        foreach (Renderer renderer in prefab.GetComponentsInChildren<MeshRenderer>(true)) renderer.enabled = false;
        foreach (Renderer renderer in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)) renderer.enabled = false;
        Transform vanillaAttach = prefab.transform.Find("attach");
        if (vanillaAttach != null) vanillaAttach.name = "Groundwork template attach";
        // ItemStand.GetAttachPrefab looks for this direct child. Physics belongs on the dropped item's root.
        var attach = new GameObject("attach");
        attach.layer = prefab.layer;
        attach.transform.SetParent(prefab.transform, false);
        attach.AddComponent<MeshFilter>().sharedMesh = mesh;
        attach.AddComponent<MeshRenderer>().sharedMaterial = _paletteMaterial;
        shared.m_icons = [icon];
    }

    private static Texture2D ReadTexture(string name, FilterMode filter)
    {
        using Stream stream = OpenResource(name + ".png");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        var texture = Track(new Texture2D(2, 2, TextureFormat.RGBA32, false)
            { name = name, filterMode = filter, wrapMode = TextureWrapMode.Clamp });
        if (!ImageConversion.LoadImage(texture, bytes.ToArray(), true)) throw new InvalidDataException(name + ".png");
        return texture;
    }

    private static Vector3 ReadVector(BinaryReader reader) => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

    private static Mesh ReadMesh(BinaryReader reader, string name, int triangles)
    {
        var vertices = new Vector3[triangles * 3];
        var uv = new Vector2[vertices.Length];
        var indices = new int[vertices.Length];
        for (int i = 0; i < vertices.Length;)
        {
            int index = reader.ReadByte();
            if (index >= 64) throw new InvalidDataException(name + " palette index");
            Vector2 color = new((index % 8 + 0.5f) / 8f, (index / 8 + 0.5f) / 8f);
            for (int corner = 0; corner < 3; ++corner, ++i)
            {
                vertices[i] = ReadVector(reader);
                uv[i] = color;
                indices[i] = i;
            }
        }
        var mesh = Track(new Mesh { name = name, vertices = vertices, uv = uv, triangles = indices });
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    private static Stream OpenResource(string name) =>
        typeof(GroundworkSeedItems).Assembly.GetManifestResourceStream(ResourcePrefix + name) ??
        throw new FileNotFoundException(ResourcePrefix + name);

    private static T Track<T>(T asset) where T : Object
    {
        Assets.Add(asset);
        return asset;
    }

    private static void Unregister(GameObject prefab)
    {
        int hash = prefab.name.GetStableHashCode();
        var data = prefab.GetComponent<ItemDrop>().m_itemData.m_shared;
        foreach (var reference in ItemLists)
            if (reference.TryGetTarget(out var list)) list.Remove(prefab);
        foreach (ObjectDB db in Databases)
        {
            if (db == null) continue;
            if (db.GetItemPrefab(hash) == prefab) ItemsByHash(db).Remove(hash);
            if (db.GetItemPrefab(data) == prefab) ItemsByData(db).Remove(data);
        }
        foreach (ZNetScene scene in Scenes)
        {
            if (scene == null) continue;
            scene.m_prefabs.Remove(prefab);
            if (scene.GetPrefab(hash) == prefab) GameAccess.NamedPrefabs(scene).Remove(hash);
        }
    }

    internal static void Shutdown()
    {
        foreach (GameObject prefab in Prefabs.Values)
            if (prefab != null) Unregister(prefab);
        Prefabs.Clear();
        Databases.Clear();
        Scenes.Clear();
        ItemLists.Clear();
        if (_root != null) Object.Destroy(_root);
        _root = null;
        foreach (Object asset in Assets)
            if (asset != null) Object.Destroy(asset);
        Assets.Clear();
        _paletteMaterial = null;
        Reported.Clear();
    }

    private static void WarnOnce(string key, string message)
    {
        if (Reported.Add(key)) GroundworkPlugin.ModLogger.LogWarning(message);
    }
}
