using Comfort.Common;
using EFT.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PulchraCompanion
{
    /// <summary>The box and words under her model on the confirmation screen: whether she goes into the raid.</summary>
    internal class TakeAlongSwitch : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
    {
        private const float Height = 34f;
        private const float BoxSize = 20f;
        private const float Gap = 8f;

        private static readonly Color Normal = new Color(0.773f, 0.765f, 0.698f);
        private static readonly Color Off = new Color(0.5f, 0.5f, 0.47f);

        private Image _frame;
        private Image _mark;
        private TMP_Text _label;
        private string _text;
        private bool _hovered;

        /// <summary>Font and size are those of the player's name there.</summary>
        public static TakeAlongSwitch Create(Transform parent, TMP_Text like)
        {
            var root = new GameObject("PulchraTakeAlong", typeof(RectTransform), typeof(LayoutElement), typeof(Image));
            root.SetActive(false);
            root.transform.SetParent(parent, false);
            root.layer = parent.gameObject.layer;
            root.GetComponent<LayoutElement>().ignoreLayout = true;
            // Unseen, for the clicks: the whole switch takes them.
            root.GetComponent<Image>().color = Color.clear;
            Center((RectTransform)root.transform);
            var made = root.AddComponent<TakeAlongSwitch>();

            made._frame = Box(root.transform, BoxSize);
            Box(made._frame.transform, BoxSize - 3f).color = new Color(0.06f, 0.06f, 0.06f);
            made._mark = Box(made._frame.transform, BoxSize - 9f);

            var label = new GameObject("Label", typeof(RectTransform));
            label.transform.SetParent(root.transform, false);
            var text = label.AddComponent<TextMeshProUGUI>();
            if (like != null)
            {
                text.font = like.font;
                text.fontSize = like.fontSize;
            }
            else
            {
                text.fontSize = 20f;
            }
            text.enableWordWrapping = false;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.raycastTarget = false;
            made._label = text;
            return made;
        }

        private static Image Box(Transform parent, float size)
        {
            var box = new GameObject("Box", typeof(RectTransform), typeof(Image));
            box.transform.SetParent(parent, false);
            var rect = (RectTransform)box.transform;
            Center(rect);
            rect.sizeDelta = new Vector2(size, size);
            var image = box.GetComponent<Image>();
            image.raycastTarget = false;
            return image;
        }

        private static void Center(RectTransform rect)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        }

        private void OnEnable()
        {
            _hovered = false;
        }

        private void Update()
        {
            string text = Loc.T("take_along");
            if (text != _text)
            {
                _text = text;
                _label.text = text;
                float words = _label.GetPreferredValues(text).x;
                float width = BoxSize + Gap + words;
                ((RectTransform)transform).sizeDelta = new Vector2(width + 16f, Height);
                _frame.rectTransform.anchoredPosition = new Vector2((BoxSize - width) / 2f, 0f);
                RectTransform rect = _label.rectTransform;
                Center(rect);
                rect.sizeDelta = new Vector2(words + 2f, Height);
                rect.anchoredPosition = new Vector2((width - words) / 2f, 0f);
            }
            bool on = Plugin.TakeAlong.Value;
            Color color = _hovered ? Color.white : on ? Normal : Off;
            _frame.color = color;
            _mark.color = color;
            _label.color = color;
            _mark.enabled = on;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left)
            {
                return;
            }
            Plugin.TakeAlong.Value = !Plugin.TakeAlong.Value;
            Plugin.Log.LogInfo($"Menu: she is {(Plugin.TakeAlong.Value ? "taken" : "not taken")} into the raid");
            Singleton<GUISounds>.Instance?.PlayUISound(EUISoundType.MenuCheckBox);
        }

        public void OnPointerEnter(PointerEventData eventData) => _hovered = true;

        public void OnPointerExit(PointerEventData eventData) => _hovered = false;
    }
}
