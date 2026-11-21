using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Groundwork;

internal static class CultivationPieceIcons
{
    private static readonly Dictionary<string, Sprite?> Icons = new(StringComparer.Ordinal);

    internal static Sprite? Get(string prefabName)
    {
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            return null;

        // Remember missing resources for custom plants. Reload a sprite if Unity unloaded it.
        if (Icons.TryGetValue(prefabName, out var cached) && (ReferenceEquals(cached, null) || cached != null))
            return cached;

        Sprite? icon = null;
        Texture2D? texture = null;
        try
        {
            using Stream? stream = typeof(CultivationPieceIcons).Assembly
                .GetManifestResourceStream("Groundwork.CultivationIcons." + prefabName + ".png");
            if (stream != null)
            {
                using var reader = new BinaryReader(stream);
                byte[] bytes = reader.ReadBytes(checked((int)stream.Length));
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                    { name = prefabName, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                if (!ImageConversion.LoadImage(texture, bytes, true))
                    throw new InvalidDataException("Invalid embedded PNG");
                icon = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                    new Vector2(.5f, .5f), 100f, 0, SpriteMeshType.FullRect);
                icon.name = prefabName;
            }
        }
        catch (Exception error)
        {
            if (icon != null) Object.Destroy(icon);
            icon = null;
            GroundworkPlugin.ModLogger.LogWarning($"Could not load cultivation icon for '{prefabName}': {error.Message}");
        }
        finally
        {
            if (icon == null && texture != null) Object.Destroy(texture);
        }
        return Icons[prefabName] = icon;
    }

    internal static void Shutdown()
    {
        foreach (var icon in Icons.Values)
        {
            if (icon == null) continue;
            Object.Destroy(icon.texture);
            Object.Destroy(icon);
        }
        Icons.Clear();
    }
}
