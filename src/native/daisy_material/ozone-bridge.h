/* SPDX-License-Identifier: MIT */
#pragma once
#include "daisy-material.h"

// Backend integration, compiled into the Ozone host, never a renderer preload.
// Call OnRegistryGlobal from WaylandConnection's registry listener; construct a
// Window for the actual WaylandWindow root surface, stage Set before its
// commit. Destroy windows before the connection. No private display or
// dispatcher.
namespace daisy {
class OzoneMaterialConnection {
public:
  void OnRegistryGlobal(wl_registry *registry, uint32_t name,
                        const char *interface);
  void OnRegistryRemoved(uint32_t name);
  ~OzoneMaterialConnection();
  daisy_material_manager_v1 *manager() const { return manager_; }
  uint64_t generation() const { return generation_; }

private:
  uint32_t name_ = 0;
  daisy_material_manager_v1 *manager_ = nullptr;
  uint64_t generation_ = 0;
};
class OzoneMaterialWindow {
public:
  OzoneMaterialWindow(OzoneMaterialConnection &connection, wl_surface *surface);
  ~OzoneMaterialWindow();
  bool Set(uint32_t kind, uint32_t theme = 0);
  uint32_t applied_state() const { return state_; }
  OzoneMaterialWindow(const OzoneMaterialWindow &) = delete;
  OzoneMaterialWindow &operator=(const OzoneMaterialWindow &) = delete;

private:
  OzoneMaterialConnection &connection_;
  wl_surface *surface_;
  daisy_material_surface_v1 *material_ = nullptr;
  uint32_t state_ = 0;
  uint64_t generation_ = 0;
};
} // namespace daisy
