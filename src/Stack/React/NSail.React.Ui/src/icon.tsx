// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import SvgIcon from "@mui/material/SvgIcon";
import { useStrings } from "@nsail/stack";

/** One shape of a glyph: a path on the 960 grid, with the fill a brand's mark fixes. */
export interface GlyphPath {
  d: string;
  fill?: string;
}

/** An icon as the catalogs draw it: a Material Symbols path on the 960 grid (`0 -960 960 960`),
 * drawn in the ink of what it names, or the shapes of a mark that carries its own fills. */
export type Glyph = string | readonly GlyphPath[];

export interface NsIconProps {
  icon: Glyph;
  /** A string key naming the glyph for a screen reader; without it the glyph is decoration. */
  label?: string;
}

export function NsIcon({ icon, label }: NsIconProps) {
  const strings = useStrings();
  const paths = typeof icon === "string" ? [{ d: icon }] : icon;

  return (
    <SvgIcon viewBox="0 -960 960 960" fontSize="inherit" titleAccess={label ? strings.translate(label) : undefined}>
      {paths.map((path, index) => (
        <path key={index} d={path.d} fill={path.fill} />
      ))}
    </SvgIcon>
  );
}
