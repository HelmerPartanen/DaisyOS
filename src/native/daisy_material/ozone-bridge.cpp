/* SPDX-License-Identifier: MIT */
#include "ozone-bridge.h"
#include <cstring>
namespace daisy {
void OzoneMaterialConnection::OnRegistryGlobal(wl_registry *registry,
                                               uint32_t name,
                                               const char *interface) {
  if (!manager_ && std::strcmp(interface, "daisy_material_manager_v1") == 0) {
    name_ = name;
    manager_ = daisy_material_bind(registry, name);
    ++generation_;
  }
}
void OzoneMaterialConnection::OnRegistryRemoved(uint32_t name) {
  if (name == name_) {
    daisy_material_unbind(manager_);
    manager_ = nullptr;
    name_ = 0;
    ++generation_;
  }
}
OzoneMaterialConnection::~OzoneMaterialConnection() {
  daisy_material_unbind(manager_);
}
OzoneMaterialWindow::OzoneMaterialWindow(OzoneMaterialConnection &connection,
                                         wl_surface *surface)
    : connection_(connection), surface_(surface) {}
OzoneMaterialWindow::~OzoneMaterialWindow() {
  daisy_material_destroy(material_);
}
bool OzoneMaterialWindow::Set(uint32_t kind, uint32_t theme) {
  if (kind > 2 || theme > 2)
    return false;
  if (!connection_.manager()) return false;
  if (generation_ != connection_.generation()) {
    daisy_material_destroy(material_);
    material_ = nullptr;
    state_ = 0;
    generation_ = connection_.generation();
  }
  if (!material_) {
    if (!connection_.manager())
      return false;
    material_ = daisy_material_create(
        connection_.manager(), surface_,
        [](void *context, uint32_t, uint32_t state) {
          static_cast<OzoneMaterialWindow *>(context)->state_ = state;
        },
        this);
  }
  if (!material_)
    return false;
  daisy_material_set(material_, kind, theme);
  return true;
}
} // namespace daisy
