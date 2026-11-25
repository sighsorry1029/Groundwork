using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Groundwork;

// Page the native, already localized text. Keeping the original TMP preserves
// rich text, key sprites, masking, and other mods' references to the HUD.
internal sealed class PieceDescriptionPager
{
    private static PieceDescriptionPager? current;
    private static Piece? pinned, selectedWhenPinned;
    private readonly TMP_Text body;
    private readonly bool originalAuto;
    private readonly float originalSize;
    private readonly Vector4 originalMargin;
    private readonly TextOverflowModes originalOverflow;
    private readonly int originalPage;
    private RectTransform? track, thumb;
    private string? content;
    private Piece? displayed;
    private TMP_FontAsset? font;
    private Vector2 dimensions;
    private int pages, wheelFrame = -1;
    private EventSystem? events;
    private PointerEventData? pointer;
    private readonly List<RaycastResult> hits = new();

    private static bool Enabled => GroundworkPlugin.Settings.General.ScrollPieceDescriptions.Value == GroundworkPlugin.Toggle.On;

    private PieceDescriptionPager(TMP_Text text)
    {
        body = text;
        originalAuto = text.enableAutoSizing;
        originalSize = text.fontSize;
        originalMargin = text.margin;
        originalOverflow = text.overflowMode;
        originalPage = text.pageToDisplay;
        text.enableAutoSizing = false;
        text.fontSize = 14f;
        text.overflowMode = TextOverflowModes.Page;
    }

    internal static void ChooseDisplay(Piece? hovered, ref Piece? piece)
    {
        if (!Enabled || !Hud.InBuildUi() || !ZCursor.IsVisible || !Player.m_localPlayer)
        {
            ForgetHover();
            return;
        }
        // Vanilla clears its hover as soon as the mouse leaves the icon. Keep
        // only the displayed details while the reader crosses to the description.
        if (hovered && hovered == piece)
        {
            pinned = hovered;
            selectedWhenPinned = Player.m_localPlayer.GetSelectedPiece();
        }
        else if (pinned && current is { pages: > 1 } pager && pinned == pager.displayed && piece == selectedWhenPinned &&
                 Player.m_localPlayer.IsPieceAvailable(pinned))
            piece = pinned;
        else ForgetHover();
    }

    internal static void Show(Hud hud, Piece? piece)
    {
        var text = hud.m_pieceDescription;
        if (!Enabled || !text || (current != null && current.body != text)) Clear();
        if (!Enabled || !text || !text.isActiveAndEnabled) return;
        current ??= new PieceDescriptionPager(text);
        current.Measure(piece);
    }

    private void Measure(Piece? piece)
    {
        var size = body.rectTransform.rect.size;
        if (content == body.text && displayed == piece && size == dimensions && font == body.font) return;
        content = body.text;
        displayed = piece;
        dimensions = size;
        font = body.font;
        body.pageToDisplay = 1;
        body.margin = originalMargin;
        pages = 0;
        if (!string.IsNullOrEmpty(content))
        {
            body.ForceMeshUpdate();
            pages = body.textInfo.pageCount;
        }
        if (pages > 1)
        {
            var margin = originalMargin;
            margin.z += 5f;
            body.margin = margin;
            body.ForceMeshUpdate();
            pages = body.textInfo.pageCount;
            if (!track)
            {
                track = MakeBar("Groundwork_DescriptionScroll", body.rectTransform, new Color(0.12f, 0.09f, 0.05f, 0.8f));
                track.anchorMin = new Vector2(1f, 0f);
                track.anchorMax = Vector2.one;
                track.pivot = new Vector2(1f, 0.5f);
                track.sizeDelta = new Vector2(2f, 0f);
                track.anchoredPosition = Vector2.zero;
                thumb = MakeBar("Page", track, new Color(1f, 0.77f, 0.35f));
            }
            UpdateThumb();
        }
        if (track) track!.gameObject.SetActive(pages > 1);
    }

    private static RectTransform MakeBar(string name, RectTransform parent, Color color)
    {
        var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        image.transform.SetParent(parent, false);
        image.color = color;
        image.raycastTarget = false;
        return image.rectTransform;
    }

    private void UpdateThumb()
    {
        float top = 1f - (body.pageToDisplay - 1f) / pages;
        thumb!.anchorMin = new Vector2(0f, top - 1f / pages);
        thumb.anchorMax = new Vector2(1f, top);
        thumb.offsetMin = thumb.offsetMax = Vector2.zero;
    }

    internal static void PollWheel()
    {
        if (current == null) return;
        if (!Enabled || !current.body) { Clear(); return; }
        if (!current.body.isActiveAndEnabled)
        {
            current.content = null;
            ForgetHover();
            return;
        }
        if (current.pages > 1 && Mouse.current is { } mouse)
            ConsumeWheel(mouse.scroll.ReadValue().y);
    }

    internal static bool ConsumeWheel(float delta)
    {
        if (delta == 0f || current is not { pages: > 1 } view || !Enabled || !view.body || !view.body.isActiveAndEnabled)
            return false;
        if (view.wheelFrame == Time.frameCount) return true;
        if (!ZCursor.IsVisible || ZCursor.LockState == CursorLockMode.Locked || UnifiedPopup.IsVisible() ||
            Mouse.current == null || !view.OwnsPointer(Mouse.current.position.ReadValue())) return false;
        view.wheelFrame = Time.frameCount;
        view.TurnPage(delta);
        return true;
    }

    private void TurnPage(float delta)
    {
        body.pageToDisplay = Mathf.Clamp(body.pageToDisplay + (delta < 0 ? 1 : -1), 1, pages);
        UpdateThumb();
    }

    private bool OwnsPointer(Vector2 position)
    {
        var canvas = body.canvas;
        if (!canvas || !RectTransformUtility.RectangleContainsScreenPoint(body.rectTransform, position,
                canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera)) return false;
        var system = EventSystem.current;
        if (!system) return false;
        if (events != system || pointer == null) { events = system; pointer = new PointerEventData(system); }
        pointer.Reset();
        pointer.position = position;
        // Query the actual stacking order without intercepting clicks or inventory drops.
        bool originalRaycast = body.raycastTarget;
        try
        {
            body.raycastTarget = true;
            system.RaycastAll(pointer, hits);
            var drop = InventoryGui.instance ? InventoryGui.instance.m_dropButton : null;
            var hover = Hud.instance ? Hud.instance.m_hoverName : null;
            foreach (var hit in hits)
            {
                if (hit.gameObject == body.gameObject) return true;
                // TMP renders fallback fonts and key sprites on child graphics.
                if (hit.gameObject.transform.parent == body.transform && hit.gameObject.TryGetComponent<TMP_SubMeshUI>(out _)) return true;
                if (drop && hit.gameObject == drop.gameObject || hover && hit.gameObject == hover.gameObject && string.IsNullOrEmpty(hover.text)) continue;
                return false;
            }
            return false;
        }
        finally { body.raycastTarget = originalRaycast; hits.Clear(); }
    }

    [HarmonyPatch(typeof(BuildUi), "UpdatePieceButtons")]
    private static class MenuRebuilt { private static void Prefix() => ForgetHover(); }

    [HarmonyPatch(typeof(BuildUi), "UpdateSearch")]
    private static class SearchChanged { private static void Prefix() => ForgetHover(); }

    [HarmonyPatch(typeof(BuildUi), nameof(BuildUi.Close))]
    private static class MenuClosed
    {
        private static void Prefix()
        {
            ForgetHover();
            if (current != null) current.content = null;
        }
    }

    private static void ForgetHover() { pinned = selectedWhenPinned = null; }

    [HarmonyPatch(typeof(Hud), "OnDestroy")]
    private static class HudDestroyed { private static void Prefix() => Clear(); }

    internal static void Clear()
    {
        ForgetHover();
        if (current is not { } view) return;
        current = null;
        if (view.body)
        {
            view.body.margin = view.originalMargin;
            view.body.overflowMode = view.originalOverflow;
            view.body.pageToDisplay = view.originalPage;
            view.body.fontSize = view.originalSize;
            view.body.enableAutoSizing = view.originalAuto;
        }
        if (view.track) Object.Destroy(view.track!.gameObject);
    }
}
