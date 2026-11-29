// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import type { Issue, Strings } from "@nsail/stack";

/** A member's refusals, one line each, under the id its input names in `aria-describedby`. */
export function refusals(id: string, issues: Issue[], strings: Strings) {
  return issues.length > 0 ? (
    <span id={`${id}-issues`}>
      {issues.map((issue, index) => (
        <span key={index} style={{ display: "block" }}>
          {strings.issue(issue)}
        </span>
      ))}
    </span>
  ) : undefined;
}
