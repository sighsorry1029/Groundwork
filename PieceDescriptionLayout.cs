using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Groundwork;

internal sealed class PieceDescriptionLayout
{
    private const float MinSize = 10f, MaxSize = 14f;
    private static PieceDescriptionLayout? current;
    private readonly TMP_Text body;
    private readonly RectTransform group;
    private readonly RectTransform panel;
    private readonly RectTransform? menu;
    private readonly bool originalAuto;
    private readonly float originalSize, originalMin, originalMax;
    private readonly TextOverflowModes originalOverflow;
    private float extension, anchorShift;
    private string? measuredText;
    private Vector2 nativeSize;
    private float measuredGroupHeight;
    private Vector4 margin;
    private TMP_FontAsset? font;
    private TMP_SpriteAsset? sprites;
    private int measuredLimit;

    private PieceDescriptionLayout(Hud hud, RectTransform panel)
    {
        body = hud.m_pieceDescription;
        group = (RectTransform)body.rectTransform.parent;
        this.panel = panel;
        menu = hud.m_buildUi ? hud.m_buildUi.transform.Find("bar") as RectTransform : null;
        originalSize = body.fontSize;
        originalMin = body.fontSizeMin;
        originalMax = body.fontSizeMax;
        originalAuto = body.enableAutoSizing;
        originalOverflow = body.overflowMode;
        body.enableAutoSizing = true;
        body.fontSizeMin = MinSize;
        body.fontSizeMax = MaxSize;
        body.overflowMode = TextOverflowModes.Ellipsis;
    }

    internal static void Show(Hud hud)
    {
        var text = hud.m_pieceDescription;
        bool enabled = GroundworkPlugin.Settings.General.AdaptivePieceDescriptions.Value == GroundworkPlugin.Toggle.On;
        if (!enabled || current != null && current.body != text) Clear();
        if (!enabled || !text || !text.isActiveAndEnabled || !text.font) return;
        if (current == null)
        {
            // Only expand the vanilla arrangement: title and description in the top
            // group, with the requirements independently anchored to its parent.
            if (text.transform.parent?.parent is not RectTransform panel ||
                panel.parent != hud.m_buildHud.transform || !hud.m_buildSelection ||
                hud.m_buildSelection.transform.parent != text.transform.parent) return;
            current = new PieceDescriptionLayout(hud, panel);
        }
        current.Fit();
    }

    private void Fit()
    {
        float groupHeight = group.rect.height;
        var size = body.rectTransform.rect.size - new Vector2(0f, anchorShift * groupHeight);
        if (size.x <= 0f || size.y <= 0f || groupHeight <= 0f)
        {
            SetExtension(0f);
            measuredText = null;
            return;
        }
        var face = body.font.faceInfo;
        float row = Mathf.Max(1f, MinSize * face.lineHeight * face.scale / Mathf.Max(1f, face.pointSize));
        // Limit the extra space to one original panel height and the free space
        // below the open build menu (or the top edge of the HUD).
        var ceiling = (RectTransform)panel.parent;
        float edge = ceiling.rect.yMax;
        if (menu && menu!.gameObject.activeInHierarchy)
        {
            ceiling = menu;
            edge = menu.rect.yMin - 4f;
        }
        float available = panel.InverseTransformPoint(ceiling.TransformPoint(new Vector3(0f, edge))).y - panel.rect.yMax + extension;
        float limit = Mathf.Min(panel.rect.height - extension, available);
        int rows = Mathf.Max(0, Mathf.FloorToInt((limit + 0.001f) / row));
        if (measuredText == body.text && (size - nativeSize).sqrMagnitude < 0.0001f && Mathf.Approximately(groupHeight, measuredGroupHeight) &&
            rows == measuredLimit && font == body.font && sprites == body.spriteAsset && margin == body.margin) return;
        measuredText = body.text;
        nativeSize = size;
        measuredGroupHeight = groupHeight;
        measuredLimit = rows;
        font = body.font;
        sprites = body.spriteAsset;
        margin = body.margin;

        SetExtension(0f);
        if (string.IsNullOrEmpty(measuredText)) return;
        body.ForceMeshUpdate();
        if (!Overflows() || rows == 0) return;

        // Let TMP measure the localized glyphs and inline key sprites. Find the
        // fewest extra rows first, then let auto-sizing use that space.
        int low = 1, high = rows;
        while (low < high)
        {
            int middle = (low + high) / 2;
            SetExtension(middle * row);
            body.ForceMeshUpdate();
            if (Overflows()) low = middle + 1;
            else high = middle;
        }
        SetExtension(low * row);
        body.ForceMeshUpdate();
    }

    private bool Overflows() => body.isTextOverflowing || body.isTextTruncated;

    private void SetExtension(float height)
    {
        if (height == extension) return;
        panel.offsetMax += new Vector2(0f, height - extension);
        // Extend the lower anchor in parent units. Infinity Hammer restores
        // offsetMin on every refresh and uses it to size its own tool descriptions.
        float shift = height == 0f ? 0f : height / group.rect.height;
        body.rectTransform.anchorMin += new Vector2(0f, anchorShift - shift);
        anchorShift = shift;
        extension = height;
    }

    [HarmonyPatch(typeof(Hud), "OnDestroy")]
    private static class HudDestroyed { private static void Prefix() => Clear(); }

    internal static void Clear()
    {
        if (current is not { } view) return;
        current = null;
        if (!view.body || !view.panel) return;
        view.SetExtension(0f);
        view.body.overflowMode = view.originalOverflow;
        view.body.fontSizeMin = view.originalMin;
        view.body.fontSizeMax = view.originalMax;
        view.body.enableAutoSizing = view.originalAuto;
        if (!view.originalAuto) view.body.fontSize = view.originalSize;
    }
}
