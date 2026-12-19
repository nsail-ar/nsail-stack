// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import Alert from "@mui/material/Alert";
import AlertTitle from "@mui/material/AlertTitle";
import { isRetryable, useStrings, type Problem } from "@nsail/stack";
import { NsButton } from "./button";

/** A refusal in place: its title and issues, with a retry where a second try can pass. */
export function NsProblem({ problem, retry }: { problem: Problem; retry?: () => void }) {
  const strings = useStrings();

  return (
    <Alert severity="error" role="alert" action={retry && isRetryable(problem) ? <NsButton text="Common.Retry" variant="quiet" onClick={retry} /> : undefined}>
      <AlertTitle>{strings.problem(problem)}</AlertTitle>
      {problem.issues.map((issue, index) => (
        <div key={index}>{strings.issue(issue)}</div>
      ))}
    </Alert>
  );
}
