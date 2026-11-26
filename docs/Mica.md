# DaisyOS Mica

Daisy Mica is an opaque, wallpaper-anchored KWin backdrop. It does not capture
the composed desktop or sample applications behind a window. Normal desktop
blur remains a separate effect. Windows-only Mica APIs do not automatically
become Linux requests.

## Rendering and policy

The shell publishes a wallpaper-only PNG, at most 512 pixels on its longest
edge, to `~/.cache/daisyos/mica/`. Image sources reuse the wallpaper source cache;
video uses one poster per source change. HEIC changes use the selected desktop
frame. Up to eight source PNG generations are retained on disk.

KWin prepares a broad low-pass filter and four active palettes (light/dark,
Base/Alt) on one background task. Rapid changes coalesce to the latest generation.
Preparation retains the last valid palette until its replacement is ready.

The implementation deliberately precomputes tint and luminosity into those four
palettes, instead of introducing a custom per-window shader. Wallpaper chroma
is applied around the theme base at constant luminance: black, gray, and white
wallpaper areas do not brighten or darken the material. A smooth gamut compression
preserves hue near the theme's black/white limits; Alt retains stronger coloration.
Filtering and active palettes retain 16-bit channels through GPU upload, avoiding
repeated 8-bit rounding and compressed-gradient terraces. These are DaisyOS visual
calibration choices, not a published specification of DWM's internal math.

A deterministic 256×256 grain tile per theme is blended at 8% opacity above the
base, below application content. Its amplitude is at most 20 channel values before
blending, reduced near the tint's gamut limits. It repeats at one logical pixel
per texel in desktop coordinates, independent of wallpaper crop/size. The tile
also provides spatial dithering for 8-bit output. It is absent from solid fallback
states. Noise uses batched tiled quads in the same rounded scene subtree, with no
custom shader, timers, or per-window textures. KWin's normal scene
renderer samples the cached textures. This preserves its transforms, clipping,
and color-management path and requires no per-window offscreen buffer. Theme,
focus, movement, and resizing switch references or texture coordinates; they
never decode, filter, or upload wallpaper again.

All windows share textures for identical source descriptors, including across
outputs. Maximum retained palette storage is approximately 8.5 MiB CPU and
8.5 MiB GPU per unique square source, including both grain tiles and two
single-pixel fallbacks. Each 512×512 active texture is 2 MiB (RGBA16); each
256×256 grain tile is 256 KiB. This deliberately trades additional bounded
precision/storage for smooth gradients. Rectangular sources use less. Window count does not multiply
that storage. Textures are uploaded once on first use, without mipmaps.

Material items sit inside the existing window container, behind client content.
Output intersections use logical desktop coordinates and output-local wallpaper
mapping, so the wallpaper remains anchored as windows move. Existing DaisyFrame
radii, shadows, and borders remain authoritative.

Inactive windows, high contrast, disabled transparency, power saver, unavailable
images, and disabled Mica use a solid theme fallback. Protocol-aware fullscreen
clients receive an unavailable state and paint their own fallback; their material
items are removed. X11/application-rule clients retain a solid compositor base
in fullscreen because they lack the Wayland feedback channel. The effect declares
that it does not block direct scanout. Unrelated fullscreen applications acquire
no material items.

Accessibility → Transparency effects controls the desktop policy. Emergency
fallback without restarting KWin:

```sh
kwriteconfig6 --file kwinrc --group Effect-daisymica --key Enabled false
qdbus6 org.kde.KWin /Effects org.kde.kwin.Effects.reconfigureEffect daisymica
```

## Application interfaces

System applications use `WindowMaterial`, which requests the pinned Avalonia
Wayland backend's `WindowTransparencyLevel.Mica`. `ActualTransparencyLevel`
reports negotiation. Unsupported compositors retain an opaque client background
with the existing transparent corner cut-outs. Chrome and content-layer brushes
are window-local. Shell surfaces opt in through
`LayerShellWindow.SetMicaRegions`, using the visible bar's committed region.
Only those rectangles become opaque Mica; shadow space and hidden components
remain transparent. Explicit layer-shell materials stay active without keyboard
focus and suppress ordinary blur. Appearance → Shell material selects Frosted
glass (default, KWin background blur) or Mica for floating/full-width panels,
widgets, launcher, flyouts, menus, notifications, tooltips and shell overlays.
The choice is persisted as `shellMaterial` and forwarded from standalone Settings
through `shell-material` IPC. Theme brushes are overridden only on those layer
windows; application windows and the lock screen's separate wallpaper presentation
retain their own policy. Disabled transparency/high contrast use solid component
fills in either mode. Missing compositor support uses solid, region-local fills.

`WaylandWindowMaterial.SetMica(window, WaylandMicaKind.Alt)` requests Alt.
Setting `TransparencyLevelHint` back to `Transparent` removes the request.
The backend resends material state on recreation/reconnection, stages setters
with buffer commits, and suppresses ordinary blur on Mica toplevels.

`src/native/daisy_material/protocols/daisy-material-v1.xml` defines the native
per-surface contract. Use the application's existing Wayland connection, registry,
event queue, and `wl_surface`. Creating another connection cannot address its
window. The C library never connects, dispatches, roundtrips, or commits on behalf
of a toolkit. Destroy material objects before their surfaces and connection.
Regions use logical surface coordinates, at most 256 rectangles in protocol
version 1 or 4096 in version 2. The new native binding explicitly negotiates the
advertised version; existing SDK bindings retain version 1. Oversized masks on
older providers use a solid client fallback instead of a partial/stale mask.
Disjoint region rectangles are batched into one material scene item per output,
including a matching grain mask, preserving transparent gaps without one draw
and scene subtree per rounded scanline. Material and
theme values are None/Base/Alt and system/light/dark, respectively. Applied events
distinguish unavailable, active material, and compositor fallback.

XWayland uses `_DAISY_MATERIAL_V1` (`CARDINAL[3]`: version 1, kind, theme).
`_DAISY_MATERIAL_REGION_V1` is an optional list of signed x/y/width/height words;
absence means the whole client surface. The helper `daisy-material-x11` sets the
material property. Clients must expose their base background and stop requesting
ordinary blur there. Opaque content remains opaque.

For toolkits without a public Wayland surface API, explicitly opt in by exact
application ID:

```sh
qdbus6 org.kde.KWin /DaisyOS/WindowMaterial \
  org.daisyos.WindowMaterial1.SetApplicationMaterial org.example.App 1 0
qdbus6 org.kde.KWin /DaisyOS/WindowMaterial \
  org.daisyos.WindowMaterial1.ClearApplicationMaterial org.example.App
```

These runtime rules apply to all matching windows until cleared or KWin exits.
They do not provide per-window negotiation. Native surface requests and explicit
X11 properties take precedence, including an explicit None request. Permanent
Base opt-ins can be listed in `Effect-daisymica/Applications` in `kwinrc`.

### Electron

`sdk/electron/index.cjs` is a main-process adapter. Create a transparent
BrowserWindow and transparent document base, retaining an opaque CSS fallback
when the adapter returns false. Pass `backend: 'x11'` explicitly for XWayland;
the presence of `WAYLAND_DISPLAY` does not identify Electron's chosen backend.
Stock native Wayland Electron uses an explicit `appId` rule. Launch the example
package at `sdk/examples/electron`; its package name matches the rule. Verify the
actual ID in the effect's `allWindows` diagnostics when integrating another app.
Appending `--class` from JavaScript is not sufficient to change every Electron
version's native Wayland identity.

For independent per-window native Wayland requests, compile
`src/native/daisy_material/ozone-bridge.cpp` into the Electron/Ozone host:

1. Forward the host connection's registry global/removal callbacks to
   `OzoneMaterialConnection`.
2. Construct an `OzoneMaterialWindow` for the root `wl_surface`, and destroy it
   before that surface. Call `Set(kind, theme)` before the host's next commit.
3. Route a host-side `BrowserWindow.setDaisyWindowMaterial(kind, theme)` method
   to that window on Ozone's thread. Return false when the global is unavailable.

The bridge itself builds here; this repository does not contain Electron or
Chromium sources, so a version-specific Electron host patch/build is not supplied
or validated. Stock Electron is supported through the app-ID route, rather than
pretending that its Windows-only `setBackgroundMaterial()` works on Linux.

### Rust / Tauri

`sdk/rust` provides thread-bound RAII native manager/surface bindings and explicit
application-rule helpers. Native constructors are unsafe because the host must
guarantee the connection, queue, and surface lifetimes. Build/link against the
native library with `RUSTFLAGS='-L native=/path/to/client/build'`.

`sdk/examples/tauri` demonstrates transparent web content and application-ID
opt-in with an opaque initial fallback. Tauri's Windows-only Mica/vibrancy setting
alone is insufficient. The complete Tauri example has not been built here; the
Rust SDK and its rule helper are built and exercised against real KWin.

## Wallpaper descriptor

The shell atomically writes `$XDG_CONFIG_HOME/daisyos-mica.json` (default
`~/.config/daisyos-mica.json`). Version 1 contains:

```json
{
  "version": 1,
  "generation": "source-and-palette-identity",
  "image": "/absolute/path/to/bounded-wallpaper.png",
  "solid": null,
  "stretch": "UniformToFill",
  "lightTint": "#F2F2F2",
  "darkTint": "#171717",
  "dark": true,
  "highContrast": false,
  "transparency": true
}
```

`solid` selects a solid wallpaper instead of `image`. Optional `outputs` entries
contain `name`, `image` or `solid`, and `stretch`, overriding the default source
for named outputs. At most 32 output entries are accepted. The current shell uses
one wallpaper source on all outputs, each with independent output-local fill.
KWin owns current output geometry, including rotation, scaling, and negative
positions. A source or tint change must change `generation`; policy-only changes
keep it stable. Standard shell output uses UniformToFill; Fill is also supported.

## Installation and verification

```sh
scripts/install-kwin-mica-effect.sh --build-only
scripts/test-kwin-mica-runtime.sh ~/.cache/daisyos/kwin-mica-effect/build/daisymica.so
scripts/install-kwin-mica-effect.sh --activate
```

Installation publishes complete libraries atomically and fingerprints the source,
installed files, and KWin version. The native session provisions the plugin before
starting KWin. Do not unload/reload a protocol provider with live client resources;
installed plugin upgrades take effect at the next login. Reopen existing app
windows to use the new backend. Existing installed launchers/published app copies
still need their normal deployment refresh.

Nested tests cover native Wayland protocol requests, applied events and regions;
actual Avalonia negotiation/theme/fullscreen/None; XWayland properties; Electron
adapter requests through Node; Rust application rules; 1/5/10-window cache sharing;
rendered wallpaper anchoring and independence from a green window behind it;
theme/accessibility policy, idle draw counts, and teardown/reload after clients exit.
The Node test stubs BrowserWindow's handle accessor, so it is not an Electron
application runtime test.

Diagnostics:

```sh
qdbus6 org.kde.KWin /Effects org.kde.kwin.Effects.debug daisymica ''
```

Counters expose generation builds, uploads, retained CPU image bytes, material
visits, active/fallback windows, renderer, and optional GPU timings. GPU queries
are disabled by default. Set `Effect-daisymica/MeasureGpuTime=true` only for a
benchmark. Results are collected asynchronously without blocking for completion.
They measure the downstream screen composition pass, not game frametimes.

On 2026-11-26, the hardware-backed 1280×720 nested color/grain test on the
Quadro RTX 4000 measured additional p95 GPU composition time of 0.0216, 0.0292,
and 0.0624 ms for 1, 5, and 10 windows respectively, within the 0.2 ms target.
The baseline used opaque client backgrounds with no material items. Ten windows
shared eight uploads and 5,242,888 retained CPU image bytes for the rectangular
test source. Movement uploaded nothing, and settled windows added no idle draws.
The rendered tests verify stationary grain by comparing the same desktop pixels
before and after window movement, and check that flat material contains grain.
Color/grain evidence is in `artifacts/compositor/mica-color/`. These nested results
do not establish physical display or game performance.

Evidence is written under `artifacts/compositor/mica/`, including screenshots,
runtime counters, and optional `gpu-timings.json`. Physical mixed-DPI/rotated
monitor transitions, compositor reconnect under a running workload, calibrated
Windows reference matching, and matched fullscreen-game frametimes remain
separate acceptance work. Mica's internal Windows rendering constants are not a
published stable specification; this implementation reproduces its documented
behavior rather than claiming pixel-identical DWM output.
