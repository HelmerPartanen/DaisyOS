#!/usr/bin/env bash
set -Eeuo pipefail
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
plugin="${1:?Usage: test-kwin-mica-runtime.sh /path/to/daisymica.so}"
fixture="$(mktemp -d)"
trap 'rm -rf "$fixture"' EXIT
artifact_dir="${DAISY_MICA_ARTIFACT_DIR:-$repo_root/artifacts/compositor/mica}"
mkdir -p "$fixture/config" "$fixture/plugins/kwin/effects/plugins" "$fixture/data/dbus-1/services" "$artifact_dir"
mkdir -p "$fixture/data/applications"
cp "$repo_root/src/native/daisy_screenshot/org.daisyos.screenshot-helper.desktop" "$fixture/data/applications/"
cat > "$fixture/data/dbus-1/services/org.freedesktop.portal.Desktop.service" <<'SERVICE'
[D-BUS Service]
Name=org.freedesktop.portal.Desktop
Exec=/usr/bin/false
SERVICE
cp "$plugin" "$fixture/plugins/kwin/effects/plugins/"
frame_plugin="${DAISY_MICA_FRAME_PLUGIN:-$HOME/.local/lib/qt6/plugins/kwin/effects/plugins/daisyframe.so}"
frame_active=false
if [[ -f "$frame_plugin" ]]; then
    cp "$frame_plugin" "$fixture/plugins/kwin/effects/plugins/"
    frame_active=true
fi
cat > "$fixture/config/kwinrc" <<'INI'
[Plugins]
blurEnabled=false
daisymicaEnabled=true
screenshotEnabled=true
[Effect-daisymica]
Enabled=true
INI
kwriteconfig6 --file "$fixture/config/kwinrc" --group Effect-daisymica --key MeasureGpuTime "${DAISY_MICA_GPU_BENCH:-false}"
kwriteconfig6 --file "$fixture/config/kwinrc" --group Plugins --key daisyframeEnabled "$frame_active"
timeout 55 env XDG_DATA_HOME="$fixture/data" dbus-run-session -- env XDG_CONFIG_HOME="$fixture/config" \
    QT_PLUGIN_PATH="$fixture/plugins${QT_PLUGIN_PATH:+:$QT_PLUGIN_PATH}" \
    QT_FORCE_STDERR_LOGGING=1 QT_QPA_PLATFORMTHEME=generic XDG_CURRENT_DESKTOP=KDE \
    LIBGL_ALWAYS_SOFTWARE="${DAISY_MICA_SOFTWARE:-1}" KWIN_COMPOSE=O2 QT_NO_XDG_DESKTOP_PORTAL=1 DAISY_MICA_ARTIFACTS="$artifact_dir" DAISY_MICA_FRAME_ACTIVE="$frame_active" \
    kwin_wayland --virtual --width 1280 --height 720 --no-lockscreen --no-kactivities --xwayland \
    --socket "daisy-mica-test-$$" --exit-with-session "$repo_root/scripts/test-kwin-mica-runtime.py" \
    > "$artifact_dir/kwin.log" 2>&1
rg -q 'PASS: KWin Mica' "$artifact_dir/kwin.log"
if rg -n 'GL_INVALID|invalid object|shader compilation failed|Traceback|AssertionError|Segmentation fault' "$artifact_dir/kwin.log"; then exit 1; fi
echo "PASS: isolated KWin Mica runtime; $artifact_dir/kwin.log"
