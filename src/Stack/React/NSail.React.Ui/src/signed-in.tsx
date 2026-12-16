// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import type { ReactNode } from "react";
import { useSession } from "@nsail/stack";
import { NsProblem } from "./problem";

export interface NsSignedInProps {
  /** Drawn instead when the session is read and nobody is signed in. */
  anonymous?: ReactNode;
  children: ReactNode;
}

/** A region that requires a session: its content is drawn only once the session is read and
 * signed in — never while it is being read, and never from a read that failed, which is drawn as
 * its failure, with a retry where a second try can pass. */
export function NsSignedIn({ anonymous, children }: NsSignedInProps) {
  const session = useSession();

  if (session.state === "failed") {
    return <NsProblem problem={session.problem} retry={session.reload} />;
  }

  if (session.state !== "loaded") {
    return null;
  }

  return session.data.isAuthenticated ? children : (anonymous ?? null);
}
