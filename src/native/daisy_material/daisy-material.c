/* SPDX-License-Identifier: MIT */
#include "daisy-material.h"
#include "daisy-material-client-protocol.h"
#include <stdlib.h>
#include <string.h>
#include <xcb/xcb.h>
struct callback {
  daisy_material_applied_fn fn;
  void *context;
};
static void applied(void *data, struct daisy_material_surface_v1 *s,
                    uint32_t kind, uint32_t state) {
  (void)s;
  struct callback *cb = data;
  if (cb->fn)
    cb->fn(cb->context, kind, state);
}
static const struct daisy_material_surface_v1_listener listener = {applied};
struct daisy_material_manager_v1 *daisy_material_bind(struct wl_registry *r,
                                                      uint32_t name) {
  return wl_registry_bind(r, name, &daisy_material_manager_v1_interface, 1);
}
struct daisy_material_manager_v1 *
daisy_material_bind_versioned(struct wl_registry *r, uint32_t name,
                              uint32_t version) {
  return wl_registry_bind(r, name, &daisy_material_manager_v1_interface,
                          version >= 2 ? 2 : 1);
}
uint32_t daisy_material_region_limit(struct daisy_material_surface_v1 *s) {
  return s && wl_proxy_get_version((struct wl_proxy *)s) >= 2 ? 4096 : 256;
}
void daisy_material_unbind(struct daisy_material_manager_v1 *m) {
  if (m)
    daisy_material_manager_v1_destroy(m);
}
struct daisy_material_surface_v1 *
daisy_material_create(struct daisy_material_manager_v1 *m, struct wl_surface *s,
                      daisy_material_applied_fn fn, void *context) {
  if (!m || !s)
    return NULL;
  struct callback *cb = calloc(1, sizeof(*cb));
  if (!cb)
    return NULL;
  cb->fn = fn;
  cb->context = context;
  struct daisy_material_surface_v1 *result =
      daisy_material_manager_v1_get_material(m, s);
  if (!result) {
    free(cb);
    return NULL;
  }
  daisy_material_surface_v1_add_listener(result, &listener, cb);
  return result;
}
void daisy_material_set(struct daisy_material_surface_v1 *s, uint32_t kind,
                        uint32_t theme) {
  if (s && kind <= 2 && theme <= 2)
    daisy_material_surface_v1_set_kind(s, kind, theme);
}
void daisy_material_region(struct daisy_material_surface_v1 *s, int whole,
                           const int32_t *xywh, uint32_t count) {
  if (!s || count > daisy_material_region_limit(s) || (count && !xywh))
    return;
  for (uint32_t i = 0; i < count; ++i)
    if (xywh[i * 4] < -32768 || xywh[i * 4] > 32768 ||
        xywh[i * 4 + 1] < -32768 || xywh[i * 4 + 1] > 32768 ||
        xywh[i * 4 + 2] < 0 || xywh[i * 4 + 2] > 32768 || xywh[i * 4 + 3] < 0 ||
        xywh[i * 4 + 3] > 32768)
      return;
  daisy_material_surface_v1_clear_region(s, !!whole);
  for (uint32_t i = 0; i < count; ++i)
    daisy_material_surface_v1_add_rect(s, xywh[i * 4], xywh[i * 4 + 1],
                                       xywh[i * 4 + 2], xywh[i * 4 + 3]);
}
void daisy_material_destroy(struct daisy_material_surface_v1 *s) {
  if (s) {
    void *cb = wl_proxy_get_user_data((struct wl_proxy *)s);
    daisy_material_surface_v1_destroy(s);
    free(cb);
  }
}
int daisy_material_set_x11(void *connection, uint32_t window, uint32_t kind,
                           uint32_t theme) {
  xcb_connection_t *c = connection;
  if (!c || !window || kind > 2 || theme > 2)
    return 0;
  const char *name = "_DAISY_MATERIAL_V1";
  xcb_intern_atom_reply_t *a =
      xcb_intern_atom_reply(c, xcb_intern_atom(c, 0, strlen(name), name), NULL);
  if (!a)
    return 0;
  uint32_t values[] = {1, kind, theme};
  xcb_generic_error_t *error = xcb_request_check(
      c, xcb_change_property_checked(c, XCB_PROP_MODE_REPLACE, window, a->atom,
                                     XCB_ATOM_CARDINAL, 32, 3, values));
  free(a);
  xcb_flush(c);
  if (error) {
    free(error);
    return 0;
  }
  return 1;
}
