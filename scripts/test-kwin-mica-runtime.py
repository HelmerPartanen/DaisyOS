#!/usr/bin/env python3
"""Real KWin scene/lifetime/cache tests using transparent XWayland windows."""
import ctypes
import json
import os
import re
from pathlib import Path
import subprocess
import time
from PySide6.QtCore import QEventLoop, QTimer, Qt, QPoint
from PySide6.QtGui import QColor, QImage, QPainter
from PySide6.QtWidgets import QApplication, QWidget

os.environ['QT_QPA_PLATFORM'] = 'xcb'
app = QApplication([])
app.setQuitOnLastWindowClosed(False)
errors, windows = [], []
benchmarks = {}
config = Path(os.environ['XDG_CONFIG_HOME'])
artifacts = Path(os.environ['DAISY_MICA_ARTIFACTS'])
source = QImage(512, 288, QImage.Format_RGB32)
painter = QPainter(source)
painter.fillRect(0, 0, 256, 288, QColor('red'))
painter.fillRect(256, 0, 256, 288, QColor('blue'))
painter.end()
source.save(str(config / 'wallpaper.png'))

def publish(generation='one', **policy):
    value = dict(version=1, generation=generation, image=str(config / 'wallpaper.png'),
                 dark=True, transparency=True, highContrast=False, **{})
    value.update(policy)
    temporary = config / 'mica.tmp'
    temporary.write_text(json.dumps(value))
    temporary.replace(config / 'daisyos-mica.json')

def effect(method, *args):
    return subprocess.run(['qdbus6', 'org.kde.KWin', '/Effects', 'org.kde.kwin.Effects.' + method, *args],
                          check=True, capture_output=True, text=True, timeout=3).stdout.strip()

def stats():
    return json.loads(effect('debug', 'daisymica', ''))

def settle(ms=120):
    loop = QEventLoop()
    QTimer.singleShot(ms, loop.quit)
    loop.exec()

def until(predicate, timeout=5):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        settle()
        state = stats()
        if predicate(state): return state
    raise AssertionError(state)

def open_window(kind=1):
    w = QWidget()
    w.setWindowFlags(Qt.Window | Qt.FramelessWindowHint)
    w.setAttribute(Qt.WA_TranslucentBackground)
    w.setWindowTitle('Daisy Mica Runtime ' + str(len(windows)))
    w.resize(420, 300)
    w.show()
    subprocess.run(['xprop', '-id', str(int(w.winId())), '-f', '_DAISY_MATERIAL_V1', '32c', '-set',
                    '_DAISY_MATERIAL_V1', f'1, {kind}, 0'], check=True, capture_output=True)
    windows.append(w)
    return w

def capture(name):
    destination = artifacts / (name + '.png')
    result = subprocess.run(['/usr/local/libexec/daisyos/daisy-screenshot-helper', '--mode', 'screen', '--output', str(destination)],
                            capture_output=True, text=True, timeout=18, env={**os.environ, 'QT_QPA_PLATFORM': 'offscreen'})
    assert result.returncode == 0, (result.stdout, result.stderr)
    image = QImage(str(destination))
    assert not image.isNull()
    return image

def benchmark(window, count):
    if os.environ.get('DAISY_MICA_GPU_BENCH') != 'true': return
    samples = {}
    window.raise_()
    window.activateWindow()
    for enabled in (False, True):
        # Compare against actual opaque client backgrounds with no material
        # items, so the baseline includes no extra compositor backdrop draw.
        for client in windows:
            client.setStyleSheet('background: transparent' if enabled else 'background: #171717')
            subprocess.run(['xprop', '-id', str(int(client.winId())), '-f', '_DAISY_MATERIAL_V1', '32c',
                            '-set', '_DAISY_MATERIAL_V1', f'1, {1 if enabled else 0}, 0'], check=True, capture_output=True)
            if enabled:
                subprocess.run(['xprop', '-id', str(int(client.winId())), '-remove', '_NET_WM_OPAQUE_REGION'], check=True, capture_output=True)
            else:
                subprocess.run(['xprop', '-id', str(int(client.winId())), '-f', '_NET_WM_OPAQUE_REGION', '32c',
                                '-set', '_NET_WM_OPAQUE_REGION', f'0, 0, {client.width()}, {client.height()}'], check=True, capture_output=True)
        subprocess.run(['kwriteconfig6', '--file', str(config / 'kwinrc'), '--group', 'Effect-daisymica',
                        '--key', 'Enabled', str(enabled).lower()], check=True)
        effect('reconfigureEffect', 'daisymica')
        until(lambda state: len(state['windows']) == (len(windows) if enabled else 0))
        settle()
        subprocess.run(['qdbus6', 'org.kde.KWin', '/DaisyOS/WindowMaterial',
                        'org.daisyos.WindowMaterial1.ResetGpuTimings'], check=True, capture_output=True)
        for i in range(140):
            window.move(30 + (i * 11) % 760, 50 + (i * 7) % 220)
            settle(8)
        settle(100)
        state = stats()
        assert state['gpuSamples'] > 20, state
        samples['mica' if enabled else 'solid'] = state['gpuP95Ms']
        samples['renderer'] = state['renderer']
    samples['extraP95Ms'] = samples['mica'] - samples['solid']
    benchmarks[str(count)] = samples
    artifacts.joinpath('gpu-timings.json').write_text(json.dumps(benchmarks, indent=2))
    assert samples['extraP95Ms'] <= .2, samples

def run():
    try:
        assert effect('isEffectLoaded', 'daisymica') == 'true'
        publish()
        until(lambda s: s['cacheBuilds'] == 1)
        fixture = os.environ.get('DAISY_MICA_WAYLAND_FIXTURE')
        if fixture:
            subprocess.run([fixture], env={**os.environ, 'QT_QPA_PLATFORM': 'wayland'}, check=True, timeout=10)
            until(lambda s: not s['windows'])
        managed_fixture = os.environ.get('DAISY_MICA_MANAGED_FIXTURE')
        if managed_fixture:
            subprocess.run(['dotnet', managed_fixture], env={**os.environ, 'QT_QPA_PLATFORM': 'wayland', 'WAYLAND_DEBUG': os.environ.get('DAISY_MICA_MANAGED_DEBUG', '')}, check=True, timeout=15)
            until(lambda s: not s['windows'])
            subprocess.run(['dotnet', managed_fixture, '--panel'], env={**os.environ, 'QT_QPA_PLATFORM': 'wayland'}, check=True, timeout=15)
            until(lambda s: not s['windows'])
        electron = os.environ.get('DAISY_MICA_ELECTRON_FIXTURE')
        if electron:
            for backend in ('wayland', 'x11'):
                electron_environment = {**os.environ, 'DAISY_MICA_ELECTRON_BACKEND': backend}
                electron_environment.pop('ELECTRON_RUN_AS_NODE', None)
                subprocess.run([electron, '--no-sandbox', '--ozone-platform=' + backend],
                               env=electron_environment, check=True, timeout=15)
                until(lambda s: not s['windows'])
        tauri = os.environ.get('DAISY_MICA_TAURI_FIXTURE')
        if tauri:
            process = subprocess.Popen([tauri], env={**os.environ, 'GDK_BACKEND': 'wayland', 'WAYLAND_DEBUG': os.environ.get('DAISY_MICA_TAURI_DEBUG', '')})
            try:
                until(lambda s: any(w['appId'] == 'daisy-mica-demo' for w in s['windows']), timeout=20)
                print('PASS: real Tauri native Wayland application-ID Mica')
            finally:
                process.terminate()
                try: process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=5)
                subprocess.run(['qdbus6', 'org.kde.KWin', '/DaisyOS/WindowMaterial',
                                'org.daisyos.WindowMaterial1.ClearApplicationMaterial', 'daisy-mica-demo'], check=True, capture_output=True)
                until(lambda s: not s['windows'])
        # Stock toolkits can explicitly opt in by application ID without a wl_surface API.
        neutral = QWidget()
        neutral.setAttribute(Qt.WA_TranslucentBackground)
        neutral.setWindowTitle('Daisy Mica Application Rule')
        neutral.resize(300, 220)
        neutral.show()
        settle()
        identity = subprocess.run(['xprop', '-id', str(int(neutral.winId())), 'WM_CLASS'],
                                  check=True, capture_output=True, text=True).stdout
        app_id = re.findall(r'"([^"]+)"', identity)[-1].lower()
        node, adapter = os.environ.get('DAISY_MICA_NODE'), os.environ.get('DAISY_MICA_NODE_PROBE')
        if node and adapter:
            subprocess.run([node, adapter, 'wayland', app_id], check=True, timeout=5)
        else:
            subprocess.run(['qdbus6', 'org.kde.KWin', '/DaisyOS/WindowMaterial',
                            'org.daisyos.WindowMaterial1.SetApplicationMaterial', app_id, '1', '0'], check=True, capture_output=True)
        until(lambda s: len(s['windows']) == 1)
        def clear_rule():
            subprocess.run(['qdbus6', 'org.kde.KWin', '/DaisyOS/WindowMaterial',
                            'org.daisyos.WindowMaterial1.ClearApplicationMaterial', app_id], check=True, capture_output=True)
            until(lambda s: not s['windows'])
        clear_rule()
        rust = os.environ.get('DAISY_MICA_RUST_FIXTURE')
        if rust:
            subprocess.run([rust, app_id], check=True, timeout=5)
            until(lambda s: len(s['windows']) == 1)
            clear_rule()
        neutral.close()
        until(lambda s: s['cacheBuilds'] == 1)
        w = open_window()
        if node and adapter:
            subprocess.run([node, adapter, 'x11', str(int(w.winId())), os.environ['DAISY_MICA_X11_HELPER']], check=True, timeout=5)
        initial = until(lambda s: len(s['windows']) == 1 and s['textureUploads'] >= 8)
        w.move(30, 100)
        w.activateWindow()
        until(lambda s: not s['windows'][0]['fallback'])
        settle()
        left = capture('mica-left')
        point = w.mapToGlobal(QPoint(210, 150))
        left_color = left.pixelColor(point)
        if os.environ.get('DAISY_MICA_FRAME_ACTIVE') == 'true':
            corner = left.pixelColor(w.mapToGlobal(QPoint(0, 0)))
            assert max(corner.red(), corner.green(), corner.blue()) < 5, corner.name()
        # Same desktop pixels retain exactly the same grain as the window moves.
        patch = [left.pixel(x, y) for y in range(220, 252) for x in range(140, 172)]
        assert len(set(patch)) > 1, 'flat material must contain fine grain'
        w.move(46, 100)
        settle()
        shifted = capture('mica-grain-anchored')
        assert patch == [shifted.pixel(x, y) for y in range(220, 252) for x in range(140, 172)], 'grain moved with window'
        w.move(800, 100)
        settle()
        right = capture('mica-right')
        point = w.mapToGlobal(QPoint(210, 150))
        right_color = right.pixelColor(point)
        assert left_color.red() > left_color.blue() + 8, left_color.name()
        assert right_color.blue() > right_color.red() + 8, right_color.name()
        # Opaque content behind Mica must not affect the material's pixel color.
        behind = QWidget()
        behind.setWindowTitle('Opaque green behind Mica')
        behind.setStyleSheet('background: #00ff00')
        behind.resize(600, 500)
        behind.move(700, 50)
        behind.show()
        settle()
        w.raise_()
        w.activateWindow()
        settle()
        occluded = capture('mica-over-green')
        occluded_color = occluded.pixelColor(w.mapToGlobal(QPoint(210, 150)))
        assert abs(occluded_color.red() - right_color.red()) <= 1 and abs(occluded_color.green() - right_color.green()) <= 1 and abs(occluded_color.blue() - right_color.blue()) <= 1, (occluded_color.name(), right_color.name())
        behind.close()
        for i in range(10):
            w.move(30 + i * 50, 100)
            settle(20)
        after = stats()
        assert after['textureUploads'] == initial['textureUploads'], (initial, after)
        assert after['cacheBuilds'] == initial['cacheBuilds'], (initial, after)
        benchmark(w, 1)
        for i in range(9):
            open_window(2)
            if i == 3:
                until(lambda s: len(s['windows']) == 5)
                benchmark(w, 5)
        multiple = until(lambda s: len(s['windows']) == 10)
        benchmark(w, 10)
        assert multiple['textureUploads'] == initial['textureUploads'], multiple
        publish(dark=False)
        settle()
        assert stats()['textureUploads'] == initial['textureUploads']
        publish(highContrast=True)
        until(lambda s: all(w['fallback'] for w in s['windows']))
        w.showFullScreen()
        # X11/rule clients cannot receive the Wayland applied event; keep their
        # compositor-owned solid base. The managed protocol fixture tests removal.
        until(lambda s: len(s['windows']) == 10 and all(w['fallback'] for w in s['windows']))
        w.showNormal()
        until(lambda s: len(s['windows']) == 10)
        # Record compositor draw counts once the desktop settles; no timers drive the material.
        settle(300)
        before_idle = stats()
        settle(400)
        after_idle = stats()
        assert after_idle['materialDraws'] == before_idle['materialDraws'], (before_idle, after_idle)
        for window in windows: window.close()
        until(lambda s: not s['windows'])
        effect('unloadEffect', 'daisymica')
        assert effect('loadEffect', 'daisymica') == 'true'
        artifacts.joinpath('runtime.json').write_text(json.dumps(dict(initial=initial, multiple=multiple, idle=after_idle), indent=2))
        print('PASS: KWin Mica: X11 opt-in, shared textures, movement, theme, high contrast, fullscreen, idle, teardown/reload')
    except Exception as error:
        import traceback
        traceback.print_exc()
        errors.append(repr(error))
    finally:
        app.quit()

QTimer.singleShot(300, run)
app.exec()
assert not errors, errors
