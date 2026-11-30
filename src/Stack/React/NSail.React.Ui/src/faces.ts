// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

/** The MUI face of each intention, one table so a button and a link at one intention read alike. */
export const faces = {
  default: { variant: "outlined", color: "inherit" },
  primary: { variant: "contained", color: "primary" },
  danger: { variant: "contained", color: "error" },
  quiet: { variant: "text", color: "primary" },
} as const;
