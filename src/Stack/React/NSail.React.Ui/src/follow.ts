// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import type { MouseEvent } from "react";

/** Hands a plain click on a link to the client's router; a modified or middle click stays the
 * browser's, so a new tab still opens. */
export function follow(event: MouseEvent, href: string, onNavigate?: (href: string) => void) {
  if (!onNavigate || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey || event.button !== 0) {
    return;
  }

  event.preventDefault();
  onNavigate(href);
}
