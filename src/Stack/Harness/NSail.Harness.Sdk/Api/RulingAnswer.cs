// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// An answer Ops hands back in a report's reply: Comment is composed and signed by Ops. CommentId is
// the newest comment of the story when Ops read the question; Repository is the reporting Harness's.
public sealed record RulingAnswer(string Id, string Repository, int Story, long CommentId, string Comment);
