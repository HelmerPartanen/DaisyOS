// Real Electron smoke fixture. Load as an application's main entrypoint.
const { app, BrowserWindow } = require('electron');
const { execFileSync } = require('node:child_process');
const { setWindowMaterial } = require('./index.cjs');
const appId = 'org-daisyos-mica-electron-probe';
app.commandLine.appendSwitch('class', appId);
app.whenReady().then(async () => {
  const window = new BrowserWindow({ title: 'DaisyOS Mica Electron probe', width: 500, height: 350, frame: false,
    transparent: true, backgroundColor: '#00000000',
    webPreferences: { sandbox: true, contextIsolation: true } });
  const backend = process.env.DAISY_MICA_ELECTRON_BACKEND ?? 'wayland';
  const applied = await setWindowMaterial(window, 'mica', { backend, appId,
    helper: process.env.DAISY_MICA_X11_HELPER });
  if (!applied) throw new Error('Electron Mica request rejected');
  await window.loadURL('data:text/html,' + encodeURIComponent('<style>html{background:transparent;color:white;font:20px sans-serif}</style><p>DaisyOS Mica Electron probe</p>'));
  window.show();
  window.focus();
  window.webContents.invalidate();
  await new Promise(resolve => setTimeout(resolve, 2000));
  const state = JSON.parse(execFileSync('qdbus6', ['org.kde.KWin', '/Effects',
    'org.kde.kwin.Effects.debug', 'daisymica', ''], { encoding: 'utf8' }));
  if (!state.windows.some(item => item.caption.includes('Electron probe') || item.appId === appId))
    throw new Error('Electron window did not acquire a material: ' + JSON.stringify(state));
  window.destroy();
  if (backend === 'wayland') execFileSync('qdbus6', ['org.kde.KWin', '/DaisyOS/WindowMaterial',
    'org.daisyos.WindowMaterial1.ClearApplicationMaterial', appId]);
  console.log(`PASS: real Electron ${backend} transparent BrowserWindow Mica`);
  app.quit();
}).catch(error => { console.error(error); app.exit(1); });
