// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import type { ButtonHTMLAttributes, ReactNode } from "react";
import Button from "@mui/material/Button";
import { useStrings } from "@nsail/stack";
import { faces } from "./faces";

export interface NsButtonProps extends Omit<ButtonHTMLAttributes<HTMLButtonElement>, "children" | "color"> {
  /** A string key, never a sentence: the label is the catalog's. */
  text: string;
  variant?: "default" | "primary" | "danger" | "quiet";
  busy?: boolean;
  /** Drawn before the word; while busy, the progress takes its place. */
  icon?: ReactNode;
}

export function NsButton({ text, variant = "default", busy = false, icon, type = "button", disabled, ...rest }: NsButtonProps) {
  const strings = useStrings();

  // At the start, the progress sits beside the word in the icon's slot; centred, the vendor hides the word under it.
  return (
    <Button {...rest} {...faces[variant]} type={type} disabled={disabled || busy} loading={busy || undefined} loadingPosition="start" startIcon={busy ? undefined : icon} aria-busy={busy || undefined}>
      {strings.translate(text)}
    </Button>
  );
}
