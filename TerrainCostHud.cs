using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Groundwork;

// Keep the full list in a HUD-owned row. Vanilla and chest mods see the selected
// singleton bill, including the normal crafting-station slot immediately after it.
internal sealed class TerrainCostHud : MonoBehaviour
{
    private sealed class Card(RectTransform rect)
    {
        internal readonly RectTransform Rect = rect;
        internal readonly Image Icon = rect.Find("res_icon").GetComponent<Image>();
        internal readonly TMP_Text Name = rect.Find("res_name").GetComponent<TMP_Text>();
        internal readonly TMP_Text Amount = rect.Find("res_amount").GetComponent<TMP_Text>();
        internal readonly UITooltip Tip = rect.GetComponent<UITooltip>();
    }

    private static TerrainCostHud? instance;
    private readonly List<Card> cards = new();
    private readonly List<TMP_Text> separators = new();
    private RectTransform area = null!, frame = null!;
    private GameObject template = null!;
    private CanvasGroup native = null!;
    private bool addedGroup, visible, nativeRaycasts;
    private float nativeAlpha;
    private TerrainAlternativeCost? displayed;
    private int lastRevision;
    private string? lastLanguage;
    private bool lastFree, lastStation;
    private Card? nativeStation;
    private Vector2 lastSize;

    internal static void Show(Hud hud, Piece? piece)
    {
        var cost = TerrainToolRangeSystem.AlternativesFor(piece);
        var slots = hud.m_requirementItems;
        if (cost == null || cost.Rows.Length == 0 || slots.Length == 0 || !slots[0] || !Player.m_localPlayer)
        {
            if (instance) instance!.Hide();
            return;
        }
        var parent = (RectTransform)slots[0].transform.parent;
        if (!instance || !instance!.native || instance.native.transform != parent)
        {
            Clear();
            var root = new GameObject("Groundwork_TerrainAlternatives", typeof(RectTransform));
            root.transform.SetParent(parent.parent, false);
            root.transform.SetSiblingIndex(parent.GetSiblingIndex() + 1);
            instance = root.AddComponent<TerrainCostHud>();
            instance.area = (RectTransform)root.transform;
            instance.template = slots[0];
            instance.native = parent.GetComponent<CanvasGroup>();
            if (!instance.native)
            {
                instance.native = parent.gameObject.AddComponent<CanvasGroup>();
                instance.addedGroup = true;
            }
        }
        instance!.Draw(piece!, cost, slots);
    }

    private void Draw(Piece piece, TerrainAlternativeCost cost, GameObject[] slots)
    {
        var layout = (RectTransform)native.transform;
        if (!layout.gameObject.activeInHierarchy) { Hide(); return; }
        if (!visible)
        {
            nativeAlpha = native.alpha;
            nativeRaycasts = native.blocksRaycasts;
            native.alpha = 0f;
            native.blocksRaycasts = false;
            gameObject.SetActive(true);
            visible = true;
        }
        bool free = TerrainAlternativeCost.Free(Player.m_localPlayer, piece);
        string language = Localization.instance.GetSelectedLanguage();
        // The native station row also reflects range and can flash; copy it live.
        bool station = piece.m_craftingStation && slots.Length > 1 && slots[1].activeSelf;
        if (station) nativeStation ??= new Card((RectTransform)slots[1].transform);
        if (lastStation == station && displayed == cost && lastRevision == cost.Revision &&
            lastFree == free && lastLanguage == language && lastSize == layout.rect.size &&
            area.anchoredPosition == layout.anchoredPosition && area.localScale == layout.localScale)
        {
            if (station) UpdateStation(cards[cost.Rows.Length]);
            return;
        }
        lastStation = station;
        displayed = cost;
        lastRevision = cost.Revision;
        lastFree = free;
        lastLanguage = language;
        lastSize = layout.rect.size;
        area.anchorMin = layout.anchorMin;
        area.anchorMax = layout.anchorMax;
        area.pivot = layout.pivot;
        area.sizeDelta = layout.sizeDelta;
        area.anchoredPosition = layout.anchoredPosition;
        area.localScale = layout.localScale;
        int n = cost.Rows.Length;
        int count = n + (station ? 1 : 0);
        while (cards.Count < count)
        {
            var rect = (RectTransform)Instantiate(template, area, false).transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 0.5f);
            cards.Add(new Card(rect));
        }
        string word = GroundworkLocalization.Text("groundwork_cost_or", "or");
        while (separators.Count < n - 1)
        {
            var label = Instantiate(cards[0].Amount, area, false);
            label.rectTransform.anchorMin = label.rectTransform.anchorMax = label.rectTransform.pivot = new Vector2(0f, 0.5f);
            label.enableAutoSizing = false;
            label.fontSize = 12f;
            label.alignment = TextAlignmentOptions.Center;
            label.color = Color.white;
            label.raycastTarget = false;
            separators.Add(label);
        }
        float width = ((RectTransform)template.transform).rect.width;
        float gap = n > 1 ? Mathf.Max(20f, separators[0].GetPreferredValues(word).x + 6f) : 0f;
        float scale = Mathf.Min(1f, layout.rect.width / (width * count + gap * (n - 1) + (station ? 2f : 0f)));
        float x = 0f;
        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            card.Rect.gameObject.SetActive(i < count);
            if (i >= count) continue;
            card.Rect.localScale = Vector3.one * scale;
            card.Rect.anchoredPosition = new Vector2(x, 0f);
            if (i < n)
            {
                int index = cost.Selected < 0 || i > cost.Selected ? i : i == 0 ? cost.Selected : i - 1;
                var row = cost.Rows[index];
                var item = row.Bill[0].m_resItem.m_itemData;
                card.Icon.sprite = item.GetIcon();
                card.Icon.color = Color.white;
                card.Name.text = Localization.instance.Localize(row.Name);
                card.Tip.m_text = card.Name.text;
                card.Amount.SetText("{0}/{1}", row.Stock, row.Needed);
                card.Amount.color = !free && row.Stock < row.Needed ? Color.red : Color.white;
            }
            else UpdateStation(card);
            x += width * scale;
            if (i < n - 1)
            {
                var label = separators[i];
                label.gameObject.SetActive(true);
                label.text = word;
                label.rectTransform.sizeDelta = new Vector2(gap, 32f);
                label.rectTransform.localScale = Vector3.one * scale;
                label.rectTransform.anchoredPosition = new Vector2(x, 0f);
                x += gap * scale;
            }
            else x += 2f * scale;
        }
        for (int i = n - 1; i < separators.Count; i++) separators[i].gameObject.SetActive(false);
        if (!frame)
        {
            frame = (RectTransform)new GameObject("Selected cost", typeof(RectTransform)).transform;
            frame.SetParent(cards[0].Rect, false);
            frame.anchorMin = Vector2.zero;
            frame.anchorMax = Vector2.one;
            frame.offsetMin = frame.offsetMax = Vector2.zero;
            Edge(Vector2.zero, Vector2.up, new Vector2(2f, 0f));
            Edge(Vector2.right, Vector2.one, new Vector2(2f, 0f));
            Edge(Vector2.zero, Vector2.right, new Vector2(0f, 2f));
            Edge(Vector2.up, Vector2.one, new Vector2(0f, 2f));
        }
        frame.gameObject.SetActive(cost.Selected >= 0 && !free);
    }

    private void UpdateStation(Card card)
    {
        var original = nativeStation!;
        card.Icon.sprite = original.Icon.sprite;
        card.Icon.color = original.Icon.color;
        card.Name.text = original.Name.text;
        card.Tip.m_text = original.Tip.m_text;
        card.Amount.text = original.Amount.text;
        card.Amount.color = original.Amount.color;
    }

    private void Edge(Vector2 min, Vector2 max, Vector2 thickness)
    {
        var image = new GameObject("Edge", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        image.raycastTarget = false;
        image.color = new Color32(255, 195, 65, 255);
        var rect = image.rectTransform;
        rect.SetParent(frame, false);
        rect.anchorMin = min;
        rect.anchorMax = max;
        rect.pivot = (min + max) * 0.5f;
        rect.sizeDelta = thickness;
        rect.anchoredPosition = Vector2.zero;
    }

    private void Hide()
    {
        if (!visible) return;
        if (native) { native.alpha = nativeAlpha; native.blocksRaycasts = nativeRaycasts; }
        visible = false;
        displayed = null;
        gameObject.SetActive(false);
    }

    private void OnDestroy()
    {
        if (visible && native) { native.alpha = nativeAlpha; native.blocksRaycasts = nativeRaycasts; }
        if (addedGroup && native) Destroy(native);
    }

    internal static void Clear()
    {
        if (instance) { instance!.Hide(); Destroy(instance.gameObject); }
        instance = null;
    }
}
