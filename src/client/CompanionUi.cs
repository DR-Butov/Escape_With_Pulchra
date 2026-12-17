using System;
using EFT;
using EFT.UI.Screens;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>The order menu and the on-screen list of what she says.</summary>
    internal class CompanionUi : MonoBehaviour
    {
        private const float AutoCloseSeconds = 8f;

        private static readonly (KeyCode Key, string Label, Action Run)[] Commands =
        {
            (KeyCode.Alpha1, "order_1", CompanionOrders.Follow),
            (KeyCode.Alpha2, "order_2", CompanionOrders.Hold),
            (KeyCode.Alpha3, "order_3", CompanionOrders.Scout),
            // "Check that body" is gone from the menu (user, 2026-11-20): "Search this" covers bodies too.
            (KeyCode.Alpha4, "order_4", CompanionOrders.ReportStatus),
            (KeyCode.Alpha5, "order_5", CompanionOrders.LootAimed),
            (KeyCode.Alpha6, "order_6", CompanionOrders.OpenInventory),
            (KeyCode.Alpha7, "order_7", CompanionLoot.ToggleAutoLoot)
        };

        public static bool MenuOpen { get; private set; }

        // The game acts on a number key later than the press: on its release, or a frame or a physics step after.
        private const float KeyKeptSeconds = 0.3f;
        private static KeyCode _keptKey;
        private static float _keptUntil;

        /// <summary>The menu is open, or the key that chose an order is still down or was just let go.</summary>
        public static bool KeepsNumberKeys
        {
            get
            {
                if (MenuOpen)
                {
                    return true;
                }
                if (_keptKey == KeyCode.None)
                {
                    return false;
                }
                if (Input.GetKey(_keptKey))
                {
                    _keptUntil = Time.unscaledTime + KeyKeptSeconds;
                }
                else if (Time.unscaledTime > _keptUntil)
                {
                    _keptKey = KeyCode.None;
                    return false;
                }
                return true;
            }
        }

        private float _openedAt;
        private GUIStyle _messageStyle;
        private GUIStyle _menuStyle;
        private GUIStyle _titleStyle;
        private Texture2D _background;

        private void Update()
        {
            CompanionChat.Update();
            // Asked every frame: the time after a release is counted from the release.
            _ = KeepsNumberKeys;

            BotOwner bot = Companion.Bot;
            bool canOrder = bot != null && !bot.IsDead && Companion.MainPlayer != null
                // Not over the inventory or any other screen: keys typed there are not orders.
                && EftScreenManager.Instance.CheckCurrentScreen(EEftScreenType.BattleUI);
            if (!canOrder)
            {
                MenuOpen = false;
                return;
            }

            if (Input.GetKeyDown(Plugin.MenuKey.Value))
            {
                MenuOpen = !MenuOpen;
                _openedAt = Time.time;
                return;
            }
            if (!MenuOpen)
            {
                return;
            }
            if (Time.time - _openedAt > AutoCloseSeconds)
            {
                MenuOpen = false;
                return;
            }
            foreach ((KeyCode key, string _, Action run) in Commands)
            {
                if (Input.GetKeyDown(key))
                {
                    MenuOpen = false;
                    _keptKey = key;
                    _keptUntil = Time.unscaledTime + KeyKeptSeconds;
                    run();
                    return;
                }
            }
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            EnsureStyles();
            DrawMessages();
            if (MenuOpen)
            {
                DrawMenu();
            }
        }

        private void DrawMessages()
        {
            const float maxWidth = 620f;
            float y = Screen.height * 0.62f;
            foreach (CompanionChat.Message message in CompanionChat.Messages)
            {
                string text = Loc.T("chat_prefix", ("name", Loc.Name)) + message.Text;
                var content = new GUIContent(text);
                // As wide as the line, so a short line does not carry a long empty box (user, 2026-11-28); a long one
                // wraps at the old width.
                float width = Mathf.Min(maxWidth, Mathf.Ceil(_messageStyle.CalcSize(content).x) + 2f);
                float height = _messageStyle.CalcHeight(content, width);
                GUI.DrawTexture(new Rect(24f, y, width, height), _background);
                GUI.Label(new Rect(24f, y, width, height), text, _messageStyle);
                y += height + 4f;
            }
        }

        private void DrawMenu()
        {
            const float width = 520f;
            const float lineHeight = 30f;
            float height = lineHeight * (Commands.Length + 1) + 16f;
            float x = (Screen.width - width) / 2f;
            float y = Screen.height * 0.55f;
            GUI.DrawTexture(new Rect(x, y, width, height), _background);
            GUI.Label(new Rect(x, y + 6f, width, lineHeight), Loc.T("orders_title"), _titleStyle);
            for (int i = 0; i < Commands.Length; i++)
            {
                GUI.Label(new Rect(x, y + 6f + lineHeight * (i + 1), width, lineHeight), Loc.T(Commands[i].Label, ("state", Loc.T(Plugin.AutoLoot.Value ? "state_on" : "state_off"))), _menuStyle);
            }
        }

        private void EnsureStyles()
        {
            if (_messageStyle != null)
            {
                return;
            }
            _background = new Texture2D(1, 1);
            _background.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.6f));
            _background.Apply();

            _messageStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                wordWrap = true,
                richText = true,
                padding = new RectOffset(10, 10, 5, 5),
                normal = { textColor = new Color(1f, 0.87f, 0.75f) }
            };
            _menuStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                padding = new RectOffset(14, 10, 3, 3),
                normal = { textColor = Color.white }
            };
            _titleStyle = new GUIStyle(_menuStyle)
            {
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(1f, 0.87f, 0.75f) }
            };
        }
    }
}
