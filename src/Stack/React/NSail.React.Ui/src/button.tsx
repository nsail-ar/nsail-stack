// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import type { ButtonHTMLAttributes, MouseEvent, ReactNode } from "react";
import Button from "@mui/material/Button";
import { useState } from "react";
import { problemOf, useStrings, type Problem } from "@nsail/stack";
import { faces } from "./faces";
import { NsProblem } from "./problem";

export interface NsButtonProps extends Omit<ButtonHTMLAttributes<HTMLButtonElement>, "children" | "color"> {
  /** A string key, never a sentence: the label is the catalog's. */
  text: string;
  variant?: "default" | "primary" | "danger" | "quiet";
  busy?: boolean;
  /** Drawn before the word; while busy, the progress takes its place. */
  icon?: ReactNode;
  /** An act that sends: the button is busy until it settles, a second press while it runs is
   * ignored, and a throw is drawn under the button as its refusal — never swallowed. Runs after
   * `onClick`. */
  onPress?: () => Promise<unknown> | void;
}

export function NsButton({ text, variant = "default", busy = false, icon, type = "button", disabled, onPress, onClick, ...rest }: NsButtonProps) {
  const strings = useStrings();
  const [pressing, setPressing] = useState(false);
  const [problem, setProblem] = useState<Problem | null>(null);
  const working = busy || pressing;

  async function run() {
    if (!onPress || pressing) {
      return;
    }

    setPressing(true);
    setProblem(null);

    try {
      await onPress();
    } catch (error) {
      setProblem(problemOf(error));
    } finally {
      setPressing(false);
    }
  }

  function press(event: MouseEvent<HTMLButtonElement>) {
    onClick?.(event);
    void run();
  }

  // At the start, the progress sits beside the word in the icon's slot; centred, the vendor hides the word under it.
  const button = (
    <Button {...rest} {...faces[variant]} type={type} onClick={onPress || onClick ? press : undefined} disabled={disabled || working} loading={working || undefined} loadingPosition="start" startIcon={working ? undefined : icon} aria-busy={working || undefined}>
      {strings.translate(text)}
    </Button>
  );

  // One wrapper in both states, so the button is never remounted and keeps the focus when a refusal appears.
  return (
    <span style={problem ? { display: "inline-flex", flexDirection: "column", alignItems: "flex-start", gap: 8 } : { display: "contents" }}>
      {button}
      {problem && <NsProblem problem={problem} retry={onPress ? () => void run() : undefined} />}
    </span>
  );
}
