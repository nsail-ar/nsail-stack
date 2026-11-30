// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import type { MouseEvent } from "react";
import Button from "@mui/material/Button";
import Link from "@mui/material/Link";
import { useStrings } from "@nsail/stack";
import { isInert } from "./address";
import { faces } from "./faces";
import { follow } from "./follow";
import { NsIcon, type IconDrawing } from "./icon";

export interface NsLinkProps {
  /** An address of the client's route table, or a way out of the client (a provider's sign-in).
   * An empty one, a scheme no door opens (`javascript:`, `data:`) or one the browser reads as
   * another host draws the link disabled with no `href`, whatever the string came from. */
  href: string;
  /** A string key: the link's word and its accessible name. */
  text: string;
  icon?: IconDrawing;
  /** Inline is a word in the text; default and primary wear NsButton's face of the same name. */
  variant?: "inline" | "default" | "primary";
  /** A client router's navigation; without it the link is a plain one. */
  onNavigate?: (href: string) => void;
}

/** A link that may carry a glyph beside its word: an anchor, so it is followed from the keyboard
 * and its address stays copyable whichever face it wears. */
export function NsLink({ href, text, icon, variant = "inline", onNavigate }: NsLinkProps) {
  const strings = useStrings();
  const word = strings.translate(text);
  const glyph = icon && <NsIcon icon={icon} />;
  const inert = isInert(href);

  function click(event: MouseEvent) {
    follow(event, href, onNavigate);
  }

  if (variant === "inline") {
    const sx = { display: "inline-flex", alignItems: "center", gap: 0.5 };

    if (inert) {
      return (
        <Link component="span" aria-disabled="true" color="text.disabled" underline="none" sx={sx}>
          {glyph}
          {word}
        </Link>
      );
    }

    return (
      <Link href={href} onClick={click} sx={sx}>
        {glyph}
        {word}
      </Link>
    );
  }

  if (inert) {
    return (
      <Button {...faces[variant]} disabled startIcon={glyph}>
        {word}
      </Button>
    );
  }

  return (
    <Button {...faces[variant]} href={href} onClick={click} startIcon={glyph}>
      {word}
    </Button>
  );
}
