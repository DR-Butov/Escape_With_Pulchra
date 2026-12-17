using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PulchraCompanion
{
    /// <summary>
    /// A "ЗДОРОВЬЕ" tab beside the "ДОБЫЧА" header of her inventory, laid out like the PMC's own health screen.
    /// Drawn over the game's screen and anchored to that header, so it follows the UI scale. "ЗДОРОВЬЕ" opens it
    /// and "ДОБЫЧА" returns.
    /// </summary>
    internal class CompanionHealthTab : MonoBehaviour
    {
        private const float RefreshIntervalSeconds = 0.5f;
        private const float MinPanelWidth = 460f;
        private const float MinPanelHeight = 640f;
        private const float TabTextPadding = 18f;
        private const float TabGap = 2f;
        private const float SmallCorner = 5f;
        private const float BarHeightShare = 0.42f;
        private const float BodyLayoutShare = 0.78f;
        private const float DangerShare = 0.25f;
        private const float WarningShare = 0.5f;
        private const int CornerTextureSize = 32;

        /// <summary>Where the player can see her medicine. The bot generator also fills her secure container, which is hidden.</summary>
        private static readonly EquipmentSlot[] VisibleCarrySlots = { EquipmentSlot.TacticalVest, EquipmentSlot.Backpack, EquipmentSlot.Pockets };

        private static readonly Color PanelColor = new Color(0.05f, 0.06f, 0.06f, 1f);
        private static readonly Color TabColor = new Color(0.1f, 0.11f, 0.12f, 1f);
        private static readonly Color ActiveTabColor = new Color(0.2f, 0.22f, 0.23f, 1f);
        private static readonly Color LabelColor = new Color(0.1f, 0.11f, 0.12f, 1f);
        private static readonly Color BarBackColor = new Color(0.02f, 0.03f, 0.03f, 1f);
        private static readonly Color GoodColor = new Color(0f, 0.52f, 0.05f, 1f);
        private static readonly Color WarningColor = new Color(0.75f, 0.55f, 0f, 1f);
        private static readonly Color DangerColor = new Color(0.7f, 0.08f, 0.05f, 1f);
        private static readonly Color DestroyedColor = new Color(0.25f, 0.05f, 0.05f, 1f);
        private static readonly Color TotalColor = new Color(0.65f, 0.85f, 0.15f, 1f);
        private static readonly Color MutedColor = new Color(0.55f, 0.57f, 0.57f, 1f);
        private static readonly Color AccentColor = new Color(1f, 0.87f, 0.75f, 1f);

        /// <summary>Where each part sits, as shares of the layout area, matching the PMC's health screen.</summary>
        private static readonly (EBodyPart Part, string Name, float X, float Y)[] BodyParts =
        {
            // Head, chest and stomach moved onto her silhouette as the user marked (2026-11-16).
            (EBodyPart.Head, "part_head", 0.42f, 0.08f),
            (EBodyPart.Chest, "part_chest", 0.42f, 0.30f),
            (EBodyPart.RightArm, "part_right_arm", 0.12f, 0.40f),
            (EBodyPart.Stomach, "part_stomach", 0.42f, 0.46f),
            (EBodyPart.LeftArm, "part_left_arm", 0.72f, 0.40f),
            (EBodyPart.RightLeg, "part_right_leg", 0.20f, 0.68f),
            (EBodyPart.LeftLeg, "part_left_leg", 0.63f, 0.68f)
        };

        private const float PartWidthShare = 0.235f;
        private const float PartHeightShare = 0.075f; // reduced at the user's request after seeing it in game

        private class PartView
        {
            public string Name;
            public float X;
            public float Y;
            public float Current;
            public float Maximum;
            public bool Destroyed;
            public string Wounds = "";
        }

        /// <summary>Set while the shared inventory is open.</summary>
        public static bool ScreenOpen { get; set; }

        private bool _showHealth;
        private bool _medicineLogged;
        private bool _areaLogged;
        private ScrollRect _scroll;
        private ComplexStashPanel _panel;
        private float _nextRefreshAt;
        private float _total;
        private float _totalMaximum;
        private readonly List<PartView> _parts = new List<PartView>();
        private readonly List<string> _needs = new List<string>();
        private string _carried = "";
        private CanvasGroup _blocker;
        private bool _savedBlocksRaycasts;
        private bool _savedInteractable;
        private GUIStyle _tabStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _valueStyle;
        private GUIStyle _woundStyle;
        private GUIStyle _totalStyle;
        private GUIStyle _totalMaximumStyle;
        private GUIStyle _titleStyle;
        private GUIStyle _textStyle;
        private Texture2D _white;
        private Texture2D _tabShape;
        private Texture2D _labelShape;
        private float _nextPanelSearchAt;

        private void Update()
        {
            if (!ScreenOpen)
            {
                BlockInventory(false);
                _showHealth = false;
                _medicineLogged = false;
                _areaLogged = false;
                _scroll = null;
                _panel = null;
                return;
            }
            if (_panel == null || !_panel.isActiveAndEnabled)
            {
                _scroll = null;
                _panel = null;
                if (Time.unscaledTime >= _nextPanelSearchAt)
                {
                    _nextPanelSearchAt = Time.unscaledTime + 0.25f;
                    _panel = Resources.FindObjectsOfTypeAll<ComplexStashPanel>().FirstOrDefault(p => p.isActiveAndEnabled);
                }
            }
            BlockInventory(_showHealth && Companion.IsAlive && _panel != null && _panel.isActiveAndEnabled);
            if (_showHealth && Time.time >= _nextRefreshAt && Companion.IsAlive)
            {
                _nextRefreshAt = Time.time + RefreshIntervalSeconds;
                Refresh(Companion.Bot.GetPlayer);
            }
        }

        /// <summary>Stops clicks, drags and scrolling from reaching her inventory under the health view.</summary>
        private void BlockInventory(bool block)
        {
            if (_blocker != null && (!block || _blocker.gameObject != _panel.gameObject))
            {
                _blocker.blocksRaycasts = _savedBlocksRaycasts;
                _blocker.interactable = _savedInteractable;
                _blocker = null;
            }
            if (block && _blocker == null)
            {
                _blocker = _panel.GetComponent<CanvasGroup>();
                if (_blocker == null)
                {
                    _blocker = _panel.gameObject.AddComponent<CanvasGroup>();
                }
                _savedBlocksRaycasts = _blocker.blocksRaycasts;
                _savedInteractable = _blocker.interactable;
                _blocker.blocksRaycasts = false;
                _blocker.interactable = false;
            }
        }

        private void OnGUI()
        {
            if (!ScreenOpen || !Companion.IsAlive || _panel == null || _panel._complexGridName == null)
            {
                return;
            }
            EnsureStyles();

            TMP_Text lootLabel = _panel._complexGridName;
            Rect lootTab = ScreenRect((RectTransform)lootLabel.transform.parent);
            float scale = lootTab.height / ((RectTransform)lootLabel.transform.parent).rect.height;
            _tabStyle.fontSize = Mathf.Max(8, Mathf.RoundToInt(lootLabel.fontSize * scale));
            _tabStyle.normal.textColor = _showHealth ? Color.white : lootLabel.color;

            float tabWidth = _tabStyle.CalcSize(new GUIContent(Loc.T("tab_health"))).x + TabTextPadding;
            var healthTab = new Rect(lootTab.xMax + TabGap, lootTab.y, tabWidth, lootTab.height);
            GUI.color = _showHealth ? ActiveTabColor : TabColor;
            GUI.DrawTexture(healthTab, _tabShape);
            GUI.color = Color.white;
            if (GUI.Button(healthTab, Loc.T("tab_health"), _tabStyle) && !_showHealth)
            {
                _showHealth = true;
                _nextRefreshAt = 0f;
            }

            if (_showHealth)
            {
                // Only this tab's own header returns to the loot view.
                if (GUI.Button(lootTab, GUIContent.none, GUIStyle.none))
                {
                    _showHealth = false;
                    return;
                }
                DrawHealth(lootTab);
            }
        }

        private void DrawHealth(Rect lootTab)
        {
            Rect area = HealthArea(lootTab);
            Fill(area, PanelColor);

            var layout = new Rect(area.x, area.y, area.width, area.height * BodyLayoutShare);
            // Her silhouette (the user's picture) behind the parts, as the PMC's health screen has his.
            UiImages.DrawFitted(UiImages.HealthSilhouette, new Rect(layout.x, layout.y + layout.height * 0.04f, layout.width, layout.height * 0.84f));
            foreach (PartView part in _parts)
            {
                DrawPart(part, layout);
            }
            DrawTotal(new Rect(area.x, layout.yMax - layout.height * 0.1f, area.width, layout.height * 0.1f));
            DrawNotes(new Rect(area.x + 14f, layout.yMax + 4f, area.width - 28f, area.height - layout.height - 8f));
        }

        /// <summary>Her inventory's frame, scrollbar included, from just below the tabs.</summary>
        private Rect HealthArea(Rect lootTab)
        {
            if (_scroll == null)
            {
                _scroll = _panel._lootPanel.GetComponentInParent<ScrollRect>();
            }
            if (_scroll == null)
            {
                return new Rect(lootTab.x, lootTab.yMax, MinPanelWidth, MinPanelHeight);
            }
            Rect frame = ScreenRect((RectTransform)_scroll.transform);
            float xMin = frame.xMin;
            float xMax = frame.xMax;
            float yMax = frame.yMax;
            if (_scroll.verticalScrollbar != null)
            {
                Rect bar = ScreenRect((RectTransform)_scroll.verticalScrollbar.transform);
                xMin = Mathf.Min(xMin, bar.xMin);
                xMax = Mathf.Max(xMax, bar.xMax);
                yMax = Mathf.Max(yMax, bar.yMax);
            }
            if (!_areaLogged)
            {
                _areaLogged = true;
                Plugin.Log.LogInfo($"Health tab: frame {_scroll.name} x {xMin:F0}..{xMax:F0} y {lootTab.yMax:F0}..{yMax:F0}, tab {lootTab}, screen {Screen.width}x{Screen.height}");
            }
            return Rect.MinMaxRect(xMin, lootTab.yMax, xMax, yMax);
        }

        private void DrawPart(PartView part, Rect layout)
        {
            float width = layout.width * PartWidthShare;
            float height = layout.height * PartHeightShare;
            float barHeight = height * BarHeightShare;
            float x = layout.x + layout.width * part.X;
            float y = layout.y + layout.height * part.Y;

            var label = new Rect(x, y, width, height - barHeight);
            GUI.color = LabelColor;
            GUI.DrawTexture(label, _labelShape);
            GUI.color = Color.white;
            GUI.Label(label, part.Name, _labelStyle);

            var bar = new Rect(x, label.yMax, width, barHeight);
            Fill(bar, BarBackColor);
            float share = part.Maximum > 0f ? Mathf.Clamp01(part.Current / part.Maximum) : 0f;
            if (part.Destroyed)
            {
                Fill(Inset(bar, 2f), DestroyedColor);
            }
            else
            {
                Rect inner = Inset(bar, 2f);
                inner.width *= share;
                Fill(inner, share <= DangerShare ? DangerColor : share <= WarningShare ? WarningColor : GoodColor);
            }
            GUI.Label(bar, $"{Mathf.RoundToInt(part.Current)}/{Mathf.RoundToInt(part.Maximum)}", _valueStyle);

            if (part.Wounds.Length > 0)
            {
                GUI.Label(new Rect(x, bar.yMax, width, barHeight * 2f), part.Wounds, _woundStyle);
            }
        }

        private void DrawTotal(Rect row)
        {
            string current = Mathf.RoundToInt(_total).ToString();
            string maximum = "/" + Mathf.RoundToInt(_totalMaximum);
            float currentWidth = _totalStyle.CalcSize(new GUIContent(current)).x;
            float maximumWidth = _totalMaximumStyle.CalcSize(new GUIContent(maximum)).x;
            float x = row.x + (row.width - currentWidth - maximumWidth) / 2f;
            GUI.Label(new Rect(x, row.y, currentWidth, row.height), current, _totalStyle);
            GUI.Label(new Rect(x + currentWidth, row.y, maximumWidth, row.height), maximum, _totalMaximumStyle);
        }

        private void DrawNotes(Rect area)
        {
            const float lineHeight = 21f;
            float y = area.y;
            GUI.Label(new Rect(area.x, y, area.width, lineHeight), Loc.T("give_title"), _titleStyle);
            y += lineHeight;
            foreach (string need in _needs)
            {
                GUI.Label(new Rect(area.x, y, area.width, lineHeight), need, _textStyle);
                y += lineHeight;
            }
            GUI.Label(new Rect(area.x, y, area.width, lineHeight), Loc.T("carried_title"), _titleStyle);
            y += lineHeight;
            GUI.Label(new Rect(area.x, y, area.width, Mathf.Max(lineHeight, area.yMax - y)), _carried, _textStyle);
        }

        private void Refresh(Player her)
        {
            IHealthController health = her.HealthController;
            _parts.Clear();
            _needs.Clear();
            _total = 0f;
            _totalMaximum = 0f;
            bool lightBleeding = false;
            bool heavyBleeding = false;
            bool fracture = false;
            bool destroyed = false;
            bool wounded = false;
            foreach ((EBodyPart part, string name, float x, float y) in BodyParts)
            {
                var value = health.GetBodyPartHealth(part);
                var view = new PartView { Name = Loc.T(name), X = x, Y = y, Current = value.Current, Maximum = value.Maximum };
                var wounds = new List<string>();
                if (health.IsBodyPartDestroyed(part))
                {
                    view.Destroyed = true;
                    destroyed = true;
                    wounds.Add(Loc.T("wound_destroyed"));
                }
                if (health.FindActiveEffect<IHeavyBleeding>(part) != null)
                {
                    heavyBleeding = true;
                    wounds.Add(Loc.T("wound_heavy_bleeding"));
                }
                if (health.FindActiveEffect<ILightBleeding>(part) != null)
                {
                    lightBleeding = true;
                    wounds.Add(Loc.T("wound_light_bleeding"));
                }
                if (health.FindActiveEffect<IFracture>(part) != null)
                {
                    fracture = true;
                    wounds.Add(Loc.T("wound_fracture"));
                }
                view.Wounds = string.Join(", ", wounds);
                _parts.Add(view);
                // As she treats it: a part under 85 % of its maximum.
                wounded |= value.Maximum > 0f && value.Current / value.Maximum < CompanionMeds.HealBelowShare;
                _total += value.Current;
                _totalMaximum += value.Maximum;
            }

            // Only what she has nothing for: what she carries she uses herself (user, 2026-11-28: a medical kit asked for
            // while one was in her pockets).
            if (heavyBleeding && !CompanionMeds.Carries(her, EDamageEffectType.HeavyBleeding))
            {
                _needs.Add(Loc.T("need_heavy_bleeding"));
            }
            if (lightBleeding && !CompanionMeds.Carries(her, EDamageEffectType.LightBleeding))
            {
                _needs.Add(Loc.T("need_light_bleeding"));
            }
            if (fracture && !CompanionMeds.Carries(her, EDamageEffectType.Fracture))
            {
                _needs.Add(Loc.T("need_fracture"));
            }
            if (destroyed && !CompanionMeds.Carries(her, EDamageEffectType.DestroyedPart))
            {
                _needs.Add(Loc.T("need_destroyed"));
            }
            if (wounded && !destroyed && !CompanionMeds.Carries(her, null))
            {
                _needs.Add(Loc.T("need_health"));
            }
            if (_needs.Count == 0)
            {
                _needs.Add(Loc.T("need_nothing"));
            }

            InventoryEquipment equipment = her.InventoryController.Inventory.Equipment;
            LogMedicineOnce(equipment);
            IEnumerable<string> groups = VisibleCarrySlots
                .SelectMany(slot => MedicineIn(equipment, slot))
                .GroupBy(item => item.ShortName.Localized())
                .Select(group => group.Count() > 1 ? $"{group.Key} x{group.Count()}" : group.Key);
            string carried = string.Join(", ", groups);
            _carried = carried.Length > 0 ? carried : Loc.T("none");
        }

        private static IEnumerable<Meds> MedicineIn(InventoryEquipment equipment, EquipmentSlot slot)
        {
            Item container = equipment.GetSlot(slot)?.ContainedItem;
            return container != null ? container.GetAllItems().OfType<Meds>() : Enumerable.Empty<Meds>();
        }

        private void LogMedicineOnce(InventoryEquipment equipment)
        {
            if (_medicineLogged)
            {
                return;
            }
            _medicineLogged = true;
            string counts = string.Join(", ", VisibleCarrySlots.Append(EquipmentSlot.SecuredContainer)
                .Select(slot => $"{slot}={MedicineIn(equipment, slot).Count()}"));
            Plugin.Log.LogInfo($"Health tab: medicine by slot: {counts}");
        }

        private void Fill(Rect rect, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(rect, _white);
            GUI.color = Color.white;
        }

        private static Rect Inset(Rect rect, float by) =>
            new Rect(rect.x + by, rect.y + by, rect.width - by * 2f, rect.height - by * 2f);

        /// <summary>An interface element's rectangle in IMGUI coordinates, whatever canvas it sits on.</summary>
        private static Rect ScreenRect(RectTransform element)
        {
            Canvas canvas = element.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.rootCanvas.worldCamera : null;
            var corners = new Vector3[4];
            element.GetWorldCorners(corners);
            Vector2 min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
            Vector2 max = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
            return new Rect(min.x, Screen.height - max.y, max.x - min.x, max.y - min.y);
        }

        private void EnsureStyles()
        {
            if (_tabStyle != null)
            {
                return;
            }
            _white = Texture2D.whiteTexture;
            _tabShape = CutCornerTexture(SmallCorner);
            _labelShape = CutCornerTexture(SmallCorner * 2f);
            GUIStyle label = GUI.skin.label;
            _tabStyle = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter };
            _labelStyle = new GUIStyle(label) { alignment = TextAnchor.MiddleLeft, fontSize = 13, padding = new RectOffset(5, 2, 0, 0), normal = { textColor = new Color(0.82f, 0.84f, 0.84f) } };
            _valueStyle = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter, fontSize = 12, normal = { textColor = Color.white } };
            _woundStyle = new GUIStyle(label) { alignment = TextAnchor.UpperCenter, fontSize = 12, wordWrap = true, normal = { textColor = new Color(1f, 0.45f, 0.35f) } };
            _totalStyle = new GUIStyle(label) { alignment = TextAnchor.MiddleRight, fontSize = 34, normal = { textColor = TotalColor } };
            _totalMaximumStyle = new GUIStyle(label) { alignment = TextAnchor.MiddleLeft, fontSize = 20, normal = { textColor = MutedColor } };
            _titleStyle = new GUIStyle(label) { fontStyle = FontStyle.Bold, fontSize = 14, normal = { textColor = AccentColor } };
            _textStyle = new GUIStyle(label) { fontSize = 14, wordWrap = true, normal = { textColor = Color.white } };
        }

        /// <summary>A white rectangle with its top right corner cut, tinted when drawn, like the game's labels.</summary>
        private static Texture2D CutCornerTexture(float corner)
        {
            var texture = new Texture2D(CornerTextureSize, CornerTextureSize) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < CornerTextureSize; y++)
            {
                for (int x = 0; x < CornerTextureSize; x++)
                {
                    bool cut = (CornerTextureSize - 1 - x) + (CornerTextureSize - 1 - y) < corner;
                    texture.SetPixel(x, y, cut ? Color.clear : Color.white);
                }
            }
            texture.Apply();
            return texture;
        }
    }
}
