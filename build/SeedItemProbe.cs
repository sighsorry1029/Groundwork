using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace Groundwork.Tests;

internal static class SeedItemProbe
{
    // These IDs are saved in inventory slots and in the prefab field of world ZDOs.
    private static readonly string[] SavedIds =
    {
        "GW_SeedRaspberry", "GW_SeedBlueberry", "GW_SeedCloudberry", "GW_SeedLingonberry",
        "GW_SeedDandelion", "GW_SporeMushroom", "GW_SporeYellowMushroom", "GW_SporeBlueMushroom", "GW_SeedThistle",
        "GW_SporeSmokePuff", "GW_SporeFiddlehead"
    };

    internal static void Run(Assembly mod, Action<bool, string> check)
    {
        const BindingFlags hiddenStatic = BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags hiddenInstance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        Type registry = mod.GetType("Groundwork.GroundworkSeedItems", true);
        var isBuiltIn = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>),
            registry.GetMethod("IsBuiltIn", hiddenStatic));
        check(SavedIds.All(isBuiltIn) && !isBuiltIn("RoyalJelly") && !isBuiltIn("GW_SeedRoyalJelly"),
            "All saved seed identities are recognized, with no seed for Royal Jelly");
        check(SavedIds.Select(id => id.GetStableHashCode()).Distinct().Count() == SavedIds.Length,
            "Seed network hashes are distinct under the original game hash function");
        check(typeof(ObjectDB).GetField("m_itemByHash", hiddenInstance)?.FieldType == typeof(Dictionary<int, GameObject>) &&
              typeof(ObjectDB).GetField("m_itemByData", hiddenInstance)?.FieldType ==
                  typeof(Dictionary<ItemDrop.ItemData.SharedData, GameObject>) &&
              typeof(ZNetScene).GetField("m_namedPrefabs", hiddenInstance)?.FieldType == typeof(Dictionary<int, GameObject>),
            "Original ObjectDB and ZNetScene registry indices match the bound private fields");

        var models = (IDictionary)registry.GetField("Models", hiddenStatic).GetValue(null);
        foreach (string id in SavedIds)
        {
            string model = (string)models[id];
            string expectedModel = id.Substring(id.StartsWith("GW_Spore", StringComparison.Ordinal) ? 8 : 7);
            check(model == expectedModel, "Matching species model and icon are selected for " + id);
            CheckMesh(mod, model, check);
            CheckPng(mod, model, 128, 6, check);
        }
        CheckPng(mod, "Palette", 8, 2, check);
        foreach (string language in new[] { "English", "German", "Korean" })
        {
            using var reader = new StreamReader(Resource(mod, "Groundwork.translations." + language + ".yml"));
            var text = new Dictionary<string, string>(StringComparer.Ordinal);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (!line.StartsWith("groundwork_item_", StringComparison.Ordinal)) continue;
                int separator = line.IndexOf(':');
                if (separator > 0) text.Add(line.Substring(0, separator), line.Substring(separator + 1).Trim().Trim('"', '\''));
            }
            var keys = SavedIds.Select(id => "groundwork_item_" + id.ToLowerInvariant())
                .Concat(new[] { "groundwork_item_seed_description", "groundwork_item_spore_description" });
            check(keys.All(key => text.TryGetValue(key, out string value) && !string.IsNullOrWhiteSpace(value)),
                language + " contains all registered seed names and both descriptions");
        }
    }

    private static void CheckMesh(Assembly mod, string model, Action<bool, string> check)
    {
        using var reader = new BinaryReader(Resource(mod, "Groundwork.Seeds." + model + ".mesh"));
        bool valid = reader.ReadUInt32() == 0x32535747;
        int triangles = reader.ReadUInt16();
        valid &= triangles > 0 && triangles <= ushort.MaxValue / 3 && reader.BaseStream.Length == 30L + 37L * triangles;
        var colliderMin = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        var colliderMax = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        Vector3 meshMin = Vector3.positiveInfinity, meshMax = Vector3.negativeInfinity;
        var corners = new Vector3[3];
        double signedVolume = 0;
        for (int i = 0; i < triangles && valid; ++i)
        {
            valid &= reader.ReadByte() < 64;
            for (int j = 0; j < corners.Length; ++j)
            {
                corners[j] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                valid &= corners[j].sqrMagnitude < 1f;
                meshMin = Vector3.Min(meshMin, corners[j]);
                meshMax = Vector3.Max(meshMax, corners[j]);
            }
            Vector3 normal = Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]);
            valid &= normal.sqrMagnitude > 0;
            signedVolume += Vector3.Dot(corners[0], normal);
        }
        check(valid && signedVolume > 0 && reader.BaseStream.Position == reader.BaseStream.Length,
            model + " has finite world-scale geometry, valid palette cells and outward winding");
        check(meshMin.Equals(colliderMin) && meshMax.Equals(colliderMax) && meshMin.y == 0f,
            model + " drop collider touches the actual mesh on all six faces, including the ground");
    }

    private static void CheckPng(Assembly mod, string name, int size, int colorType, Action<bool, string> check)
    {
        using var reader = new BinaryReader(Resource(mod, "Groundwork.Seeds." + name + ".png"));
        bool header = reader.ReadUInt64() == 0x0A1A0A0D474E5089UL && IPAddress.NetworkToHostOrder(reader.ReadInt32()) == 13 &&
                      Encoding.ASCII.GetString(reader.ReadBytes(4)) == "IHDR" &&
                      IPAddress.NetworkToHostOrder(reader.ReadInt32()) == size &&
                      IPAddress.NetworkToHostOrder(reader.ReadInt32()) == size && reader.ReadByte() == 8 && reader.ReadByte() == colorType;
        reader.BaseStream.Seek(-8, SeekOrigin.End);
        check(header && Encoding.ASCII.GetString(reader.ReadBytes(4)) == "IEND",
            name + " has the expected PNG dimensions, colour format and end marker");
    }

    private static Stream Resource(Assembly mod, string name) =>
        mod.GetManifestResourceStream(name) ?? throw new InvalidDataException("Missing packed seed resource: " + name);
}
