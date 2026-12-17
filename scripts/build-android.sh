#!/usr/bin/env bash
# Build the signed Android release APK using only environment-provided tools.
# Requirements: JDK 17+ on PATH (or JAVA_HOME), Android SDK with platform 36
# and build-tools 35+ (ANDROID_HOME / ANDROID_SDK_ROOT, or sdk.dir in
# android/local.properties), and Gradle dependencies cached or network access.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VERSION="${VERSION:-$(tr -d '[:space:]' < "$ROOT/VERSION")}"
ANDROID_HOME="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-}}"

cd "$ROOT/android"
if [[ -z "$ANDROID_HOME" && -f local.properties ]]; then
  ANDROID_HOME="$(sed -n 's/^sdk\.dir=//p' local.properties | head -1)"
fi
if [[ -z "$ANDROID_HOME" ]]; then
  echo "未找到 Android SDK：请设置 ANDROID_HOME（或 ANDROID_SDK_ROOT），或写入 android/local.properties 的 sdk.dir。" >&2
  exit 1
fi
if [[ ! -d "$ANDROID_HOME" ]]; then
  echo "Android SDK 目录不存在: $ANDROID_HOME" >&2
  exit 1
fi
export ANDROID_HOME
export ANDROID_SDK_ROOT="$ANDROID_HOME"

# versionCode must increase for every published update. Allow an explicit
# override; otherwise derive major*10000 + minor*100 + patch from VERSION.
if [[ -z "${VERSION_CODE:-}" ]]; then
  CORE="${VERSION%%-*}"
  IFS='.' read -r V_MAJOR V_MINOR V_PATCH _ <<< "$CORE"
  V_MAJOR="${V_MAJOR:-1}"; V_MINOR="${V_MINOR:-0}"; V_PATCH="${V_PATCH:-0}"
  if [[ "$V_MAJOR" =~ ^[0-9]+$ && "$V_MINOR" =~ ^[0-9]+$ && "$V_PATCH" =~ ^[0-9]+$ ]]; then
    VERSION_CODE=$((V_MAJOR * 10000 + V_MINOR * 100 + V_PATCH))
  else
    VERSION_CODE=1
  fi
fi

if [[ ! -f local.properties || "${FORCE_LOCAL_PROPERTIES:-0}" == "1" ]]; then
  echo "sdk.dir=$ANDROID_HOME" > local.properties
fi

echo "==> 构建 Android APK（versionName=$VERSION, versionCode=$VERSION_CODE, SDK=$ANDROID_HOME）"
BUILD_ARGS=(":app:assembleRelease" "--console=plain" "-PversionName=$VERSION" "-PversionCode=$VERSION_CODE")
GRADLE_FLAGS=()
if [[ "${ANDROID_ONLINE:-0}" != "1" ]]; then
  if ./gradlew "${BUILD_ARGS[@]}" --offline; then
    :
  else
    echo "==> 离线构建失败，尝试联网解析 Gradle 依赖"
    ./gradlew "${BUILD_ARGS[@]}"
  fi
else
  ./gradlew "${BUILD_ARGS[@]}"
fi

APK="app/build/outputs/apk/release/app-release.apk"
if [[ ! -f "$APK" ]]; then
  echo "未找到构建产物: $APK" >&2
  exit 1
fi
mkdir -p "$ROOT/dist"
cp "$APK" "$ROOT/dist/GitHubGreen-$VERSION-android.apk"
echo "Android APK: dist/GitHubGreen-$VERSION-android.apk ($(du -h "$ROOT/dist/GitHubGreen-$VERSION-android.apk" | cut -f1))"
