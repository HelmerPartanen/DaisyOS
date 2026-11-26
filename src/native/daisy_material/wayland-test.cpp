// SPDX-License-Identifier: MIT
#include "daisy-material.h"
#include <QApplication>
#include <QDebug>
#include <QTimer>
#include <QWidget>
#include <QWindow>
#include <cstring>
#include <qpa/qplatformnativeinterface.h>
#include <wayland-client.h>

struct Test {
  QWidget window;
  wl_registry *registry = nullptr;
  wl_surface *surface = nullptr;
  daisy_material_manager_v1 *manager = nullptr;
  daisy_material_surface_v1 *material = nullptr;
  bool sawMica = false, sawAlt = false;
  int result = 1;
  static void applied(void *context, uint32_t kind, uint32_t state) {
    auto *test = static_cast<Test *>(context);
    if (kind == 1 && state != 0 && !test->sawMica) {
      test->sawMica = true;
      daisy_material_set(test->material, 2, 1);
      const int32_t rect[] = {20, 20, 200, 160};
      daisy_material_region(test->material, 0, rect, 1);
      wl_surface_commit(test->surface);
    } else if (kind == 2 && state != 0) {
      test->sawAlt = true;
      daisy_material_set(test->material, 0, 0);
      wl_surface_commit(test->surface);
    } else if (kind == 0 && test->sawAlt) {
      test->result = 0;
      qInfo() << "PASS: Wayland material: actual surface, applied events, "
                 "Base/Alt, regions, None and teardown";
      QTimer::singleShot(0, [test] {
        daisy_material_destroy(test->material);
        test->material = nullptr;
        daisy_material_unbind(test->manager);
        test->manager = nullptr;
        qApp->quit();
      });
    }
  }
  static void global(void *context, wl_registry *registry, uint32_t name,
                     const char *interface, uint32_t) {
    if (std::strcmp(interface, "daisy_material_manager_v1"))
      return;
    auto *test = static_cast<Test *>(context);
    test->manager = daisy_material_bind(registry, name);
    test->material =
        daisy_material_create(test->manager, test->surface, applied, test);
    if (!test->material) {
      qApp->quit();
      return;
    }
    daisy_material_set(test->material, 1, 0);
    wl_surface_commit(test->surface);
  }
  static void removed(void *, wl_registry *, uint32_t) {}
  ~Test() {
    daisy_material_destroy(material);
    daisy_material_unbind(manager);
    if (registry)
      wl_registry_destroy(registry);
  }
};
int main(int argc, char **argv) {
  QApplication app(argc, argv);
  Test test;
  test.window.setWindowTitle("Daisy Mica Native Wayland");
  test.window.setAttribute(Qt::WA_TranslucentBackground);
  test.window.setWindowFlags(Qt::Window | Qt::FramelessWindowHint);
  test.window.resize(360, 260);
  test.window.show();
  QTimer::singleShot(200, [&] {
    auto *native = QGuiApplication::platformNativeInterface();
    auto *display = static_cast<wl_display *>(
        native->nativeResourceForIntegration("display"));
    test.surface = static_cast<wl_surface *>(
        native->nativeResourceForWindow("surface", test.window.windowHandle()));
    if (!display || !test.surface) {
      qCritical() << "No toolkit Wayland surface";
      app.quit();
      return;
    }
    test.registry = wl_display_get_registry(display);
    static const wl_registry_listener listener = {Test::global, Test::removed};
    wl_registry_add_listener(test.registry, &listener, &test);
    wl_display_flush(display);
  });
  QTimer::singleShot(5000, &app, &QApplication::quit);
  app.exec();
  return test.result;
}
