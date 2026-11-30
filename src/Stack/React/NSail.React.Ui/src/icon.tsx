// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import SvgIcon from "@mui/material/SvgIcon";
import { useStrings } from "@nsail/stack";

/** One shape of a mark, with the fill the brand fixes. */
export interface IconPath {
  d: string;
  fill?: string;
}

/** A drawing outside the 960 grid, such as a provider's mark: its shapes in the space they were
 * drawn in (the kits' brand catalogs use `0 0 24 24`), each keeping its own fill. */
export interface IconMark {
  viewBox: string;
  paths: readonly IconPath[];
}

/** What `NsIcon` draws: a Material Symbols path on the 960 grid (`0 -960 960 960`), in the ink of
 * what it names, or a mark. Not `NSail.Icons.Glyph`, which is SVG markup and does not draw here. */
export type IconDrawing = string | IconMark;

export interface NsIconProps {
  icon: IconDrawing;
  /** A string key naming the glyph for a screen reader; without it the glyph is decoration. */
  label?: string;
}

const grid = "0 -960 960 960";

export function NsIcon({ icon, label }: NsIconProps) {
  const strings = useStrings();
  const { viewBox, paths } = typeof icon === "string" ? { viewBox: grid, paths: [{ d: icon }] } : icon;

  return (
    <SvgIcon viewBox={viewBox} fontSize="inherit" titleAccess={label ? strings.translate(label) : undefined}>
      {paths.map((path, index) => (
        <path key={index} d={path.d} fill={path.fill} />
      ))}
    </SvgIcon>
  );
}
