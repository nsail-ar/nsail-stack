// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

const opened = new Set(["http", "https", "mailto", "tel", "otpauth"]);

/** Whether a link's address is one no door may open, as the Blazor NsLink reads it
 * (SurfaceContext.IsInert): empty; a scheme other than http(s), mailto, tel or otpauth; or an
 * address the browser reads as another host or scheme than the one written. Never repaired. */
export function isInert(href: string) {
  if (href.trim() === "") {
    return true;
  }

  // The browser strips a tab or a line break before it reads the scheme ("java\tscript:"), and
  // reads a backslash as a slash, so "/\host" is the protocol-relative "//host".
  if (/[\u0000-\u001f\u007f-\u009f\\]/.test(href) || href.startsWith("//")) {
    return true;
  }

  const scheme = /^\s*([a-z][a-z0-9+.-]*):/i.exec(href);

  return scheme !== null && !opened.has(scheme[1].toLowerCase());
}
