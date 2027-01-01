// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Lanes;

// A git command of the harness that failed or never answered: the machine's fault where nothing else accounts for it.
public sealed class GitFault(string message) : InvalidOperationException(message);
