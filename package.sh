#!/usr/bin/env bash
# 打 Thunderstore / r2modman 正式发布包：编译 → 组装 → 校验 → 输出 dist/<name>-<version>.zip
#
# 用法：
#   bash package.sh
#
# 产物结构（全部位于 zip 根目录，Thunderstore 要求）：
#   DSPStationTeleport.dll
#   manifest.json
#   icon.png        256x256
#   README.md
#   CHANGELOG.md
set -e

ROOT="$(cd "$(dirname "$0")" && pwd)"
SRC="$ROOT/src/StationTeleport"
DIST="$ROOT/dist"
STAGE="$DIST/stage"
NAME="StationTeleport"                # 必须与 manifest.name 一致
PY="/c/Users/Administrator/AppData/Local/Python/bin/python"

VERSION="$(sed -n 's/.*public const string Version = "\([0-9.]*\)".*/\1/p' "$SRC/C.cs" | head -1)"
if [ -z "$VERSION" ]; then
  echo "!! 读不到版本号（C.cs 的 Version 常量）" >&2
  exit 1
fi
ZIP="$DIST/$NAME-$VERSION.zip"

echo "== 1/5 编译（复用 build.sh，顺带同步测试档）"
bash "$ROOT/build.sh" > /tmp/pkg_build.log 2>&1 || { tail -30 /tmp/pkg_build.log; exit 1; }
grep -E "个错误|个警告|error " /tmp/pkg_build.log | tail -3 || true

DLL="$SRC/bin/Release/DSPStationTeleport.dll"
[ -f "$DLL" ] || { echo "!! 找不到 $DLL" >&2; exit 1; }

echo "== 2/5 组装 $VERSION"
rm -rf "$STAGE"
mkdir -p "$STAGE"
cp "$DLL" "$STAGE/DSPStationTeleport.dll"
cp "$ROOT/icon.png" "$STAGE/icon.png"
cp "$ROOT/README.md" "$STAGE/README.md"
cp "$ROOT/CHANGELOG.md" "$STAGE/CHANGELOG.md"

# manifest.json：Thunderstore 的 description 上限 250 字符；与 build.sh 本地部署用同一份描述。
cat > "$STAGE/manifest.json" <<JSON
{
  "name": "$NAME",
  "version_number": "$VERSION",
  "website_url": "",
  "description": "在星际物流 / 行星内物流列表每行加「传送」按钮，机甲发射激光激活空间通道，待目标星球数据与影像加载完成后传送到该物流站旁；星图点击星球也可「空间传送」。新增「曲率聚焦透镜」物品、配方与科技节点，每次传送消耗 1 个；兼容创世之书 / 星环。",
  "dependencies": [
    "xiaoye97-BepInEx-5.4.17",
    "xiaoye97-LDBTool-3.0.3",
    "CommonAPI-CommonAPI-1.6.7"
  ]
}
JSON

echo "== 3/5 打包"
"$PY" - "$STAGE" "$ZIP" <<'PY'
import os, sys, zipfile

stage, out = sys.argv[1], sys.argv[2]
os.makedirs(os.path.dirname(out), exist_ok=True)
# 固定时间戳，保证同样内容打出来的 zip 字节一致
FIXED = (2026, 12, 16, 0, 0, 0)
names = sorted(os.listdir(stage))
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for n in names:
        p = os.path.join(stage, n)
        info = zipfile.ZipInfo(n, FIXED)
        info.compress_type = zipfile.ZIP_DEFLATED
        info.external_attr = 0o644 << 16
        with open(p, "rb") as f:
            z.writestr(info, f.read())
print("zip:", out, os.path.getsize(out), "bytes,", len(names), "entries")
PY

echo "== 4/5 校验（Thunderstore 规则）"
"$PY" - "$ZIP" "$NAME" "$VERSION" "$DLL" <<'PY'
import hashlib, io, json, re, sys, zipfile
from PIL import Image

path, want_name, want_ver, dll_path = sys.argv[1:5]
ok = True

def bad(msg):
    global ok
    ok = False
    print("  [FAIL]", msg)

def good(msg):
    print("  [ OK ]", msg)

with zipfile.ZipFile(path) as z:
    names = z.namelist()
    print("  根目录条目:", ", ".join(names))

    for need in ("manifest.json", "README.md", "CHANGELOG.md", "icon.png", "DSPStationTeleport.dll"):
        if need in names:
            good("存在 " + need)
        else:
            bad("缺少根目录文件 " + need)

    for n in names:
        if "/" in n or "\\" in n:
            bad("条目不在根目录: " + n)

    # icon
    if "icon.png" in names:
        raw = z.read("icon.png")
        im = Image.open(io.BytesIO(raw))
        if im.size == (256, 256):
            good("icon.png 256x256 (%s, %d B)" % (im.mode, len(raw)))
        else:
            bad("icon.png 尺寸 %s，必须 256x256" % (im.size,))
        if im.format != "PNG":
            bad("icon 不是 PNG")
        if len(raw) > 1024 * 1024:
            bad("icon.png 超过 1MB")

    # manifest
    if "manifest.json" in names:
        m = json.loads(z.read("manifest.json").decode("utf-8"))
        for k in ("name", "version_number", "description", "dependencies", "website_url"):
            if k not in m:
                bad("manifest 缺字段 " + k)
        if not re.fullmatch(r"[A-Za-z0-9_]+", m.get("name", "")):
            bad("name 只能含字母/数字/下划线: %r" % (m.get("name"),))
        if m.get("name") != want_name:
            bad("name %r != 期望 %r" % (m.get("name"), want_name))
        if not re.fullmatch(r"\d+\.\d+\.\d+", m.get("version_number", "")):
            bad("version_number 不是 MAJOR.MINOR.PATCH: %r" % (m.get("version_number"),))
        if m.get("version_number") != want_ver:
            bad("version_number %r != C.cs 的 %r" % (m.get("version_number"), want_ver))
        d = m.get("description", "")
        if len(d) > 250:
            bad("description %d 字符，超过 250" % len(d))
        else:
            good("description %d 字符 (<=250)" % len(d))
        deps = m.get("dependencies", [])
        for need_dep in ("xiaoye97-BepInEx-5.4.17", "xiaoye97-LDBTool-3.0.3", "CommonAPI-CommonAPI-1.6.7"):
            if need_dep not in deps:
                bad("缺少必要依赖 " + need_dep)
        urls = [m.get("website_url", "")] + list(deps)
        for u in urls:
            if u and not re.fullmatch(r"https?://\S+", u) and not re.fullmatch(
                    r"[A-Za-z0-9_]+-[A-Za-z0-9_]+-\d+\.\d+\.\d+", u):
                bad("url/依赖格式可疑: %r" % (u,))
        good("依赖 %d 个: %s" % (len(deps), ", ".join(deps)))

    # dll
    if "DSPStationTeleport.dll" in names:
        blob = z.read("DSPStationTeleport.dll")
        disk = open(dll_path, "rb").read()
        if blob == disk:
            good("DSPStationTeleport.dll 与构建产物一致 (%d B, md5 %s)" %
                 (len(blob), hashlib.md5(blob).hexdigest()[:8]))
        else:
            bad("zip 里的 DLL 与构建产物不一致")
        if want_ver.encode("utf-16le") not in blob:
            bad("DLL 里找不到版本号字符串 %s" % want_ver)
        else:
            good("DLL 内含版本号字符串 %s" % want_ver)
        # 物品图标是否随 DLL 以嵌入资源形式打包（资源名含 lens_icon_80）
        if b"lens_icon_80" in blob:
            good("DLL 含嵌入物品图标资源 lens_icon_80")
        else:
            bad("DLL 里找不到嵌入资源 lens_icon_80")

    # 文本文件非空
    for t in ("README.md", "CHANGELOG.md"):
        if t in names:
            txt = z.read(t).decode("utf-8")
            if want_ver not in txt:
                bad(f"{t} 未提到当前版本 {want_ver}")
            else:
                good(f"{t} 非空且含版本号 {want_ver} ({len(txt)} 字符)")

print("  => " + ("全部通过" if ok else "有失败项"))
sys.exit(0 if ok else 1)
PY

echo "== 5/5 完成"
rm -rf "$STAGE"
ls -lh "$ZIP"
