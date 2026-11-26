#!/usr/bin/env bash
set -Eeuo pipefail
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
source_dir="$repo_root/src/native/kwin_mica_effect"
client_dir="$repo_root/src/native/daisy_material"
cache_root="${XDG_CACHE_HOME:-$HOME/.cache}/daisyos/kwin-mica-effect"
build_dir="$cache_root/build"
plugin_dir="$HOME/.local/lib/qt6/plugins/kwin/effects/plugins"
stamp_path="${XDG_DATA_HOME:-$HOME/.local/share}/daisyos/kwin-mica-effect.version"
mode="${1:-install}"
case "$mode" in install|--check|--build-only|--activate) ;; *) echo 'Usage: install-kwin-mica-effect.sh [--check|--build-only|--activate]' >&2; exit 2;; esac
kwin_version="$(kwin_wayland --version 2>/dev/null)"
expected="$( { printf '%s\n' "$kwin_version"; find "$source_dir" "$client_dir" -type f ! -path '*/build/*' -print0 | sort -z | xargs -0 sha256sum; sha256sum "${BASH_SOURCE[0]}"; } | sha256sum | cut -d ' ' -f 1)"
if [[ "$mode" == --check ]]; then
    [[ -s "$plugin_dir/daisymica.so" && -f "$stamp_path" && "$(cat "$stamp_path")" == "$expected" && -f "$stamp_path.sha256" ]] && sha256sum --check --status "$stamp_path.sha256"
    exit "$?"
fi
mkdir -p "$cache_root"
exec 9>"$cache_root/install.lock"
flock 9
ecm_prefix="${XDG_CACHE_HOME:-$HOME/.cache}/daisyos/kwin-frame-effect/ecm-prefix"
vulkan_source="${XDG_CACHE_HOME:-$HOME/.cache}/daisyos/kwin-frame-effect/vulkan-headers"
if [[ ! -f "$ecm_prefix/share/ECM/cmake/ECMConfig.cmake" ]]; then
    ecm_source="$cache_root/ecm"
    if [[ ! -d "$ecm_source/.git" ]]; then git clone --filter=blob:none https://github.com/KDE/extra-cmake-modules.git "$ecm_source"; fi
    git -C "$ecm_source" checkout --detach 68483132b87f4d7b953aec94ef51d1234d41f937
    ecm_prefix="$cache_root/ecm-prefix"
    cmake -S "$ecm_source" -B "$cache_root/ecm-build" -DCMAKE_INSTALL_PREFIX="$ecm_prefix"
    cmake --build "$cache_root/ecm-build"
    cmake --install "$cache_root/ecm-build"
fi
if [[ ! -f "$vulkan_source/include/vulkan/vulkan.h" ]]; then
    vulkan_source="$cache_root/vulkan-headers"
    if [[ ! -d "$vulkan_source/.git" ]]; then git clone --filter=blob:none https://github.com/KhronosGroup/Vulkan-Headers.git "$vulkan_source"; fi
    git -C "$vulkan_source" checkout --detach 6802bb4733b63ed5efd3adb308a6c885ef180ea1
fi
cmake -S "$source_dir" -B "$build_dir" -DCMAKE_BUILD_TYPE=Release -DCMAKE_PREFIX_PATH="$ecm_prefix" -DVulkan_INCLUDE_DIR="$vulkan_source/include" -DBUILD_TESTING=ON
cmake --build "$build_dir" --parallel 2
ctest --test-dir "$build_dir" --output-on-failure
cmake -S "$client_dir" -B "$cache_root/client" -DCMAKE_BUILD_TYPE=Release
cmake --build "$cache_root/client" --parallel 2
if [[ "$mode" == --build-only ]]; then echo "$build_dir/daisymica.so"; exit 0; fi
atomic_install() {
    local source="$1" destination="$2" temporary
    install -d -m 0755 "$(dirname "$destination")"
    temporary="$(mktemp "${destination}.XXXXXX")"
    install -m 0755 "$source" "$temporary"
    mv -f -- "$temporary" "$destination"
}
atomic_install "$build_dir/daisymica.so" "$plugin_dir/daisymica.so"
atomic_install "$cache_root/client/libdaisy-material.so.1.0.0" "$HOME/.local/lib/libdaisy-material.so.1"
ln -sfn libdaisy-material.so.1 "$HOME/.local/lib/libdaisy-material.so"
install -d "$HOME/.local/include" "${XDG_DATA_HOME:-$HOME/.local/share}/daisyos/protocols"
install -m 0644 "$client_dir/daisy-material.h" "$HOME/.local/include/"
install -m 0644 "$client_dir/protocols/daisy-material-v1.xml" "${XDG_DATA_HOME:-$HOME/.local/share}/daisyos/protocols/"
atomic_install "$cache_root/client/daisy-material-x11" "$HOME/.local/bin/daisy-material-x11"
kwriteconfig6 --file kwinrc --group Plugins --key daisymicaEnabled true
mkdir -p "$(dirname "$stamp_path")"
sha256sum "$plugin_dir/daisymica.so" "$HOME/.local/lib/libdaisy-material.so.1" "$HOME/.local/bin/daisy-material-x11" > "$stamp_path.sha256.tmp"
mv -f -- "$stamp_path.sha256.tmp" "$stamp_path.sha256"
printf '%s\n' "$expected" > "$stamp_path.tmp"
mv -f -- "$stamp_path.tmp" "$stamp_path"
if [[ "$mode" == --activate ]]; then
    # Do not unload a protocol provider while clients own resources from it.
    loaded="$(qdbus6 org.kde.KWin /Effects org.kde.kwin.Effects.isEffectLoaded daisymica 2>/dev/null || true)"
    if [[ "$loaded" != true ]]; then qdbus6 org.kde.KWin /Effects org.kde.kwin.Effects.loadEffect daisymica; fi
    qdbus6 org.kde.KWin /Effects org.kde.kwin.Effects.debug daisymica ''
fi
echo 'Installed Daisy Mica. Existing clients need to reopen to negotiate the new backdrop; loaded plugin updates take effect next login.'
