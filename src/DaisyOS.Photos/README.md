# Photos

Native DaisyOS photo library and editor, using the shared Avalonia theme, full-height sidebar, main-pane title bar and fullscreen chrome. The app has its own process and single-instance activation.

```sh
dotnet run --project src/DaisyOS.Photos -- /path/to/photo-or-folder
```

Browse a recursive folder library, search filenames, favorite images, adjust thumbnail size, and scroll one continuous, virtualized grid. The selected folder, sort order, favorites and thumbnail size are stored under `$XDG_DATA_HOME/daisyos/photos` (default `~/.local/share/daisyos/photos`). Originals remain in their existing folders.

The viewer supports fit, actual pixels, cursor-anchored zoom, double-click fit/actual-size switching, drag to pan when zoomed, horizontal drag/flick and trackpad swiping between photos in fit mode, previous/next, fullscreen and slideshow. Editing includes auto enhance, quarter-turn rotation, horizontal and vertical flipping, exposure, contrast, saturation, warmth, monochrome, crop aspect-ratio presets, edge cropping, original comparison, undo/redo and PNG/JPEG copy export with optional aspect-locked output dimensions. Crop percentages refer to the original image edges. Exports omit source metadata, including location. JPEG, PNG, WebP, BMP, ICO and the first frame of GIF are supported by the installed Skia codecs. Images and exports are limited to 100 megapixels. HEIC/RAW and animated playback are not supported.

Copy text runs local `tesseract` with its default language (English). Install `tesseract` and `tesseract-data-eng` on Arch; both are included in the Photos package dependencies and ISO package list. Recognition uses the current edit recipe, has a 45-second timeout, and removes its temporary image after completion. No image is uploaded.

Shortcuts: Ctrl+O opens a photo, Ctrl+F searches the library, Ctrl+S saves a copy, Left/Right browse, Escape exits fullscreen or returns to the library, Ctrl+Z/Ctrl+Shift+Z (or Ctrl+Y) undo/redo, F11 fullscreen. Adjust/Crop/Resize sections use shared DaisyOS precision controls. Exposure spans −2…+2 EV. Adjustments preview during dragging; one gesture is one undo step. Fit mode renders a bounded preview; actual-size viewing uses full resolution. Exact numbers commit on Enter or blur; Escape restores an invalid draft. Leaving an unsaved edit asks before discarding it.

Verification:

```sh
dotnet test tests/DaisyOS.Photos.Tests
dotnet build src/DaisyOS.Photos
dotnet run --project scripts/photos-ui-acceptance
python3 scripts/test-managed-application-packages.py
python3 scripts/test-development-application-ownership.py
```

The UI acceptance tool uses an isolated temporary library and state directory, checks full-height sidebar geometry, theme-sized chrome, fullscreen restoration, responsive thumbnail sizing, unreadable files, long filenames, empty states, continuous scrolling, context-menu scroll preservation and full-width grid geometry, image opening, favorites, original comparison, crop presets, aspect-locked resizing, unsaved-edit cancellation and adjustments, and writes light/dark library and editor screenshots to `artifacts/photos-ui`. Set `DAISYOS_PHOTOS_REQUIRE_OCR=1` to also assert real recognition reaches the clipboard (requires Tesseract on `PATH`). It requires the repository's Debug Avalonia.Headless build.

The library has no reserved header band. Fully rounded search and sorting controls float at the left and right edges above the gallery, with count and thumbnail size in the footer. Clicking outside search releases its keyboard focus. Native cards track their owner-relative anchors across maximize/restore; the Wayland popup material radius also controls the compositor blur mask. On the DaisyOS Wayland backend, each floating card gets its own compositor surface so KWin blurs the photos below it; other backends and inactive windows use an opaque material fallback. Native popup blur is clipped to the rounded cards, excluding shadow padding.

To verify real KWin popup lifecycle and nested sorting menus in the current native session:

```sh
dotnet run --project scripts/photos-ui-acceptance -- artifacts/photos-floating --native-header
```

The native smoke test opens an isolated fixture window, checks filtering, fullscreen shortcuts, resizing, minimizing/restoring, library/viewer transitions and closing. It uses a short-lived KWin script targeting only its unique QA app ID to restore the minimized fixture, then unloads that script. The headless suite pumps the dispatcher event loop so debounce/render timers advance deterministically.

Thumbnails use codec downsampling, two background decode slots, fingerprinted WebP files and a 64 MiB unpinned memory cache. Cache files live under `$XDG_CACHE_HOME/daisyos/photos` (default `~/.cache/daisyos/photos`); old disk thumbnails are pruned to 512 MiB on launch. The library defaults to oldest at the top and newest at the bottom, opens at the bottom, and keeps the newest end visible through resize while preserving an older reading position. Short libraries align to the bottom too. A small launch catalogue of the newest entries and disk previews populate the first frame on repeat launches, while the complete catalogue and folder changes load in the background. Viewer previews have a separate decode slot and adjacent photos are prefetched. The thumbnail slider spans 52–168 logical pixels, defaulting to 110. Every photo opens with editing tools closed.
