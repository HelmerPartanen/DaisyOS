// Exercise the main-process adapter against a real nested KWin window without
// requiring an Electron installation. BrowserWindow's native-handle API is stubbed.
const { setWindowMaterial } = require('./index.cjs');
const [backend, target, helper] = process.argv.slice(2);
const window = {
  isDestroyed: () => false,
  getNativeWindowHandle: () => { const bytes = Buffer.alloc(8); bytes.writeUInt32LE(Number(target)); return bytes; }
};
setWindowMaterial(window, 'mica', backend === 'x11'
  ? { backend, helper } : { backend: 'wayland', appId: target })
  .then(applied => { console.log(applied); if (!applied) process.exitCode = 1; });
