'use strict';
const { execFile } = require('node:child_process');
const { promisify } = require('node:util');
const execute = promisify(execFile);
const kinds = { none: 0, mica: 1, tabbed: 2, micaAlt: 2 };
const themes = { system: 0, light: 1, dark: 2 };

// Main process only. Always use the actual backend, not WAYLAND_DISPLAY: an
// Electron instance may deliberately use XWayland within a Wayland session.
async function setWindowMaterial(window, material = 'mica', options = {}) {
  if (!(material in kinds)) throw new TypeError('Material must be none, mica, micaAlt or tabbed');
  const theme = options.theme ?? 'system';
  if (!(theme in themes)) throw new TypeError('Theme must be system, light or dark');
  if (window.isDestroyed()) return false;
  if (process.platform === 'win32') {
    window.setBackgroundMaterial(material === 'micaAlt' ? 'tabbed' : material);
    return true;
  }
  if (process.platform !== 'linux') return false;
  // A patched Electron/Ozone host exposes this hook on its BrowserWindow.
  // It routes to OzoneMaterialWindow::Set on the host's Wayland thread.
  if (typeof window.setDaisyWindowMaterial === 'function')
    return Boolean(await window.setDaisyWindowMaterial(kinds[material], themes[theme]));
  if (options.backend !== 'x11') {
    // Stock native-Wayland Electron has no public wl_surface API. Explicit app-ID
    // rules supply application-wide support without pretending to have a handle.
    if (!options.appId) return false;
    try {
      const result = await execute('qdbus6', ['org.kde.KWin', '/DaisyOS/WindowMaterial',
        'org.daisyos.WindowMaterial1.SetApplicationMaterial', options.appId, String(kinds[material]), String(themes[theme])]);
      return result.stdout.trim() === 'true';
    } catch { return false; }
  }
  const handle = window.getNativeWindowHandle();
  if (!Buffer.isBuffer(handle) || handle.length < 4) return false;
  const id = handle.readUInt32LE(0);
  if (!id) return false;
  try {
    await execute(options.helper ?? 'daisy-material-x11', [String(id), String(kinds[material]), String(themes[theme])]);
    return true;
  } catch { return false; }
}
module.exports = { setWindowMaterial };
