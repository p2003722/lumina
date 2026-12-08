#!/bin/bash
set -e

PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$PROJECT_DIR"

echo "=========================================="
echo "🔆 开始构建 Lumina Release 正式版..."
echo "=========================================="

GIT_HASH=$(git rev-parse --short HEAD 2>/dev/null || echo "dev")

xcodebuild -project displaytool.xcodeproj \
           -scheme displaytool \
           -configuration Release \
           -derivedDataPath build \
           GIT_COMMIT_HASH="$GIT_HASH" \
           build -quiet

BUILD_APP_PATH="$PROJECT_DIR/build/Build/Products/Release/Lumina.app"
TARGET_APP_PATH="/Applications/Lumina.app"

if [ ! -d "$BUILD_APP_PATH" ]; then
    echo "❌ 构建失败：未找到 $BUILD_APP_PATH"
    exit 1
fi

echo "=========================================="
echo "📦 正在安装到 /Applications/Lumina.app ..."
echo "=========================================="

# 退出正在运行的旧版本
killall Lumina 2>/dev/null || true
sleep 1

# 清理并复制
rm -rf "$TARGET_APP_PATH"
cp -R "$BUILD_APP_PATH" "$TARGET_APP_PATH"

echo "=========================================="
echo "🚀 启动应用程序并注册开机自启..."
echo "=========================================="

# 打开应用
open "$TARGET_APP_PATH"

# 使用 AppleScript 注册到系统的登录项（开机自启）
osascript -e 'tell application "System Events"
    if not (exists login item "Lumina") then
        make login item at end with properties {path:"/Applications/Lumina.app", hidden:false, name:"Lumina"}
    end if
end tell'

echo "=========================================="
echo "✅ 安装完成！"
echo "  - 应用路径: $TARGET_APP_PATH"
echo "  - 开机自启: 已自动添加到系统登录项"
echo "  - 注意事项: 首次运行请在【系统设置 -> 隐私与安全性 -> 辅助功能】中授权 Lumina"
echo "=========================================="
