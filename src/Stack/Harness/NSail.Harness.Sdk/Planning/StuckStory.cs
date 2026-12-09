// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// A story no worker takes, at the head of the PR that stands for it; Note is what the plan says of it.
public sealed record StuckStory(int Story, string Sha, string Note);
