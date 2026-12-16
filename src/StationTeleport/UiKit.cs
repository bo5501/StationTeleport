using UnityEngine;
using UnityEngine.UI;

namespace StationTeleport
{
    /// <summary>创建 uGUI 元素用的小工具（纯代码生成，不依赖预制体资源）。</summary>
    internal static class UiKit
    {
        private static Sprite _white;

        internal static Sprite White()
        {
            if (_white != null)
                return _white;

            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var cols = new Color[16];
            for (int i = 0; i < cols.Length; i++)
                cols[i] = Color.white;
            tex.SetPixels(cols);
            tex.Apply();
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.name = "station-teleport-white";

            _white = Sprite.Create(tex, new Rect(0f, 0f, 4f, 4f), new Vector2(0.5f, 0.5f), 100f, 0,
                                   SpriteMeshType.FullRect, new Vector4(1f, 1f, 1f, 1f));
            _white.hideFlags = HideFlags.HideAndDontSave;
            _white.name = "station-teleport-white";
            return _white;
        }

        /// <summary>取游戏内正在使用的中文字体（控制面板 / 物流站窗口的 Text 字体）。</summary>
        internal static Font GameFont()
        {
            try
            {
                UIRoot root = UIRoot.instance;
                if (root == null)
                    return null;
                UIGame ui = root.uiGame;
                if (ui != null)
                {
                    if (ui.controlPanelWindow != null && ui.controlPanelWindow.leftEmptyTip != null &&
                        ui.controlPanelWindow.leftEmptyTip.font != null)
                        return ui.controlPanelWindow.leftEmptyTip.font;
                    if (ui.stationWindow != null && ui.stationWindow.titleText != null &&
                        ui.stationWindow.titleText.font != null)
                        return ui.stationWindow.titleText.font;
                }
            }
            catch
            {
            }
            return null;
        }

        internal static Text CreateText(Transform parent, string name, int fontSize, Color color,
                                        TextAnchor anchor, FontStyle style = FontStyle.Normal)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.localScale = Vector3.one;

            var t = go.AddComponent<Text>();
            t.font = GameFont();
            t.fontSize = fontSize;
            t.fontStyle = style;
            t.alignment = anchor;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.supportRichText = false;
            t.raycastTarget = false;
            t.color = color;

            var sh = go.AddComponent<Shadow>();
            sh.effectColor = new Color(0f, 0f, 0f, 0.65f);
            sh.effectDistance = new Vector2(1f, -1f);
            sh.useGraphicAlpha = true;
            return t;
        }

        internal static Image CreateImage(Transform parent, string name, Color color, bool raycastTarget = false)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.localScale = Vector3.one;

            var img = go.AddComponent<Image>();
            img.sprite = White();
            img.type = Image.Type.Simple;
            img.color = color;
            img.raycastTarget = raycastTarget;
            return img;
        }
    }
}
