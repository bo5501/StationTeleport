#!/usr/bin/env bash
# 编译并部署到 r2modman 的 ceshi（测试档）profile。
# 换档：PROFILE=/c/.../profiles/xxx bash build.sh
set -e

ROOT="$(cd "$(dirname "$0")" && pwd)"
SRC="$ROOT/src/StationTeleport"
PROFILE="${PROFILE:-/c/Users/Administrator/AppData/Roaming/r2modmanPlus-local/DysonSphereProgram/profiles/ceshi}"
DEST="$PROFILE/BepInEx/plugins/PSD-StationTeleport"
DOTNET="/c/Program Files/dotnet/dotnet"

VERSION="$(sed -n 's/.*public const string Version = "\([0-9.]*\)".*/\1/p' "$SRC/C.cs" | head -1)"
[ -n "$VERSION" ] || { echo "!! 读不到版本号（C.cs 的 Version 常量）" >&2; exit 1; }

echo "== 1/2 编译 v$VERSION"
"$DOTNET" build "$SRC/StationTeleport.csproj" -c Release --nologo -v q

echo "== 2/2 部署到 $DEST"
mkdir -p "$DEST"
if ! cp "$SRC/bin/Release/DSPStationTeleport.dll" "$DEST/" 2>/dev/null; then
  echo "  [警告] DSPStationTeleport.dll 部署失败（游戏占用中？）。bin/Release 里的产物已就绪，退出游戏后重跑 build.sh 即可同步。"
fi
cp "$ROOT/README.md" "$DEST/README.md" 2>/dev/null || true
cp "$ROOT/CHANGELOG.md" "$DEST/CHANGELOG.md" 2>/dev/null || true
cp "$ROOT/icon.png" "$DEST/icon.png" 2>/dev/null || true

cat > "$DEST/manifest.json" <<JSON
{
  "name": "StationTeleport",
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

ls -l "$DEST"
echo "启动游戏后看日志: $PROFILE/BepInEx/LogOutput.log"
