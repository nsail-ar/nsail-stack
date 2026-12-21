#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
#
# Fails when a workflow runs code that can move under it or leaves a credential behind:
#   - every `uses:` names a full 40-hex commit SHA (a tag can be moved, a commit cannot); a local
#     action (`./…`) and a `docker://` image are exempt;
#   - every `actions/checkout` step sets `persist-credentials: false`, so no later step finds the
#     token in .git/config.
#
#   workflows-lint.sh [file…]      (default: .github/workflows/*.yml and *.yaml)
set -euo pipefail

if [ $# -eq 0 ]; then
  shopt -s nullglob
  set -- .github/workflows/*.yml .github/workflows/*.yaml
fi

awk '
  function indent(s) { match(s, /^ */); return RLENGTH }
  function fail(file, line, msg) { printf "::error file=%s,line=%d::%s\n", file, line, msg; bad = 1 }
  function close_step() {
    if (checkout && !persisted) fail(file, checkout, "actions/checkout without persist-credentials: false")
    dash = -1; checkout = 0; persisted = 0
  }
  FNR == 1 { close_step(); file = FILENAME }
  /^[ \t]*(#|$)/ { next }
  {
    i = indent($0)
    if (dash >= 0 && i <= dash) close_step()
    if (dash < 0 && $0 ~ /^ *- /) dash = i
  }
  /^ *(- +)?uses:/ {
    v = $0
    sub(/^ *(- +)?uses: */, "", v); sub(/ +#.*$/, "", v); sub(/ +$/, "", v); gsub(/["\047]/, "", v)
    ref = v; sub(/^.*@/, "", ref)
    if (v !~ /^\.\// && v !~ /^docker:\/\// && (v !~ /@/ || length(ref) != 40 || ref ~ /[^0-9a-f]/))
      fail(file, FNR, "action not pinned to a 40-hex commit SHA: " v)
    if (v ~ /^actions\/checkout@/) checkout = FNR
  }
  /^ *persist-credentials: *["\047]?false["\047]? *(#.*)?$/ { persisted = 1 }
  END { close_step(); exit bad }
' "$@"
