const { app, BrowserWindow } = require('electron');
const { setWindowMaterial } = require('./index.cjs');
app.commandLine.appendSwitch('class', 'org-daisyos-mica-demo');
app.whenReady().then(async () => {
  const window = new BrowserWindow({ width: 800, height: 600, transparent: true,
    backgroundColor: '#00000000', webPreferences: { contextIsolation: true, sandbox: true } });
  const applied = await setWindowMaterial(window, 'mica', { backend: process.argv.includes('--x11') ? 'x11' : 'wayland', appId: 'org-daisyos-mica-demo' });
  await window.loadURL('data:text/html,' + encodeURIComponent(`<style>html{background:${applied ? 'transparent' : '#202020'};color:white;font:16px sans-serif}main{margin:40px;padding:24px;background:#ffffff18;border-radius:12px}</style><main>DaisyOS wallpaper-anchored Mica</main>`));
});
