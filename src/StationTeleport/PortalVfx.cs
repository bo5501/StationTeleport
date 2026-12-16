using System;
using UnityEngine;
using UnityEngine.UI;

namespace StationTeleport
{
    /// <summary>
    /// 机甲面前的「空间通道生成」特效（uGUI 屏幕空间，挂在 overlayCanvasTop）：
    ///
    ///   · 位置锚定在机甲前方（世界坐标投影到屏幕），随相机 / 机甲移动自动跟随；
    ///   · 通道由外到内逐层成形：旋涡臂、外环、核心光球、粒子向内汇聚，尺寸随加载进度放大；
    ///   · 外圈进度环表示目标星球数据加载进度；
    ///   · 机甲左右肩部激光炮塔（skillLeft/RightTurretBone）向通道中心发射两条能量光束，
    ///     光束沿流向滚动、随进度变粗变亮，完成瞬间闪爆；
    ///   · 加载完成时闪光 + 冲击波，随即执行传送，通道在目的地短暂停留后消散。
    ///
    /// 纯代码 + 运行时程序化贴图（PortalArt），不依赖预制体 / 外部素材。
    /// </summary>
    internal static class PortalVfx
    {
        private enum State
        {
            Hidden,
            Forming,
            Complete,
            Fading,
        }

        /// <summary>通道根节点的设计半径（局部单位），实际大小按世界半径投影后缩放。</summary>
        private const float UnitR = 200f;
        private const int ParticleCount = 22;

        private static readonly Color ColCyan = new Color(0.30f, 0.82f, 1f, 1f);
        private static readonly Color ColCyanLight = new Color(0.74f, 0.94f, 1f, 1f);
        private static readonly Color ColComplete = new Color(0.45f, 1f, 0.80f, 1f);
        private static readonly Color ColStatus = new Color(0.80f, 0.90f, 0.98f, 0.96f);
        private static readonly Color ColHint = new Color(0.52f, 0.64f, 0.74f, 0.92f);

        private static readonly Color[] ParticlePalette =
        {
            new Color(0.45f, 0.92f, 1f, 1f),
            new Color(0.85f, 0.97f, 1f, 1f),
            new Color(0.62f, 0.62f, 1f, 1f),
        };

        private static Canvas _canvas;
        private static GameObject _root;
        private static RectTransform _rootRT;
        private static CanvasGroup _group;
        private static RectTransform _portal;

        private static Image _glow;
        private static Image _vortexA;
        private static Image _vortexB;
        private static Image _midGlow;
        private static Image _outerRing;
        private static Image _ringTrack;
        private static Image _ringProgress;
        private static Image _core;
        private static Image _shock;
        private static Image _flash;

        // 机甲激光束：左右肩部炮塔各一条（外层光晕 + 核心亮线），从炮塔骨骼射向通道中心
        private static RawImage _beamLGlow;
        private static RawImage _beamLCore;
        private static RawImage _beamRGlow;
        private static RawImage _beamRCore;
        private static Image _muzzleL;
        private static Image _muzzleR;
        private static bool _portalPosValid;
        private static Vector2 _portalCanvasPos;

        private static readonly RectTransform[] _pRT = new RectTransform[ParticleCount];
        private static readonly Image[] _pImg = new Image[ParticleCount];
        private static readonly float[] _pAngle = new float[ParticleCount];
        private static readonly float[] _pSeed = new float[ParticleCount];
        private static readonly float[] _pSpeed = new float[ParticleCount];
        private static readonly Color[] _pCol = new Color[ParticleCount];

        private static Text _titleText;
        private static Text _statusText;
        private static Text _hintText;

        private static State _state = State.Hidden;
        private static bool _screenFallback;
        private static float _alpha;
        private static float _shown;
        private static float _age;
        private static float _burstTime;
        private static float _fadeStart;
        private static float _fadeDur = 0.45f;
        private static float _rotA;
        private static float _rotB;
        private static float _rotRing;
        private static string _targetLabel = "";
        private static string _status = "";
        private static string _hint = "";
        private static bool _diagLogged;

        internal static bool IsVisible => _state != State.Hidden;

        /// <summary>显示通道特效。targetLabel 例如「天狼星 · 天狼星 III」。</summary>
        internal static void Show(string targetLabel, bool screenFallback)
        {
            Ensure();
            if (_root == null)
                return;

            _screenFallback = screenFallback;
            _targetLabel = targetLabel ?? "";
            _status = "";
            _hint = "";
            _shown = 0f;
            _age = 0f;
            _burstTime = 0f;
            _alpha = 0f;
            _diagLogged = false;
            _state = State.Forming;

            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            _group.alpha = 0f;

            if (_titleText.font == null)
            {
                Font f = UiKit.GameFont();
                if (f != null)
                {
                    _titleText.font = f;
                    _statusText.font = f;
                    _hintText.font = f;
                }
            }

            _titleText.text = C.PortalTitle;
            _titleText.color = ColCyanLight;
            _statusText.text = _targetLabel;
            _hintText.text = "";

            _ringProgress.fillAmount = 0f;
            _ringProgress.color = ColCyan;
            _flash.color = new Color(0.9f, 0.98f, 1f, 0f);
            _shock.color = new Color(0.55f, 1f, 0.9f, 0f);
            _rotA = 0f;
            _rotB = 0f;
            _rotRing = 0f;
            _portalPosValid = false;

            ResetParticles();
            UpdateVisual();
        }

        internal static void SetStatus(string text)
        {
            _status = text ?? "";
        }

        internal static void SetHint(string text)
        {
            _hint = text ?? "";
        }

        /// <summary>推进通道成形进度（向 target 平滑逼近）。dt 用不受时间缩放影响的值。</summary>
        internal static void SetProgress(float target, float dt)
        {
            if (_state == State.Hidden)
                return;
            target = Mathf.Clamp01(target);
            if (target > _shown)
                _shown += (target - _shown) * Mathf.Clamp01(dt * 5.5f);
            else if (target < _shown)
                _shown = target;
        }

        /// <summary>数据加载完成：通道完全开启，播放闪光与冲击波。</summary>
        internal static void Complete()
        {
            if (_state == State.Hidden)
                return;
            _state = State.Complete;
            _burstTime = 0f;
            _shown = 1f;
            _ringProgress.fillAmount = 1f;
            _ringProgress.color = ColComplete;
        }

        /// <summary>传送完成后让通道在原地迅速消散。</summary>
        internal static void FadeOut(float duration)
        {
            if (_state == State.Hidden)
                return;
            _state = State.Fading;
            _fadeStart = Time.realtimeSinceStartup;
            _fadeDur = Mathf.Max(0.05f, duration);
        }

        internal static void Hide()
        {
            _state = State.Hidden;
            _alpha = 0f;
            _shown = 0f;
            if (_root != null)
                _root.SetActive(false);
        }

        /// <summary>每帧刷新特效（位置、动画、文字）。在主状态机之前调用。</summary>
        internal static void UpdateVisual()
        {
            try
            {
                UpdateVisualInternal();
            }
            catch (Exception ex)
            {
                Hide();
                if (Plugin.Log != null)
                    Plugin.Log.LogWarning("通道特效刷新异常: " + ex.Message);
            }
        }

        private static void UpdateVisualInternal()
        {
            if (_state == State.Hidden || _root == null)
                return;

            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);
            float now = Time.realtimeSinceStartup;
            _age += dt;

            float fadeT = 0f;
            if (_state == State.Complete || _state == State.Fading)
                _burstTime += dt;

            if (_state == State.Fading)
            {
                fadeT = _fadeDur > 0.001f ? Mathf.Clamp01((now - _fadeStart) / _fadeDur) : 1f;
                _alpha = 1f - fadeT;
                if (fadeT >= 1f)
                {
                    Hide();
                    return;
                }
            }
            else
            {
                _alpha = Mathf.MoveTowards(_alpha, 1f, dt * 9f);
            }
            _group.alpha = _alpha;

            // ── 位置 / 尺寸：锚定在机甲面前的投影点 ──
            Vector2 lp;
            float radiusPx;
            ComputeAnchor(out lp, out radiusPx);
            if (!_diagLogged)
            {
                _diagLogged = true;
                if (Plugin.Log != null)
                    Plugin.Log.LogInfo("通道特效首帧: anchor=" + lp + " radius=" + radiusPx +
                                       " rootRect=" + (_rootRT != null ? _rootRT.rect.size.ToString() : "-") +
                                       " scale=" + (_root != null ? _root.transform.localScale.ToString() : "-"));
            }

            float p = Mathf.Clamp01(_shown);
            float ease = 1f - Mathf.Pow(1f - p, 3f);
            float form = 0.34f + 0.66f * ease;
            float breath = 1f + 0.02f * Mathf.Sin(_age * 4.2f);
            if (_state == State.Complete && _burstTime < 0.22f)
                form *= 1f + 0.10f * Mathf.Sin(_burstTime / 0.22f * Mathf.PI);
            float fadeGrow = 1f + 0.16f * fadeT;

            float scale = (radiusPx / UnitR) * form * breath * fadeGrow;
            _portal.anchoredPosition = lp;
            _portal.localScale = new Vector3(scale, scale, 1f);

            // 文字排在通道正下方（固定字号，不随通道缩放）
            _titleText.rectTransform.anchoredPosition = lp + new Vector2(0f, -(radiusPx * 1.06f + 14f));
            _statusText.rectTransform.anchoredPosition = lp + new Vector2(0f, -(radiusPx * 1.06f + 42f));
            _hintText.rectTransform.anchoredPosition = lp + new Vector2(0f, -(radiusPx * 1.06f + 64f));

            // ── 旋转 ──
            float spin = 0.55f + 1.55f * p;
            _rotA += dt * 55f * spin;
            _rotB -= dt * 92f * spin;
            _rotRing += dt * 16f * spin;
            _vortexA.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -_rotA);
            _vortexB.rectTransform.localRotation = Quaternion.Euler(0f, 0f, _rotB);
            _outerRing.rectTransform.localRotation = Quaternion.Euler(0f, 0f, _rotRing);

            // ── 各层呼吸 / 亮度 ──
            float pulse = 0.5f + 0.5f * Mathf.Sin(_age * 6.4f);
            float pulse2 = 0.5f + 0.5f * Mathf.Sin(_age * 3.1f + 1.3f);

            Color mainCol = Color.Lerp(new Color(0.14f, 0.55f, 1f, 1f), new Color(0.36f, 0.90f, 1f, 1f), p);
            if (_state != State.Forming)
                mainCol = Color.Lerp(mainCol, ColComplete, 0.75f);

            _glow.rectTransform.localScale = Vector3.one * (0.86f + 0.20f * ease + 0.05f * pulse);
            _glow.color = new Color(mainCol.r, mainCol.g, mainCol.b, 0.34f + 0.26f * p + 0.06f * pulse);

            _vortexA.color = new Color(mainCol.r, mainCol.g, mainCol.b, 0.42f + 0.52f * p);

            Color colB = Color.Lerp(new Color(0.50f, 0.42f, 1f, 1f), mainCol, 0.35f);
            _vortexB.color = new Color(colB.r, colB.g, colB.b, 0.34f + 0.36f * p);

            _midGlow.rectTransform.localScale = Vector3.one * (0.82f + 0.28f * ease + 0.06f * pulse2);
            _midGlow.color = new Color(0.35f, 0.76f, 1f, 0.24f + 0.36f * p + 0.08f * pulse2);

            _outerRing.rectTransform.localScale = Vector3.one * (0.92f + 0.10f * ease + 0.02f * pulse);
            _outerRing.color = new Color(mainCol.r, mainCol.g, mainCol.b, 0.52f + 0.40f * p);

            _ringTrack.color = new Color(0.24f, 0.50f, 0.70f, 0.20f + 0.12f * p);
            _ringProgress.fillAmount = p;
            if (_state == State.Forming)
            {
                _ringProgress.color = Color.Lerp(new Color(0.20f, 0.68f, 1f, 1f),
                                                 new Color(0.62f, 0.94f, 1f, 1f), pulse);
            }

            _core.rectTransform.localScale = Vector3.one * (0.52f + 0.68f * p) * (1f + 0.12f * pulse);
            Color coreCol = Color.Lerp(new Color(0.55f, 0.86f, 1f, 1f), new Color(1f, 1f, 1f, 1f), 0.35f + 0.55f * p);
            _core.color = new Color(coreCol.r, coreCol.g, coreCol.b, 0.50f + 0.45f * p + 0.05f * pulse);

            // ── 完成瞬间：闪光 + 冲击波；消散时清掉 ──
            if (_state == State.Complete)
            {
                float bt = _burstTime;
                float flashA = Mathf.Clamp01(1f - bt / 0.30f);
                float ft = Mathf.Clamp01(bt / 0.26f);
                _flash.color = new Color(0.90f, 0.98f, 1f, 0.85f * flashA);
                _flash.rectTransform.localScale = Vector3.one * (0.65f + 0.85f * ft);

                float st = Mathf.Clamp01(bt / 0.52f);
                _shock.color = new Color(0.55f, 1f, 0.90f, 0.85f * (1f - st));
                _shock.rectTransform.localScale = Vector3.one * (0.95f + 1.15f * (1f - Mathf.Pow(1f - st, 3f)));
            }
            else
            {
                _flash.color = new Color(0.9f, 0.98f, 1f, _state == State.Fading ? 0.35f * (1f - fadeT) : 0f);
                _shock.color = new Color(0.55f, 1f, 0.90f, 0f);
                if (_state == State.Fading)
                    _flash.rectTransform.localScale = Vector3.one * (1.3f + 0.4f * fadeT);
            }

            // ── 机甲激光束 ──
            UpdateBeams(radiusPx, p);

            // ── 粒子 ──
            UpdateParticles(p);

            // ── 文字 ──
            if (_state == State.Forming)
            {
                int dots = 1 + (int)(_age * 2.2f) % 3;
                int pct = Mathf.RoundToInt(p * 100f);
                _titleText.text = C.PortalTitle + new string('.', dots) + "  " + pct + "%";
                _titleText.color = ColCyanLight;

                string sub = _targetLabel;
                if (!string.IsNullOrEmpty(_status))
                    sub = string.IsNullOrEmpty(sub) ? _status : sub + " · " + _status;
                _statusText.text = sub;
                _statusText.color = ColStatus;
                _hintText.text = _hint;
                _hintText.color = ColHint;
            }
            else if (_state == State.Complete)
            {
                _titleText.text = C.PortalCompleteTitle;
                _titleText.color = ColComplete;
                _statusText.text = "正在传送…";
                _statusText.color = ColStatus;
                _hintText.text = "";
            }
        }

        // ───────────────────────── 粒子 ─────────────────────────

        private static void ResetParticles()
        {
            for (int i = 0; i < ParticleCount; i++)
            {
                _pAngle[i] = (i / (float)ParticleCount) * Mathf.PI * 2f + UnityEngine.Random.value * 0.9f;
                _pSeed[i] = UnityEngine.Random.value;
                _pSpeed[i] = 0.55f + UnityEngine.Random.value * 0.95f;
                _pCol[i] = ParticlePalette[UnityEngine.Random.Range(0, ParticlePalette.Length)];
            }
        }

        private static void UpdateParticles(float p)
        {
            float spin = 0.55f + 1.45f * p;
            float inward = 0.10f + 0.20f * p;
            bool bursting = _state == State.Complete || _state == State.Fading;
            float bt = _burstTime;

            for (int i = 0; i < ParticleCount; i++)
            {
                RectTransform rt = _pRT[i];
                if (rt == null)
                    continue;

                float ang = _pAngle[i] + _age * _pSpeed[i] * spin;
                float rFrac;
                float fade;

                if (bursting)
                {
                    rFrac = 0.30f + _pSeed[i] * 0.55f + bt * (0.85f + _pSpeed[i] * 0.65f);
                    fade = rFrac <= 1f ? 1f : Mathf.Clamp01(1f - (rFrac - 1f) / 0.35f);
                    if (rFrac > 1.35f)
                        fade = 0f;
                }
                else
                {
                    float frac = Mathf.Repeat(_pSeed[i] - _age * inward * _pSpeed[i] * 2.4f, 1f);
                    rFrac = 0.18f + 0.82f * frac;
                    fade = Mathf.Sin(frac * Mathf.PI);
                }

                float r = UnitR * rFrac;
                rt.anchoredPosition = new Vector2(Mathf.Cos(ang) * r, Mathf.Sin(ang) * r);

                float twinkle = 0.65f + 0.35f * Mathf.Sin(_age * (3.5f + _pSpeed[i] * 3f) + _pAngle[i] * 5f);
                Color c = _pCol[i];
                c.a = Mathf.Clamp01(fade * (0.35f + 0.65f * p) * twinkle);
                _pImg[i].color = c;
            }
        }

        // ───────────────────────── 位置计算 ─────────────────────────

        /// <summary>
        /// 求通道中心的 Canvas 本地坐标与半径（Canvas 单位）：
        /// 取机甲前方一点的世界坐标，投影到屏幕，再换算成 root 的局部坐标；
        /// 半径用同一相机下的世界半径投影得到，随镜头远近自然缩放。
        /// </summary>
        private static void ComputeAnchor(out Vector2 localPos, out float radiusPx)
        {
            localPos = new Vector2(0f, -10f);
            radiusPx = 155f;
            _portalPosValid = false;

            if (_screenFallback || _canvas == null || _rootRT == null)
                return;

            Player p = GameMain.mainPlayer;
            Camera cam = GameCamera.main != null ? GameCamera.main : Camera.main;
            if (p == null || cam == null)
                return;

            Transform pt = p.transform;
            Vector3 up = pt.up;
            up = up.sqrMagnitude > 1e-4f ? up.normalized : Vector3.up;

            Vector3 fwd = p.forward;
            fwd = Vector3.ProjectOnPlane(fwd, up);
            if (fwd.sqrMagnitude < 1e-4f)
            {
                fwd = Vector3.ProjectOnPlane(cam.transform.forward, up);
                if (fwd.sqrMagnitude < 1e-4f)
                    fwd = Vector3.ProjectOnPlane(cam.transform.right, up);
            }
            if (fwd.sqrMagnitude < 1e-4f)
                return;
            fwd.Normalize();

            Vector3 center = pt.position + up * C.PortalUp + fwd * C.PortalForward;
            Vector3 camRight = cam.transform.right;

            Vector3 spC = cam.WorldToScreenPoint(center);
            Vector3 spR = cam.WorldToScreenPoint(center + camRight * C.PortalRadius);
            if (spC.z <= 0.05f || spR.z <= 0.05f)
                return;

            Camera uiCam = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            RectTransform rootRt = _rootRT;
            Vector2 lp;
            Vector2 lpR;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rootRt, spC, uiCam, out lp))
                return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rootRt, spR, uiCam, out lpR))
                return;

            float r = Vector2.Distance(lp, lpR);
            if (r < 30f || r > 900f)
                return;

            Rect rect = rootRt.rect;
            float h = rect.height > 100f ? rect.height : 1080f;
            float minPx = Mathf.Min(C.PortalMinPx, h * 0.08f);
            float maxPx = Mathf.Min(C.PortalMaxPx, h * 0.24f);
            radiusPx = Mathf.Clamp(r, minPx, Mathf.Max(minPx + 1f, maxPx));

            float limitX = Mathf.Max(0f, rect.width * 0.5f - radiusPx * 0.35f);
            float limitY = Mathf.Max(0f, rect.height * 0.5f - radiusPx * 0.35f);
            lp.x = Mathf.Clamp(lp.x, -limitX, limitX);
            lp.y = Mathf.Clamp(lp.y, -limitY, limitY);
            localPos = lp;
            _portalCanvasPos = lp;
            _portalPosValid = true;
        }

        // ───────────────────────── 机甲激光束 ─────────────────────────

        private static void UpdateBeams(float radiusPx, float p)
        {
            bool show = _state == State.Forming || _state == State.Complete;
            if (!show || !_portalPosValid)
            {
                HideAllBeams();
                return;
            }

            Player pl = GameMain.mainPlayer;
            if (pl == null || pl.animator == null)
            {
                HideAllBeams();
                return;
            }

            // 起手蓄能：短暂淡入，配合机甲动作
            float intro = Mathf.Clamp01((_age - 0.06f) / 0.20f);
            if (intro <= 0f)
            {
                HideAllBeams();
                return;
            }

            float flicker = 0.86f + 0.10f * Mathf.Sin(_age * 43f) + 0.06f * Mathf.Sin(_age * 71f + 1.7f);
            float power = 0.45f + 0.55f * p;
            float flare = 0f;
            if (_state == State.Complete)
            {
                // 完成瞬间光束爆亮并扩散
                flare = Mathf.Clamp01(1f - _burstTime / 0.26f);
                power = 1.12f + 0.60f * flare;
            }
            float alpha = intro * flicker * power;
            float flow = Mathf.Repeat(_age * 1.85f, 1f);
            float stretch = 1f + 0.07f * Mathf.Sin(_age * 31f);

            UpdateBeamOne(_beamLGlow, _beamLCore, _muzzleL, pl.animator.skillLeftTurretBone,
                _portalCanvasPos, radiusPx, p, alpha * 0.66f, 0.58f * stretch, flow, flare);
            UpdateBeamOne(_beamRGlow, _beamRCore, _muzzleR, pl.animator.skillRightTurretBone,
                _portalCanvasPos, radiusPx, p, alpha, 1.0f * stretch, flow, flare);
        }

        private static void UpdateBeamOne(RawImage glow, RawImage core, Image muzzle, Transform bone,
            Vector2 target, float radiusPx, float p, float alpha, float widthScale, float flow, float flare)
        {
            if (bone == null)
            {
                HideBeam(glow, core, muzzle);
                return;
            }

            Vector2 start;
            if (!ProjectWorldToCanvas(bone.position, out start))
            {
                HideBeam(glow, core, muzzle);
                return;
            }

            Vector2 d = target - start;
            float len = d.magnitude;
            if (len < 12f)
            {
                HideBeam(glow, core, muzzle);
                return;
            }

            float ang = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            Vector2 mid = (start + target) * 0.5f;

            float coreW = Mathf.Max(2.5f, radiusPx * 0.055f * widthScale * (0.72f + 0.50f * p)) * (1f + 0.55f * flare);
            float glowW = coreW * 4.4f;
            float tiles = Mathf.Clamp(len / Mathf.Max(36f, radiusPx * 0.85f), 1f, 9f);

            SetupBeamRT(glow.rectTransform, mid, ang, new Vector2(len, glowW));
            SetupBeamRT(core.rectTransform, mid, ang, new Vector2(len, coreW));

            Color glowC = Color.Lerp(new Color(0.22f, 0.66f, 1f, 1f), new Color(0.55f, 0.92f, 1f, 1f), p);
            glow.color = new Color(glowC.r, glowC.g, glowC.b, Mathf.Clamp01(alpha * 0.55f));
            glow.uvRect = new Rect(flow, 0f, tiles, 1f);

            Color coreC = Color.Lerp(new Color(0.72f, 0.94f, 1f, 1f), Color.white, 0.35f + 0.55f * p);
            core.color = new Color(coreC.r, coreC.g, coreC.b, Mathf.Clamp01(alpha * 0.95f));
            core.uvRect = new Rect(flow, 0f, tiles, 1f);

            if (muzzle != null)
            {
                muzzle.rectTransform.anchoredPosition = start;
                float ms = radiusPx * (0.20f + 0.10f * p + 0.10f * flare) * widthScale;
                muzzle.rectTransform.sizeDelta = new Vector2(ms, ms);
                muzzle.color = new Color(0.72f, 0.95f, 1f, Mathf.Clamp01(alpha * 0.90f));
            }
        }

        private static void SetupBeamRT(RectTransform rt, Vector2 mid, float ang, Vector2 size)
        {
            if (rt == null)
                return;
            rt.anchoredPosition = mid;
            rt.sizeDelta = size;
            rt.localRotation = Quaternion.Euler(0f, 0f, ang);
        }

        private static void HideBeam(RawImage glow, RawImage core, Image muzzle)
        {
            if (glow != null)
                glow.color = new Color(glow.color.r, glow.color.g, glow.color.b, 0f);
            if (core != null)
                core.color = new Color(core.color.r, core.color.g, core.color.b, 0f);
            if (muzzle != null)
                muzzle.color = new Color(muzzle.color.r, muzzle.color.g, muzzle.color.b, 0f);
        }

        private static void HideAllBeams()
        {
            HideBeam(_beamLGlow, _beamLCore, _muzzleL);
            HideBeam(_beamRGlow, _beamRCore, _muzzleR);
        }

        /// <summary>把世界坐标投影到 root 画布的局部坐标（与通道锚点同一坐标系）。</summary>
        private static bool ProjectWorldToCanvas(Vector3 world, out Vector2 local)
        {
            local = Vector2.zero;
            if (_screenFallback || _canvas == null || _rootRT == null)
                return false;

            Camera cam = GameCamera.main != null ? GameCamera.main : Camera.main;
            if (cam == null)
                return false;

            Vector3 sp = cam.WorldToScreenPoint(world);
            if (sp.z <= 0.05f)
                return false;

            Camera uiCam = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            return RectTransformUtility.ScreenPointToLocalPointInRectangle(_rootRT, sp, uiCam, out local);
        }

        // ───────────────────────── 构建 UI 树 ─────────────────────────

        /// <summary>
        /// 建一层模组自己的独立 Canvas（Screen Space - Overlay），挂在原版 overlayCanvas 的兄弟节点位置：
        ///   · Overlay 模式不经过任何 UI 相机，不受相机 layer 剔除 / 显隐切换影响，必定画在屏幕最上层；
        ///   · CanvasScaler 参数从原版 overlayCanvas 复制，坐标单位与原版 UI 一致。
        /// </summary>
        private static Canvas EnsureOwnCanvas(UIRoot uiRoot)
        {
            if (_canvas != null)
                return _canvas;

            Canvas src = uiRoot.overlayCanvas;
            if (src == null)
                return null;

            var go = new GameObject("station-portal-canvas", typeof(RectTransform));
            Transform home = src.transform.parent != null ? src.transform.parent : uiRoot.transform;
            go.transform.SetParent(home, false);
            go.transform.SetAsLastSibling();
            go.layer = src.gameObject.layer;

            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localScale = Vector3.one;

            Canvas canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.worldCamera = null;
            canvas.planeDistance = 20f;
            canvas.sortingLayerID = src.sortingLayerID;
            int order = 0;
            if (uiRoot.overlayCanvas != null)
                order = Mathf.Max(order, uiRoot.overlayCanvas.sortingOrder + 50);
            if (uiRoot.overlayCanvasTop != null)
                order = Mathf.Max(order, uiRoot.overlayCanvasTop.sortingOrder + 50);
            canvas.sortingOrder = order;

            CanvasScaler scaler = go.AddComponent<CanvasScaler>();
            CanvasScaler srcScaler = src.GetComponent<CanvasScaler>();
            if (srcScaler != null)
            {
                scaler.uiScaleMode = srcScaler.uiScaleMode;
                scaler.referenceResolution = srcScaler.referenceResolution;
                scaler.screenMatchMode = srcScaler.screenMatchMode;
                scaler.matchWidthOrHeight = srcScaler.matchWidthOrHeight;
                scaler.scaleFactor = srcScaler.scaleFactor;
                scaler.referencePixelsPerUnit = srcScaler.referencePixelsPerUnit;
                scaler.dynamicPixelsPerUnit = srcScaler.dynamicPixelsPerUnit;
            }
            else
            {
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
                scaler.scaleFactor = Mathf.Max(1f, Screen.height / 1080f);
            }
            go.AddComponent<GraphicRaycaster>();

            _canvas = canvas;
            if (Plugin.Log != null)
                Plugin.Log.LogInfo("通道画布已创建: 排序=" + canvas.sortingOrder + " 模式=" + canvas.renderMode +
                                   " 参考分辨率=" + scaler.referenceResolution + " scale=" + scaler.scaleFactor +
                                   " 屏幕=" + Screen.width + "x" + Screen.height);
            return _canvas;
        }

        private static void Ensure()
        {
            if (_root != null)
                return;

            UIRoot root = UIRoot.instance;
            if (root == null)
                return;
            Canvas canvas = EnsureOwnCanvas(root);
            if (canvas == null)
                return;
            Transform canvasTf = canvas.transform;

            _root = new GameObject("station-portal-vfx", typeof(RectTransform));
            _root.layer = canvas.gameObject.layer;
            RectTransform rt = (RectTransform)_root.transform;
            _rootRT = rt;
            rt.SetParent(canvasTf, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localScale = Vector3.one;

            _group = _root.AddComponent<CanvasGroup>();
            _group.alpha = 0f;
            _group.blocksRaycasts = false;
            _group.interactable = false;

            // 机甲激光束（先建在通道下层：光束打在通道中心，通道核心/旋涡盖在光束端点上方）
            Texture2D beamTex = PortalArt.BeamTexture();
            _beamLGlow = MakeRaw(rt, "beam-l-glow", beamTex, new Color(0.32f, 0.74f, 1f, 0f));
            _beamLCore = MakeRaw(rt, "beam-l-core", beamTex, new Color(0.82f, 0.96f, 1f, 0f));
            _beamRGlow = MakeRaw(rt, "beam-r-glow", beamTex, new Color(0.32f, 0.74f, 1f, 0f));
            _beamRCore = MakeRaw(rt, "beam-r-core", beamTex, new Color(0.88f, 0.98f, 1f, 0f));
            _muzzleL = MakeImage(rt, "muzzle-l", PortalArt.GlowSprite(), new Color(0.70f, 0.94f, 1f, 0f), 44f);
            _muzzleR = MakeImage(rt, "muzzle-r", PortalArt.GlowSprite(), new Color(0.78f, 0.96f, 1f, 0f), 56f);

            // 通道主体（400x400 设计尺寸，实际按投影半径整体缩放）
            var portalGo = new GameObject("portal", typeof(RectTransform));
            portalGo.layer = _root.layer;
            _portal = (RectTransform)portalGo.transform;
            _portal.SetParent(rt, false);
            _portal.anchorMin = _portal.anchorMax = new Vector2(0.5f, 0.5f);
            _portal.pivot = new Vector2(0.5f, 0.5f);
            _portal.anchoredPosition = Vector2.zero;
            _portal.sizeDelta = new Vector2(UnitR * 2f, UnitR * 2f);
            _portal.localScale = Vector3.one;

            // 1. 外层大光晕
            _glow = MakeImage(_portal, "glow", PortalArt.GlowSprite(), new Color(0.14f, 0.55f, 1f, 0.4f), 540f);

            // 2. 反向旋涡臂（紫色调，翻转让旋向相反）
            _vortexB = MakeImage(_portal, "vortex-b", PortalArt.VortexB(), new Color(0.50f, 0.42f, 1f, 0.4f), 350f);
            _vortexB.rectTransform.localScale = new Vector3(-1f, 1f, 1f);

            // 3. 主旋涡臂（青蓝色）
            _vortexA = MakeImage(_portal, "vortex-a", PortalArt.VortexA(), new Color(0.30f, 0.82f, 1f, 0.5f), 390f);

            // 4. 中层光晕
            _midGlow = MakeImage(_portal, "mid-glow", PortalArt.GlowSprite(), new Color(0.35f, 0.76f, 1f, 0.35f), 260f);

            // 5. 外环（缓慢旋转的装饰环）
            _outerRing = MakeImage(_portal, "outer-ring", PortalArt.RingSprite(), new Color(0.4f, 0.9f, 1f, 0.6f), 424f);

            // 6. 进度环底槽 + 进度环（径向填充）
            _ringTrack = MakeImage(_portal, "ring-track", PortalArt.RingSprite(), new Color(0.24f, 0.50f, 0.70f, 0.22f), 444f);

            _ringProgress = MakeImage(_portal, "ring-progress", PortalArt.RingSprite(), ColCyan, 444f);
            _ringProgress.type = Image.Type.Filled;
            _ringProgress.fillMethod = Image.FillMethod.Radial360;
            _ringProgress.fillOrigin = (int)Image.Origin360.Top;
            _ringProgress.fillClockwise = true;
            _ringProgress.fillAmount = 0f;

            // 7. 核心光球
            _core = MakeImage(_portal, "core", PortalArt.GlowSprite(), new Color(0.8f, 0.95f, 1f, 0.6f), 128f);

            // 8. 粒子（向内汇聚的光点）
            Sprite dot = PortalArt.DotSprite();
            for (int i = 0; i < ParticleCount; i++)
            {
                float size = 7f + UnityEngine.Random.value * 10f;
                Image img = MakeImage(_portal, "spark-" + i, dot, new Color(0.7f, 0.95f, 1f, 0f), size);
                _pImg[i] = img;
                _pRT[i] = img.rectTransform;
            }

            // 9. 冲击波与闪光（完成瞬间）
            _shock = MakeImage(_portal, "shock", PortalArt.RingSprite(), new Color(0.55f, 1f, 0.9f, 0f), 404f);
            _flash = MakeImage(_portal, "flash", PortalArt.GlowSprite(), new Color(0.9f, 0.98f, 1f, 0f), 480f);

            // 文字（挂在全屏 root 下，字号固定）
            _titleText = UiKit.CreateText(rt, "portal-title", 18, ColCyanLight, TextAnchor.MiddleCenter, FontStyle.Bold);
            SetupText(_titleText, new Vector2(480f, 26f));

            _statusText = UiKit.CreateText(rt, "portal-status", 13, ColStatus, TextAnchor.MiddleCenter);
            SetupText(_statusText, new Vector2(680f, 20f));

            _hintText = UiKit.CreateText(rt, "portal-hint", 11, ColHint, TextAnchor.MiddleCenter);
            SetupText(_hintText, new Vector2(440f, 16f));

            _root.SetActive(false);
        }

        private static RawImage MakeRaw(Transform parent, string name, Texture2D tex, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = Vector2.zero;
            rt.localScale = Vector3.one;

            var raw = go.AddComponent<RawImage>();
            raw.texture = tex;
            raw.color = color;
            raw.raycastTarget = false;
            return raw;
        }

        private static Image MakeImage(Transform parent, string name, Sprite sprite, Color color, float size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(size, size);
            rt.localScale = Vector3.one;

            var img = go.AddComponent<Image>();
            img.sprite = sprite;
            img.type = Image.Type.Simple;
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private static void SetupText(Text t, Vector2 size)
        {
            var rt = (RectTransform)t.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = size;
        }
    }
}
