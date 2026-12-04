// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// A story waiting on a ruling, as a report to Ops carries it: its newest comment (the question, an
// `nsail:ruling` block or prose), by id, so an answer can say which question it answers.
public sealed record RulingAsk(int Story, string Title, long CommentId, string Body);
