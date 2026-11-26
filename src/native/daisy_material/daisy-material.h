/* SPDX-License-Identifier: MIT */
#pragma once
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
struct wl_registry;
struct wl_surface;
struct daisy_material_manager_v1;
struct daisy_material_surface_v1;
typedef void (*daisy_material_applied_fn)(void *context, uint32_t kind,
                                          uint32_t state);
/* All calls run on the toolkit's Wayland thread, using its registry/queue.
 * No private display, dispatch loop, roundtrip or surface commit is performed.
 */
struct daisy_material_manager_v1 *daisy_material_bind(struct wl_registry *,
                                                      uint32_t name);
struct daisy_material_manager_v1 *
daisy_material_bind_versioned(struct wl_registry *, uint32_t name,
                              uint32_t version);
uint32_t daisy_material_region_limit(struct daisy_material_surface_v1 *);
void daisy_material_unbind(struct daisy_material_manager_v1 *);
struct daisy_material_surface_v1 *
daisy_material_create(struct daisy_material_manager_v1 *, struct wl_surface *,
                      daisy_material_applied_fn, void *context);
void daisy_material_set(struct daisy_material_surface_v1 *, uint32_t kind,
                        uint32_t theme);
void daisy_material_region(struct daisy_material_surface_v1 *,
                           int whole_surface, const int32_t *xywh,
                           uint32_t count);
void daisy_material_destroy(struct daisy_material_surface_v1 *);
/* XWayland contract: _DAISY_MATERIAL_V1, CARDINAL[3] = version, kind, theme.
 * _DAISY_MATERIAL_REGION_V1, CARDINAL[4*n], absent = whole surface. */
int daisy_material_set_x11(void *xcb_connection, uint32_t window, uint32_t kind,
                           uint32_t theme);
#ifdef __cplusplus
}
#endif
