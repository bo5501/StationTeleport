using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace StationTeleport
{
    /// <summary>
    /// 往「星际物流 / 行星内物流」列表的每个物流站条目右侧注入一个「传送」按钮。
    ///
    /// 原版条目 <see cref="UIControlPanelStationEntry"/> 由预制体实例化并进对象池复用：
    ///   _OnRegEvent() 里绑定 fillNecessaryButton / viewToTargetButton 的点击事件。
    /// 我们在 _OnRegEvent 的 Postfix 里找到 button-group，确认/创建按钮并绑定点击；
    /// 对象池回收时会走 _OnUnregEvent → _Free，再取出时重新走 _Init → _OnRegEvent，
    /// 所以每次都在这里先 RemoveAllListeners 再绑一次，不会重复触发。
    /// </summary>
    internal static class TeleportButton
    {
        private static Sprite _white;

        private static Sprite White()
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

        private static Font FallbackFont()
        {
            try
            {
                UIGame ui = UIRoot.instance != null ? UIRoot.instance.uiGame : null;
                if (ui != null)
                {
                    if (ui.controlPanelWindow != null && ui.controlPanelWindow.leftEmptyTip != null &&
                        ui.controlPanelWindow.leftEmptyTip.font != null)
                        return ui.controlPanelWindow.leftEmptyTip.font;
                    if (ui.stationWindow != null && ui.stationWindow.titleText != null)
                        return ui.stationWindow.titleText.font;
                }
            }
            catch
            {
            }
            return null;
        }

        internal static void Ensure(UIControlPanelStationEntry entry)
        {
            try
            {
                if (entry == null || entry.viewToTargetButton == null)
                    return;

                Transform group = entry.viewToTargetButton.transform.parent;
                if (group == null)
                    return;

                Transform old = group.Find(C.ButtonName);
                UnityEngine.UI.Button btn;
                Text label;

                if (old == null)
                {
                    var go = new GameObject(C.ButtonName, typeof(RectTransform));
                    go.layer = group.gameObject.layer;
                    var rt = (RectTransform)go.transform;
                    rt.SetParent(group, false);
                    rt.anchorMin = rt.anchorMax = new Vector2(1f, 0.5f);
                    rt.pivot = new Vector2(1f, 0.5f);
                    rt.anchoredPosition = new Vector2(C.ButtonX, 0f);
                    rt.sizeDelta = new Vector2(C.ButtonW, C.ButtonH);
                    rt.localScale = Vector3.one;

                    var bg = go.AddComponent<Image>();
                    bg.sprite = White();
                    bg.type = Image.Type.Sliced;
                    bg.color = Color.white;      // 实际颜色交给 Button 的 ColorTint
                    bg.raycastTarget = true;

                    var outline = go.AddComponent<Outline>();
                    outline.effectColor = new Color(0.45f, 0.78f, 0.95f, 0.55f);
                    outline.effectDistance = new Vector2(1f, -1f);
                    outline.useGraphicAlpha = true;

                    btn = go.AddComponent<UnityEngine.UI.Button>();
                    btn.targetGraphic = bg;
                    btn.transition = Selectable.Transition.ColorTint;
                    ColorBlock cb = btn.colors;
                    cb.normalColor = new Color(0.07f, 0.13f, 0.19f, 0.95f);
                    cb.highlightedColor = new Color(0.16f, 0.33f, 0.45f, 1f);
                    cb.pressedColor = new Color(0.05f, 0.10f, 0.14f, 1f);
                    cb.selectedColor = cb.normalColor;
                    cb.disabledColor = new Color(0.10f, 0.10f, 0.10f, 0.40f);
                    cb.colorMultiplier = 1f;
                    cb.fadeDuration = 0.08f;
                    btn.colors = cb;

                    var tgo = new GameObject("label", typeof(RectTransform));
                    tgo.layer = go.layer;
                    var trt = (RectTransform)tgo.transform;
                    trt.SetParent(rt, false);
                    trt.anchorMin = Vector2.zero;
                    trt.anchorMax = Vector2.one;
                    trt.offsetMin = Vector2.zero;
                    trt.offsetMax = Vector2.zero;
                    trt.localScale = Vector3.one;

                    label = tgo.AddComponent<Text>();
                    label.font = entry.stationNameText != null ? entry.stationNameText.font : null;
                    if (label.font == null && entry.stationIdText != null)
                        label.font = entry.stationIdText.font;
                    if (label.font == null)
                        label.font = FallbackFont();
                    label.fontSize = C.ButtonFontSize;
                    label.fontStyle = FontStyle.Normal;
                    label.alignment = TextAnchor.MiddleCenter;
                    label.horizontalOverflow = HorizontalWrapMode.Overflow;
                    label.verticalOverflow = VerticalWrapMode.Overflow;
                    label.supportRichText = false;
                    label.raycastTarget = false;
                    label.color = new Color(0.90f, 0.97f, 1.00f, 1f);
                    label.text = "传送";

                    var sh = tgo.AddComponent<Shadow>();
                    sh.effectColor = new Color(0f, 0f, 0f, 0.7f);
                    sh.effectDistance = new Vector2(1f, -1f);
                    sh.useGraphicAlpha = true;
                }
                else
                {
                    btn = old.GetComponent<UnityEngine.UI.Button>();
                    label = old.GetComponentInChildren<Text>(true);
                    if (btn == null)
                        return;
                    // 字体/文字兜底：若之前字体没拿到，这次补上
                    if (label != null && label.font == null)
                    {
                        label.font = entry.stationNameText != null ? entry.stationNameText.font : null;
                        if (label.font == null)
                            label.font = FallbackFont();
                    }
                }

                btn.onClick.RemoveAllListeners();
                var captured = entry;
                btn.onClick.AddListener(() => StationTeleport.OnTeleportClicked(captured));

                // 已死亡 / 传送途中视觉上置灰（功能层也会再判断）
                Player p = GameMain.mainPlayer;
                bool canUse = p == null || p.isAlive;
                if (btn.interactable != canUse)
                    btn.interactable = canUse;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("创建传送按钮失败: " + ex.Message);
            }
        }

        /// <summary>条目 _OnRegEvent 执行完（原版绑定完按钮）后挂上我们的按钮。</summary>
        [HarmonyPatch(typeof(UIControlPanelStationEntry), "_OnRegEvent")]
        internal static class Patch_OnRegEvent
        {
            private static void Postfix(UIControlPanelStationEntry __instance)
            {
                Ensure(__instance);
            }
        }
    }
}
