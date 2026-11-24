using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Groundwork;

internal sealed class CultivatorMenuHint : MonoBehaviour
{
    private static CultivatorMenuHint? _instance;
    private RectTransform _tabs = null!;
    private TextMeshProUGUI _text = null!;
    private Image _icon = null!;
    private bool _dirty, _wild;
    private string? _language;

    [HarmonyPatch(typeof(BuildUi), nameof(BuildUi.OpenBuildMenu))]
    private static class OpenMenu
    {
        private static void Postfix(RectTransform ___m_tabContainer)
        {
            var player = Player.m_localPlayer;
            if (!player || !CultivationSystem.IsUsingCultivator(player) || PlantEverythingCompatSystem.IsActive)
            {
                if (_instance) _instance!.gameObject.SetActive(false);
                return;
            }

            if (!_instance || _instance!._tabs != ___m_tabContainer)
            {
                Clear();
                var header = ___m_tabContainer.parent;
                var template = header.Find("InputHelp/MK hints/Left/Text")?.GetComponent<TMP_Text>();
                if (!template && Hud.instance) template = Hud.instance.m_pieceDescription;
                if (!template || !template.font) return;
                var root = new GameObject("Groundwork_CultivatorMenuHint", typeof(RectTransform));
                root.SetActive(false);
                root.transform.SetParent(header, false);
                _instance = root.AddComponent<CultivatorMenuHint>();
                _instance.Initialize(___m_tabContainer, template);
            }
            _instance.gameObject.SetActive(true);
            _instance.Invalidate();
            _instance.Refresh();
        }
    }

    private void Initialize(RectTransform tabs, TMP_Text template)
    {
        _tabs = tabs;
        var area = (RectTransform)transform;
        area.anchorMin = Vector2.zero;
        area.anchorMax = Vector2.one;
        area.offsetMin = new Vector2(40f, 0f);
        area.offsetMax = new Vector2(-40f, 0f);

        _icon = new GameObject("RemoveKey", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        _icon.transform.SetParent(area, false);
        _icon.raycastTarget = false;
        _icon.preserveAspect = true;
        var iconRect = _icon.rectTransform;
        iconRect.anchorMin = iconRect.anchorMax = iconRect.pivot = new Vector2(0f, 0.5f);
        iconRect.anchoredPosition = Vector2.zero;
        iconRect.sizeDelta = new Vector2(18f, 23f);

        var label = new GameObject("Action", typeof(RectTransform));
        label.transform.SetParent(area, false);
        _text = label.AddComponent<TextMeshProUGUI>();
        _text.font = template.font;
        _text.fontSharedMaterial = template.fontSharedMaterial;
        _text.spriteAsset = template.spriteAsset;
        _text.color = template.color;
        _text.fontSize = 16f;
        _text.alignment = TextAlignmentOptions.MidlineLeft;
        _text.overflowMode = TextOverflowModes.Ellipsis;
        _text.textWrappingMode = TextWrappingModes.NoWrap;
        _text.raycastTarget = false;
        _text.rectTransform.anchorMin = Vector2.zero;
        _text.rectTransform.anchorMax = Vector2.one;
        _text.rectTransform.offsetMax = Vector2.zero;
    }

    private void OnEnable()
    {
        ZInput.OnInputLayoutChanged += Invalidate;
        Invalidate();
    }

    private void OnDisable() => ZInput.OnInputLayoutChanged -= Invalidate;
    private void Invalidate() => _dirty = true;
    private void LateUpdate() => Refresh();

    private void Refresh()
    {
        var player = Player.m_localPlayer;
        if (player && !_tabs.gameObject.activeSelf) CultivationSystem.RefreshNaturalRemovalConfig();
        var tool = player ? player.GetBuildTool() : null;
        if (!tool || _tabs.gameObject.activeSelf || !tool.m_canRemovePieces)
        {
            _text.enabled = _icon.enabled = false;
            _dirty = true;
            return;
        }

        bool wild = CultivationSystem.HasNaturalRemovalTargets;
        string? language = Localization.instance?.GetSelectedLanguage();
        if (!_dirty && _wild == wild && _language == language) return;
        _dirty = false;
        _wild = wild;
        _language = language;

        bool gamepad = ZInput.IsGamepadActive();
        string binding = ZInput.instance.GetBoundKeyString(gamepad ? "JoyRemove" : "Remove", true);
        if (!_icon.sprite && !gamepad && binding == "$button_mouse2" && Minimap.instance && Minimap.instance.m_largeRoot)
        {
            var ping = Minimap.instance.m_largeRoot.transform.Find("KeyHints/keyboard_hints/PingPanel/keyboard_hint");
            var sprite = ping ? ping.GetComponent<Image>()?.sprite : null;
            if (sprite && sprite.name == "mouse3_icon") _icon.sprite = sprite;
        }
        bool showMouse = !gamepad && binding == "$button_mouse2" && _icon.sprite;
        _icon.enabled = showMouse;
        _text.enabled = binding.Length > 0;
        string action = wild
            ? GroundworkLocalization.Text("groundwork_uproot_hint_wild", "Uproot planted forage and some wild forage")
            : GroundworkLocalization.Text("groundwork_uproot_hint", "Uproot planted forage");
        _text.text = showMouse ? action : (Localization.instance?.Localize(binding) ?? binding) + "  " + action;
        float inset = gamepad ? 32f : 0f;
        if (showMouse) inset += 22f;
        _text.rectTransform.offsetMin = new Vector2(inset, 0f);
    }

    internal static void Clear()
    {
        if (_instance)
        {
            _instance!.gameObject.SetActive(false);
            Destroy(_instance.gameObject);
        }
        _instance = null;
    }
}
