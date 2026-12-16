using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using CommonAPI.Systems;
using HarmonyLib;
using UnityEngine;
using xiaoye97;

namespace StationTeleport
{
    /// <summary>
    /// 新物品「曲率聚焦透镜」+ 配方 + 科技节点。
    ///
    /// 走 CommonAPI（中英文本地化）+ LDBTool（proto 进表），时序与同环境可用的 EnergyHub 一致：
    ///   Awake：注册本地化字符串，构造 ItemProto / RecipeProto / TechProto 骨架交给 LDBTool.PreAddProto；
    ///   LDBTool 的 PostAddDataAction（VFPreload.InvokeOnLoadWorkEnded 后置，原版表已建好）：
    ///     · 给科技节点找锚点（解锁「高效翘曲器」/「空间翘曲器」的科技）、定坐标 / 前置 / 图标，Preload + Preload2；
    ///     · 给物品挂运行时生成的 80x80 图标（IconPath 留空，Preload 会保留 _iconSprite）；
    ///     · ItemProto.Preload → RecipeProto.Preload（这时候配方 / 科技都已在表里，maincraft / preTech 才能关联上）；
    ///     · 补跑 InitItemIds / InitItemIndices / InitProductionMask（VFPreload 主流程的 Init* 早于我们进表）。
    /// 之后 LDBTool 自己还会再跑一次 Init* + IconSet.Create，把我们的图标拷进 2000x2000 图集。
    /// </summary>
    internal static class Protos
    {
        public static bool Registered { get; private set; }
        public static bool Preloaded { get; private set; }
        /// <summary>LDBTool 的 PostAddDataAction（Post Loading 阶段，Pre 批次已进表）是否已回调过。</summary>
        public static bool PostAddFired { get; private set; }
        public static bool TechOk { get; private set; }
        public static string TechAnchorNote = "";

        private static ItemProto _item;
        private static RecipeProto _recipe;
        private static TechProto _tech;
        private static TechProto _anchor;
        private static Sprite _icon;

        private static readonly AccessTools.FieldRef<ItemProto, Sprite> _iconRef =
            AccessTools.FieldRefAccess<ItemProto, Sprite>("_iconSprite");

        // ---------------- 1) Awake：提交 proto 骨架 ----------------

        public static void Register()
        {
            if (Registered)
                return;

            try
            {
                RegisterStrings();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("注册本地化字符串失败: " + ex.Message);
            }

            // 物品：材料 / 组件类，无模型、不可建造（与原版引力透镜 / 空间翘曲器同类型）
            _item = new ItemProto
            {
                ID = C.LensItemId,
                Name = C.LItemName,
                SID = "",
                Type = EItemType.Component,
                SubID = 0,
                MiningFrom = "",
                ProduceFrom = "",
                StackSize = C.LensStackSize,
                Grade = 0,
                Upgrades = new int[0],
                IsFluid = false,
                IsEntity = false,
                CanBuild = false,
                BuildInGas = false,
                ModelIndex = 0,
                ModelCount = 0,
                HpMax = 1,
                IconPath = "",              // 空 → 保留运行时挂上的 _iconSprite
                IconTag = "qjlj",           // 富文本图标标签 \qjlj;
                Description = C.LItemDesc,
                GridIndex = C.LensGridIndex,
                BuildIndex = 0,
                BuildMode = 0,
                UnlockKey = 0,
                PreTechOverride = 0,
                DescFields = new int[0],
                Productive = true,
            };
            LDBTool.PreAddProto(_item);

            // 配方：空间翘曲器 ×1 + 黑雾引力透镜 ×1 → 曲率聚焦透镜 ×1（组装机 / 手工）
            _recipe = new RecipeProto
            {
                ID = C.LensRecipeId,
                Name = C.LRecipeName,
                SID = "",
                Type = ERecipeType.Assemble,
                Handcraft = true,
                Explicit = false,
                TimeSpend = C.LensTimeSpend,
                Items = new[] { C.WarperItemId, C.DarkFogLensItemId },
                ItemCounts = new[] { 1, 1 },
                Results = new[] { C.LensItemId },
                ResultCounts = new[] { 1 },
                GridIndex = C.LensGridIndex,
                IconPath = "",              // 空 → 继承产物物品图标
                IconTag = "",
                Description = C.LRecipeDesc,
                NonProductive = false,
            };
            LDBTool.PreAddProto(_recipe);

            // 科技节点骨架：位置 / 前置 / 图标在 PreloadAll 里按实际科技表定
            _tech = new TechProto
            {
                ID = C.LensTechId,
                Name = C.LTechName,
                SID = "",
                sid = "",
                Desc = C.LTechDesc,
                Conclusion = C.LTechConclusion,
                Published = true,
                IsHiddenTech = false,
                IsObsolete = false,

                PreItem = new int[0],
                PreTechs = new int[0],
                PreTechsImplicit = new int[0],
                PreTechsMax = false,
                PropertyOverrideItems = new int[0],
                PropertyItemCounts = new int[0],
                UnlockRecipes = new[] { C.LensRecipeId },
                UnlockFunctions = new int[0],
                UnlockValues = new double[0],
                AddItems = new int[0],
                AddItemCounts = new int[0],

                Items = new[] { C.MatrixEnergyId, C.MatrixGravityId },
                ItemPoints = new[] { C.LensTechItemPoints, C.LensTechItemPoints },
                IsLabTech = true,
                Level = 0,
                MaxLevel = 0,
                LevelCoef1 = 0,
                LevelCoef2 = 0,
                HashNeeded = 144000L,

                IconPath = "Icons/Tech/1509",   // 先用原版一条科技图标，LayoutTech 里换成锚点的
                IconTag = "",
                Position = Vector2.zero,
            };
            LDBTool.PreAddProto(_tech);

            // LDBTool 在 VFPreload.InvokeOnLoadWorkEnded 后置里回调：此刻 Pre 批次已加入 LDB 表
            LDBTool.PostAddDataAction += OnPostAdd;

            Registered = true;
            Plugin.Log.LogInfo("已注册曲率聚焦透镜 proto 骨架: item=" + C.LensItemId +
                               " recipe=" + C.LensRecipeId + " tech=" + C.LensTechId);
        }

        // ---------------- 2) PostAdd：定位科技 / 挂图标 / Preload 全部 ----------------

        private static void OnPostAdd()
        {
            PostAddFired = true;
            PreloadAll(true);
        }

        public static void PreloadAll()
        {
            PreloadAll(false);
        }

        private static void PreloadAll(bool fromPostAdd)
        {
            if (Preloaded)
                return;

            // 必须等 LDBTool 的 Pre Loading 把 Pre 批次（8250 / 360 / 1997）加进表之后再预加载。
            // 否则：
            //   ① EnsureInTables 会自行把 proto 追加进表，随后 LDBTool 的 Pre Loading 又 Add 一次 → 表里出现重复的 360；
            //   ② LDBTool.AddProtosToSet 对每个 RecipeProto 会把 recipe.ID 追加到 preTech.UnlockRecipes /
            //      unlockRecipeArray —— 我们提前 Preload 后 recipe.preTech 已指向本科技，LDBTool 再 Add 一次就多出一份
            //      → 科技面板「解锁」区显示两个相同的配方图标。
            if (!fromPostAdd && !PostAddFired && LDBTool.PostAddDataAction != null)
                return;

            if (LDB.items == null || LDB.items.dataArray == null ||
                LDB.recipes == null || LDB.recipes.dataArray == null ||
                LDB.techs == null || LDB.techs.dataArray == null)
                return;

            try
            {
                // 兜底：LDBTool 的 PreAdd 没落地时自行追加进表（幂等）
                EnsureInTables();

                // 配方原料按 id / 名字解析（版本差异时兜底）
                ResolveRecipeItems();

                // 科技节点：坐标 / 前置 / 图标 + Preload + Preload2
                try
                {
                    LayoutTech();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning("科技节点布局失败: " + ex);
                }

                // 兜底：节点确实建不出来（没找到锚点）时把物品改成永远解锁，至少别让配方永远锁着
                if (!TechOk)
                {
                    _item.UnlockKey = -1;
                    Plugin.Log.LogWarning("科技节点未就位：曲率聚焦透镜改为「永远解锁」兜底");
                }

                // 图标：必须在 ItemProto.Preload 之前塞进 _iconSprite（IconPath 为空）
                ApplyIcon();

                // 物品 Preload：建立 maincraft / recipes / rawMats / preTech
                int itemIdx = IndexOf(LDB.items.dataArray, _item);
                try
                {
                    _item.Preload(itemIdx);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError("ItemProto.Preload 失败: " + ex);
                }

                // 配方 Preload：继承物品图标、productive、preTech
                int recipeIdx = IndexOf(LDB.recipes.dataArray, _recipe);
                try
                {
                    _recipe.Preload(recipeIdx);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError("RecipeProto.Preload 失败: " + ex);
                }

                // 补跑全量初始化（主 VFPreload 的 Init* 早于我们进表；LDBTool 之后只会重跑其中一部分）
                try
                {
                    ItemProto.InitItemIds();
                    ItemProto.InitItemIndices();
                    ItemProto.InitProductionMask();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning("补跑 ItemProto 初始化失败: " + ex.Message);
                }

                Preloaded = true;
                Plugin.Log.LogInfo("曲率聚焦透镜 proto 预加载完成: itemIndex=" + _item.index +
                                   " recipeIndex=" + _recipe.index +
                                   " icon=" + (_item.iconSprite != null ? "ok" : "null") +
                                   " techId=" + _tech.ID +
                                   " pos=(" + _tech.Position.x.ToString("0") + "," + _tech.Position.y.ToString("0") + ")" +
                                   " anchor=" + (_anchor != null ? _anchor.ID + "「" + _anchor.name + "」(" + TechAnchorNote + ")" : "无") +
                                   " recipePreTech=" + (_recipe.preTech != null ? _recipe.preTech.ID.ToString() : "null") +
                                   " itemPreTech=" + (_item.preTech != null ? _item.preTech.ID.ToString() : "null"));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("proto 预加载异常: " + ex);
            }
        }

        // ---------------- 科技节点 ----------------

        private static void LayoutTech()
        {
            TechProto[] all = LDB.techs.dataArray;
            TechProto me = FindTech(all, C.LensTechId);
            if (me == null)
                return;
            _tech = me;
            if (_tech.Name != C.LTechName)
                return; // 这个 id 被别的 MOD 占了，不动它

            TechProto anchor = FindAnchorTech(all);
            if (anchor == null)
            {
                Plugin.Log.LogWarning("科技节点：找不到锚点科技（高效翘曲器 / 空间翘曲器），跳过定位");
                return;
            }
            _anchor = anchor;

            _tech.PreTechs = new[] { anchor.ID };
            _tech.PreTechsImplicit = new int[0];
            _tech.PreTechsMax = false;
            _tech.Position = FindFreePos(anchor, all, _tech.ID);
            _tech.HashNeeded = anchor.GetHashNeeded(anchor.Level);
            _tech.IconPath = string.IsNullOrEmpty(anchor.IconPath) ? "Icons/Tech/1509" : anchor.IconPath;
            _tech.IconTag = "";
            _tech.Published = true;
            _tech.IsHiddenTech = false;
            _tech.UnlockRecipes = new[] { C.LensRecipeId };

            try { _tech.Preload(); }
            catch (Exception ex) { Plugin.Log.LogWarning("科技节点 Preload 失败: " + ex.Message); }
            try { _tech.Preload2(); }
            catch (Exception ex) { Plugin.Log.LogWarning("科技节点 Preload2 失败: " + ex.Message); }
            // 母节点的 postTechArray 也要重算，科技树才会从锚点画连线到本节点
            try { anchor.Preload2(); }
            catch (Exception ex) { Plugin.Log.LogWarning("锚点科技 Preload2 失败: " + ex.Message); }

            TechOk = true;
            Plugin.Log.LogInfo("科技节点已就位: id=" + _tech.ID + " 前置=#" + anchor.ID +
                               "「" + anchor.name + "」(" + TechAnchorNote + ")" +
                               " 坐标=(" + _tech.Position.x.ToString("0") + "," + _tech.Position.y.ToString("0") + ")" +
                               " 需要hash=" + _tech.HashNeeded);
        }

        /// <summary>
        /// 锚点优先级：
        ///   1. 解锁「空间翘曲器（高级）」配方 (id 79) 的科技 —— 原版是「高效翘曲器」，在引力波折射 → 奇异物质这条曲速支线上；
        ///   2. 解锁「空间翘曲器」配方 (id 78) 的科技；
        ///   3. 按名字兜底（高效翘曲器 / 空间翘曲器 / Space Warper）。
        /// </summary>
        private static TechProto FindAnchorTech(TechProto[] all)
        {
            TechProto a = FindTechByRecipe(all, C.AdvancedWarperRecipeId);
            if (a != null)
            {
                TechAnchorNote = "高效翘曲器支线";
                return a;
            }
            a = FindTechByRecipe(all, C.WarperRecipeId);
            if (a != null)
            {
                TechAnchorNote = "空间翘曲器支线";
                return a;
            }

            string[] keys = { "高效翘曲器", "空间翘曲器", "曲率引擎", "Space Warper", "Gravitational Wave" };
            for (int i = 0; i < all.Length; i++)
            {
                TechProto t = all[i];
                if (t == null || t.ID <= 0 || t.ID >= 2000 || t.ID == C.LensTechId)
                    continue;
                for (int k = 0; k < keys.Length; k++)
                {
                    if (Has(t.name, keys[k]) || Has(t.Name, keys[k]))
                    {
                        TechAnchorNote = "按名称兜底";
                        return t;
                    }
                }
            }
            return null;
        }

        private static TechProto FindTechByRecipe(TechProto[] all, int recipeId)
        {
            TechProto best = null;
            for (int i = 0; i < all.Length; i++)
            {
                TechProto t = all[i];
                if (t == null || t.ID <= 0 || t.ID >= 2000 || t.ID == C.LensTechId || t.UnlockRecipes == null)
                    continue;
                bool hit = false;
                for (int k = 0; k < t.UnlockRecipes.Length; k++)
                {
                    if (t.UnlockRecipes[k] == recipeId)
                    {
                        hit = true;
                        break;
                    }
                }
                if (!hit)
                    continue;
                // 同一配方被多条科技解锁时，取科技树上更靠后（更晚解锁）的那条
                if (best == null || t.Position.x > best.Position.x ||
                    (t.Position.x == best.Position.x && t.Position.y > best.Position.y))
                    best = t;
            }
            return best;
        }

        /// <summary>在锚点右下方逐格找空位（科技树相邻两列 / 两行坐标差 4，见 UITechTree.GetSqueezedPos）。</summary>
        private static Vector2 FindFreePos(TechProto anchor, TechProto[] all, int selfId)
        {
            var used = new HashSet<long>();
            for (int i = 0; i < all.Length; i++)
            {
                TechProto t = all[i];
                if (t == null || t.ID == selfId)
                    continue;
                used.Add(Pack(Mathf.RoundToInt(t.Position.x), Mathf.RoundToInt(t.Position.y)));
            }

            int sx = Mathf.RoundToInt(anchor.Position.x);
            int sy = Mathf.RoundToInt(anchor.Position.y);
            const int c = 4;
            const int r = 4;
            int[] dx = { c, 0, c, -c, 2 * c, 0, -c, 2 * c, c, 0, 3 * c, c, c };
            int[] dy = { -r, -r, 0, -r, -r, -2 * r, 0, 0, -2 * r, -3 * r, -r, -3 * r, -4 * r };
            for (int i = 0; i < dx.Length; i++)
            {
                int x = sx + dx[i];
                int y = sy + dy[i];
                if (Mathf.Abs(y) > 400)
                    continue;
                if (!used.Contains(Pack(x, y)))
                    return new Vector2(x, y);
            }

            for (int col = 1; col <= 8; col++)
            {
                for (int row = 1; row <= 10; row++)
                {
                    int x = sx + col * c;
                    int y = sy - row * r;
                    if (Mathf.Abs(y) <= 400 && !used.Contains(Pack(x, y)))
                        return new Vector2(x, y);
                }
            }
            return new Vector2(sx, sy - r);
        }

        private static long Pack(int x, int y)
        {
            return ((long)x << 32) | (uint)y;
        }

        private static TechProto FindTech(TechProto[] all, int id)
        {
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].ID == id)
                    return all[i];
            }
            return null;
        }

        // ---------------- 配方原料 ----------------

        private static void ResolveRecipeItems()
        {
            int warper = C.WarperItemId;
            int darkFog = C.DarkFogLensItemId;

            if (SelectItem(warper) == null)
                warper = FindItemByName("空间翘曲器", "Space Warper");
            if (SelectItem(darkFog) == null)
                darkFog = FindItemByName("黑雾引力透镜", "Dark Fog Graviton Lens");
            if (darkFog <= 0)
                darkFog = FindItemByName("引力透镜", "Graviton Lens"); // 老版本没黑雾引力透镜时的降级

            if (warper > 0 && darkFog > 0)
            {
                _recipe.Items = new[] { warper, darkFog };
                _recipe.ItemCounts = new[] { 1, 1 };
                Plugin.Log.LogInfo("曲率聚焦透镜配方: 空间翘曲器#" + warper + "×1 + 黑雾引力透镜#" + darkFog + "×1 → 曲率聚焦透镜#" + C.LensItemId + "×1");
            }
            else
            {
                Plugin.Log.LogWarning("曲率聚焦透镜配方：原料解析失败 warper=" + warper + " darkFog=" + darkFog);
            }
        }

        private static ItemProto SelectItem(int id)
        {
            try
            {
                return LDB.items != null ? LDB.items.Select(id) : null;
            }
            catch
            {
                return null;
            }
        }

        private static int FindItemByName(params string[] keys)
        {
            ItemProto[] arr = LDB.items != null ? LDB.items.dataArray : null;
            if (arr == null)
                return 0;
            int loose = 0;
            int looseLen = int.MaxValue;
            for (int i = 0; i < arr.Length; i++)
            {
                ItemProto p = arr[i];
                if (p == null || p.ID <= 0 || p.ID == C.LensItemId || p.ID >= 12000)
                    continue;
                string a = p.name;
                string b = p.Name;
                for (int k = 0; k < keys.Length; k++)
                {
                    if (Eq(a, keys[k]) || Eq(b, keys[k]))
                        return p.ID;
                }
                for (int k = 0; k < keys.Length; k++)
                {
                    if (Has(a, keys[k]) || Has(b, keys[k]))
                    {
                        int len = a != null ? a.Length : 0;
                        if (len < looseLen)
                        {
                            looseLen = len;
                            loose = p.ID;
                        }
                        break;
                    }
                }
            }
            return loose;
        }

        private static bool Eq(string s, string key)
        {
            return !string.IsNullOrEmpty(s) &&
                   string.Equals(s.Trim(), key, StringComparison.OrdinalIgnoreCase);
        }

        private static bool Has(string s, string key)
        {
            return !string.IsNullOrEmpty(s) &&
                   s.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ---------------- 图标（嵌入的 80x80 PNG） ----------------

        private static void ApplyIcon()
        {
            if (_item == null || _iconRef == null)
                return;
            try
            {
                if (_iconRef(_item) != null)
                    return;
                if (_icon == null)
                    _icon = BuildIcon();
                if (_icon != null)
                    _iconRef(_item) = _icon;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("挂曲率聚焦透镜图标失败: " + ex.Message);
            }
        }

        private static Sprite BuildIcon()
        {
            // 读嵌入资源 PNG（80x80，带透明通道也无妨）→ 转成 80x80 ARGB32 纹理（IconSet.Create 用 CopyTexture 拷 80x80）
            byte[] png = null;
            Assembly asm = typeof(Protos).Assembly;
            string resName = "StationTeleport.Assets.lens_icon_80.png";
            using (Stream s = asm.GetManifestResourceStream(resName))
            {
                if (s != null)
                {
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        png = ms.ToArray();
                    }
                }
            }
            if (png == null)
            {
                string[] names = asm.GetManifestResourceNames();
                for (int i = 0; i < names.Length; i++)
                {
                    if (names[i].EndsWith("lens_icon_80.png", StringComparison.OrdinalIgnoreCase))
                    {
                        using (Stream s = asm.GetManifestResourceStream(names[i]))
                        using (var ms = new MemoryStream())
                        {
                            if (s != null)
                            {
                                s.CopyTo(ms);
                                png = ms.ToArray();
                            }
                        }
                        break;
                    }
                }
            }
            if (png == null || png.Length == 0)
            {
                Plugin.Log.LogWarning("找不到嵌入图标资源 lens_icon_80.png");
                return null;
            }

            Texture2D src = null;
            try
            {
                src = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!src.LoadImage(png, false))
                {
                    Plugin.Log.LogWarning("解码曲率聚焦透镜图标 PNG 失败");
                    return null;
                }

                const int N = 80;
                Texture2D tex = new Texture2D(N, N, TextureFormat.ARGB32, false);
                tex.name = "station-teleport-lens-icon";
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                tex.hideFlags = HideFlags.HideAndDontSave;

                Color[] px = src.GetPixels();   // 已按 80x80 生成；若尺寸不同则双线性重采样兜底
                int sw = src.width, sh = src.height;
                Color[] dst = new Color[N * N];
                if (sw == N && sh == N)
                {
                    Array.Copy(px, dst, dst.Length);
                }
                else
                {
                    for (int y = 0; y < N; y++)
                    {
                        float fy = (y + 0.5f) / N * sh - 0.5f;
                        int y0 = Mathf.Clamp(Mathf.FloorToInt(fy), 0, sh - 1);
                        int y1 = Mathf.Min(y0 + 1, sh - 1);
                        float ty = Mathf.Clamp01(fy - y0);
                        for (int x = 0; x < N; x++)
                        {
                            float fx = (x + 0.5f) / N * sw - 0.5f;
                            int x0 = Mathf.Clamp(Mathf.FloorToInt(fx), 0, sw - 1);
                            int x1 = Mathf.Min(x0 + 1, sw - 1);
                            float tx = Mathf.Clamp01(fx - x0);
                            Color c00 = px[y0 * sw + x0], c10 = px[y0 * sw + x1];
                            Color c01 = px[y1 * sw + x0], c11 = px[y1 * sw + x1];
                            dst[y * N + x] = Color.Lerp(Color.Lerp(c00, c10, tx), Color.Lerp(c01, c11, tx), ty);
                        }
                    }
                }

                tex.SetPixels(dst);
                tex.Apply(false, false);
                Sprite sp = Sprite.Create(tex, new Rect(0, 0, N, N), new Vector2(0.5f, 0.5f), 100f,
                                          0, SpriteMeshType.FullRect);
                sp.name = "station-teleport-lens-icon";
                sp.hideFlags = HideFlags.HideAndDontSave;
                return sp;
            }
            finally
            {
                if (src != null)
                    UnityEngine.Object.Destroy(src);
            }
        }

        // ---------------- 表兜底 ----------------

        private static void EnsureInTables()
        {
            try
            {
                if (_item != null && FindBy(() => LDB.items.dataArray, p => p.ID == C.LensItemId) == null)
                    AppendProto(LDB.items, _item, C.LensItemId, "物品");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("补物品 proto 失败: " + ex.Message);
            }
            try
            {
                if (_recipe != null && FindBy(() => LDB.recipes.dataArray, p => p.ID == C.LensRecipeId) == null)
                    AppendProto(LDB.recipes, _recipe, C.LensRecipeId, "配方");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("补配方 proto 失败: " + ex.Message);
            }
            try
            {
                if (_tech != null && FindTech(LDB.techs.dataArray, C.LensTechId) == null)
                    AppendProto(LDB.techs, _tech, C.LensTechId, "科技");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("补科技 proto 失败: " + ex.Message);
            }
        }

        private static T FindBy<T>(Func<T[]> getter, Func<T, bool> match) where T : Proto
        {
            T[] arr = getter();
            if (arr == null)
                return null;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] != null && match(arr[i]))
                    return arr[i];
            }
            return null;
        }

        private static void AppendProto<T>(ProtoSet<T> set, T proto, int id, string label) where T : Proto
        {
            T[] arr = set.dataArray;
            int n = arr.Length;
            Array.Resize(ref set.dataArray, n + 1);
            set.dataArray[n] = proto;

            try
            {
                Type bt = typeof(ProtoSet<T>);
                FieldInfo f = bt.GetField("dataIndices", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (f == null && bt.BaseType != null)
                    f = bt.BaseType.GetField("dataIndices", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var dict = f != null ? f.GetValue(set) as Dictionary<int, int> : null;
                if (dict != null)
                    dict[id] = n;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning(label + "：补 dataIndices 失败: " + ex.Message);
            }
            Plugin.Log.LogWarning(label + "：LDBTool PreAdd 未落地，已自行追加进表 id=" + id + " index=" + n);
        }

        private static int IndexOf<T>(T[] arr, T target) where T : class
        {
            if (arr == null || target == null)
                return 0;
            for (int i = 0; i < arr.Length; i++)
            {
                if (ReferenceEquals(arr[i], target))
                    return i;
            }
            return 0;
        }

        // ---------------- 老存档科技状态兜底 ----------------

        /// <summary>
        /// 老存档读档时 TechState 由 GameHistoryData.Import 按当前科技表补建；这里再兜底一次：
        /// 万一某条缺失 / 被写成默认值（hashNeeded=6000000），按 proto 的真实数值补一条。
        /// </summary>
        public static void EnsureTechState()
        {
            if (!TechOk || _tech == null || GameMain.data == null || GameMain.history == null)
                return;
            try
            {
                var states = GameMain.history.techStates;
                if (states == null || LDB.techs == null)
                    return;
                TechProto proto = LDB.techs.Select(_tech.ID) ?? _tech;
                if (proto.ID != C.LensTechId || proto.Items == null || proto.Items.Length == 0)
                    return;

                int upoint = proto.ItemPoints != null && proto.ItemPoints.Length > 0 ? proto.ItemPoints[0] : 0;
                long expect = proto.GetHashNeeded(proto.Level);
                if (!states.ContainsKey(proto.ID))
                {
                    states[proto.ID] = new TechState(false, proto.Level, proto.MaxLevel, 0L, expect, upoint);
                    Plugin.Log.LogInfo("科技：已补建科技状态 #" + proto.ID + "（需要 hash=" + expect + "）");
                    return;
                }
                TechState st = states[proto.ID];
                if (!st.unlocked && st.hashUploaded == 0L && st.hashNeeded != expect)
                {
                    states[proto.ID] = new TechState(false, proto.Level, proto.MaxLevel, 0L, expect, upoint);
                    Plugin.Log.LogInfo("科技：修正科技状态 #" + proto.ID + "（hashNeeded " + st.hashNeeded + " → " + expect + "）");
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogWarning("科技状态兜底失败: " + ex.Message);
            }
        }

        // ---------------- 本地化 ----------------

        private static void RegisterStrings()
        {
            ProtoRegistry.RegisterString(C.LItemName, "Curvature Focusing Lens", "曲率聚焦透镜");
            ProtoRegistry.RegisterString(C.LItemDesc,
                "A focusing lens fused from a Space Warper and a Dark Fog Graviton Lens. " +
                "It stabilizes and focuses the curvature field around a spatial gateway.\n" +
                "Consumed 1 per teleport: every logistics-station teleport and every " +
                "planet \"Space Teleport\" from the star map consumes 1 Curvature Focusing Lens.\n" +
                "Crafted in an Assembler (or by hand) from 1 Space Warper + 1 Dark Fog Graviton Lens.",
                "由空间翘曲器与黑雾引力透镜熔合加工而成的聚焦透镜，能稳定折叠并聚焦空间通道周围的曲率场。\n" +
                "【用途】每次启动物流站空间传送消耗 1 个：物流站列表的「传送」按钮、星图里点击星球后的「空间传送」按钮都会消耗。\n" +
                "【制造】在组装机（或手工）用 1 个空间翘曲器 + 1 个黑雾引力透镜加工而成。");
            ProtoRegistry.RegisterString(C.LRecipeName, "Curvature Focusing Lens", "曲率聚焦透镜");
            ProtoRegistry.RegisterString(C.LRecipeDesc,
                "Process 1 Space Warper and 1 Dark Fog Graviton Lens into 1 Curvature Focusing Lens.",
                "用 1 个空间翘曲器和 1 个黑雾引力透镜加工成 1 个曲率聚焦透镜。");
            ProtoRegistry.RegisterString(C.LTechName, "Curvature Focusing Lens", "曲率聚焦透镜");
            ProtoRegistry.RegisterString(C.LTechDesc,
                "Fold a Space Warper's curvature field through a Dark Fog Graviton Lens so it locks onto " +
                "a destination before the gateway opens.\n" +
                "Unlocks crafting of the Curvature Focusing Lens: consumed 1 per logistics-station " +
                "space teleport (station list button or star map planet Space Teleport).",
                "把空间翘曲器的曲率场经由黑雾引力透镜聚焦，使空间通道在开启前就锁定目的地。\n" +
                "解锁「曲率聚焦透镜」的制造配方：每次物流站空间传送消耗 1 个" +
                "（物流站列表的「传送」按钮 / 星图里点击星球后的「空间传送」都会消耗）。\n" +
                "\n" +
                "研究材料：粒子矩阵 + 引力矩阵。\n" +
                "制造材料：空间翘曲器 ×1 + 黑雾引力透镜 ×1。");
            ProtoRegistry.RegisterString(C.LTechConclusion,
                "Unlocks the Curvature Focusing Lens recipe.",
                "解锁「曲率聚焦透镜」的制造配方。");
            ProtoRegistry.RegisterString(C.LStarmapBtn, "Space Teleport", "空间传送");
        }
    }
}
