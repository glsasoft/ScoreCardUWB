#!/usr/bin/env bash
# 构建 EasyTier VPN 签名 APK
#
# 必填环境变量（签名，密码不写进仓库）：
#   ET_KEYSTORE    签名库路径，例如 mqtt-music-android/rk3399.jks 或 wogemu.jks
#   ET_KS_PASS     keystore 密码
#   ET_KEY_ALIAS   密钥别名，默认 wogemu
#   ET_KEY_PASS    密钥密码，默认同 ET_KS_PASS
#
# 可选环境变量：
#   ET_ABI               目标 ABI，默认 arm64-v8a；32 位盒子用 armeabi-v7a
#   PROTOC               protoc 路径（默认从 PATH 查找）
#   ANDROID_HOME         Android SDK（默认 ~/Library/Android/sdk）
#   ANDROID_NDK_HOME     NDK 路径（默认取 SDK 里最新的 ndk）
#   ANDROID_BUILD_TOOLS  build-tools 版本（默认 33.0.1）
#   ET_APK_OUT           额外把最终 APK 复制到该路径，例如 ../apk/etvpn-rk3399.apk
set -euo pipefail

cd "$(dirname "$0")"
ROOT="$PWD"

: "${ET_KEYSTORE:?请设置 ET_KEYSTORE}"
: "${ET_KS_PASS:?请设置 ET_KS_PASS}"
ET_KEY_ALIAS="${ET_KEY_ALIAS:-wogemu}"
ET_KEY_PASS="${ET_KEY_PASS:-$ET_KS_PASS}"
ET_ABI="${ET_ABI:-arm64-v8a}"

case "$ET_ABI" in
    arm64-v8a|armeabi-v7a) ;;
    *)
        echo "不支持的 ET_ABI=$ET_ABI（仅支持 arm64-v8a / armeabi-v7a）"
        exit 1
        ;;
esac

ANDROID_HOME="${ANDROID_HOME:-$HOME/Library/Android/sdk}"
BUILD_TOOLS="$ANDROID_HOME/build-tools/${ANDROID_BUILD_TOOLS:-33.0.1}"
PLATFORM_JAR="$ANDROID_HOME/platforms/android-33/android.jar"
if [ -z "${ANDROID_NDK_HOME:-}" ]; then
    ANDROID_NDK_HOME="$ANDROID_HOME/ndk/$(ls "$ANDROID_HOME/ndk" | sort -V | tail -1)"
fi
export ANDROID_NDK_HOME

if [ -z "${PROTOC:-}" ]; then
    PROTOC="$(command -v protoc || true)"
fi
[ -x "${PROTOC:-}" ] || { echo "找不到 protoc，请安装或设置 PROTOC"; exit 1; }
export PROTOC

command -v cargo-ndk >/dev/null || cargo install cargo-ndk

OUT="$ROOT/out"
rm -rf "$OUT"
mkdir -p "$OUT/classes" "$OUT/dex"

echo "==> 编译 Rust 动态库 (${ET_ABI})"
cargo ndk -t "${ET_ABI}" --platform 24 -o "$OUT/stage/lib" build --release

echo "==> 编译 Java 并转 dex"
javac -encoding UTF-8 -source 8 -target 8 -bootclasspath "$PLATFORM_JAR" \
    -d "$OUT/classes" $(find java -name '*.java')
"$BUILD_TOOLS/d8" --lib "$PLATFORM_JAR" --min-api 24 --output "$OUT/dex" \
    $(find "$OUT/classes" -name '*.class')

echo "==> 编译资源并打包 APK"
RES_FLAT="$OUT/res_flat"
mkdir -p "$RES_FLAT"
if [ ! -d res ]; then
    echo "未找到 res 目录"
    exit 1
fi
find res -type f -print0 | sort -z | xargs -0 "$BUILD_TOOLS/aapt2" compile -o "$RES_FLAT"
FLAT_ARGS=()
while IFS= read -r flat; do
    FLAT_ARGS+=("$flat")
done <<EOF
$(find "$RES_FLAT" -name '*.flat' | sort)
EOF
if [ "${#FLAT_ARGS[@]}" -eq 0 ]; then
    echo "资源编译未产出 flat 文件"
    exit 1
fi
"$BUILD_TOOLS/aapt2" link -I "$PLATFORM_JAR" --manifest AndroidManifest.xml \
    --min-sdk-version 24 --target-sdk-version 27 \
    -o "$OUT/base.apk" "${FLAT_ARGS[@]}"
(cd "$OUT/dex" && zip -q "$OUT/base.apk" classes.dex)
(cd "$OUT/stage" && zip -q -r "$OUT/base.apk" lib)

echo "==> 对齐并平台签名"
"$BUILD_TOOLS/zipalign" -f 4 "$OUT/base.apk" "$OUT/aligned.apk"
"$BUILD_TOOLS/apksigner" sign \
    --ks "$ET_KEYSTORE" --ks-pass "pass:$ET_KS_PASS" \
    --ks-key-alias "$ET_KEY_ALIAS" --key-pass "pass:$ET_KEY_PASS" \
    --out "$OUT/etvpn.apk" "$OUT/aligned.apk"
"$BUILD_TOOLS/apksigner" verify --print-certs "$OUT/etvpn.apk" | head -3

if [ -n "${ET_APK_OUT:-}" ]; then
    mkdir -p "$(dirname "$ET_APK_OUT")"
    cp "$OUT/etvpn.apk" "$ET_APK_OUT"
    echo "已复制: $ET_APK_OUT"
fi

echo "完成: $OUT/etvpn.apk"
