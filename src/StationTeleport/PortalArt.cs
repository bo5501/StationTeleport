using System;
using UnityEngine;

namespace StationTeleport
{
    /// <summary>
    /// 运行时程序化生成的「空间通道」贴图（白色 + alpha，颜色由 Image.color 着色）：
    /// 径向光晕、发光圆环、旋涡臂、粒子光点。全部只生成一次并缓存。
    /// </summary>
    internal static class PortalArt
    {
        private static Sprite _glow;
        private static Sprite _ring;
        private static Sprite _vortexA;
        private static Sprite _vortexB;
        private static Sprite _dot;
        private static Texture2D _beam;

        internal static Sprite GlowSprite()
        {
            if (_glow == null)
            {
                _glow = Build(128, (x, y) =>
                {
                    float r = Mathf.Sqrt(x * x + y * y);
                    if (r >= 1f)
                        return 0f;
                    float a = 1f - r;
                    return Mathf.Pow(a, 2.3f) * 0.92f + Mathf.Pow(a, 9f) * 0.35f;
                });
            }
            return _glow;
        }

        internal static Sprite RingSprite()
        {
            if (_ring == null)
            {
                _ring = Build(256, (x, y) =>
                {
                    float r = Mathf.Sqrt(x * x + y * y);
                    if (r < 0.80f || r >= 1f)
                        return 0f;
                    float t = (r - 0.80f) / 0.20f;
                    return Mathf.Pow(Mathf.Sin(t * Mathf.PI), 1.3f);
                });
            }
            return _ring;
        }

        internal static Sprite VortexA()
        {
            if (_vortexA == null)
                _vortexA = BuildVortex(256, 3, 1.35f, 3.4f);
            return _vortexA;
        }

        internal static Sprite VortexB()
        {
            if (_vortexB == null)
                _vortexB = BuildVortex(256, 2, -0.85f, 2.2f);
            return _vortexB;
        }

        internal static Sprite DotSprite()
        {
            if (_dot == null)
            {
                _dot = Build(32, (x, y) =>
                {
                    float r = Mathf.Sqrt(x * x + y * y);
                    if (r >= 1f)
                        return 0f;
                    return Mathf.Pow(1f - r, 3f);
                });
            }
            return _dot;
        }

        /// <summary>
        /// 横向光束贴图：U 方向是可无缝循环的能量条纹，V 方向为高斯能量剖面（中间亮两边透明）。
        /// 白色 + alpha，颜色由 RawImage.color 着色，配合 uvRect 滚动做出能量流向通道的效果。
        /// </summary>
        internal static Texture2D BeamTexture()
        {
            if (_beam != null)
                return _beam;

            const int w = 128;
            const int h = 32;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.name = "station-portal-beam";

            var cols = new Color[w * h];
            for (int j = 0; j < h; j++)
            {
                float v = (j / (float)(h - 1)) * 2f - 1f;
                float prof = Mathf.Exp(-v * v * 4.6f);
                for (int i = 0; i < w; i++)
                {
                    float u = i / (float)w;
                    // 两个完整周期，横向首尾无缝；条纹沿 U 方向流动
                    float flow = 0.55f + 0.45f * Mathf.Pow(0.5f + 0.5f * Mathf.Sin(u * Mathf.PI * 4f), 2.2f);
                    cols[j * w + i] = new Color(1f, 1f, 1f, Mathf.Clamp01(prof * flow));
                }
            }
            tex.SetPixels(cols);
            tex.Apply(false, false);
            _beam = tex;
            return _beam;
        }

        private static Sprite BuildVortex(int size, int arms, float twistRevs, float sharp)
        {
            return Build(size, (x, y) =>
            {
                float r = Mathf.Sqrt(x * x + y * y);
                if (r < 0.04f || r > 1f)
                    return 0f;

                float theta = Mathf.Atan2(y, x);
                float phase = arms * theta + twistRevs * Mathf.PI * 2f * r;
                float band = Mathf.Pow(0.5f + 0.5f * Mathf.Cos(phase), sharp);

                float envIn = Smooth(0.04f, 0.30f, r);
                float envOut = 1f - Smooth(0.78f, 1f, r);
                float env = envIn * envOut;

                return Mathf.Clamp01(band * env);
            });
        }

        /// <summary>GLSL 风格的 smoothstep(edge0, edge1, x)（Mathf.SmoothStep 是插值，语义不同）。</summary>
        private static float Smooth(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Sprite Build(int size, Func<float, float, float> alphaAt)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.name = "station-portal-art";

            var cols = new Color[size * size];
            float half = (size - 1) * 0.5f;
            for (int j = 0; j < size; j++)
            {
                float y = (j - half) / half;
                for (int i = 0; i < size; i++)
                {
                    float x = (i - half) / half;
                    float a = Mathf.Clamp01(alphaAt(x, y));
                    cols[j * size + i] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(cols);
            tex.Apply(false, false);

            Sprite sp = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f),
                                      100f, 0, SpriteMeshType.FullRect, new Vector4(1f, 1f, 1f, 1f));
            sp.hideFlags = HideFlags.HideAndDontSave;
            sp.name = "station-portal-art";
            return sp;
        }
    }
}
