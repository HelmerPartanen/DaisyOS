/* SPDX-License-Identifier: MIT */
#include "daisy-material.h"
#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <xcb/xcb.h>
int main(int argc, char **argv) {
  if (argc != 4) {
    fprintf(stderr, "Usage: daisy-material-x11 WINDOW KIND THEME\n");
    return 2;
  }
  unsigned long values[3];
  for (int i = 0; i < 3; ++i) {
    char *end;
    errno = 0;
    values[i] = strtoul(argv[i + 1], &end, 0);
    if (errno || !*argv[i + 1] || *end || values[i] > UINT32_MAX)
      return 2;
  }
  if (values[1] > 2 || values[2] > 2)
    return 2;
  xcb_connection_t *c = xcb_connect(NULL, NULL);
  if (xcb_connection_has_error(c)) {
    xcb_disconnect(c);
    return 1;
  }
  int result = daisy_material_set_x11(c, values[0], values[1], values[2]);
  xcb_disconnect(c);
  return result ? 0 : 1;
}
