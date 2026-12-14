// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;

namespace NSail.Harness.Api;

// An answer Ops hands back in a report's reply: Comment is composed by Ops, By is the person who
// answered there. CommentId is the newest comment of the story when Ops read the question; Repository
// is the reporting Harness's. Signer names the key (Harness:Ops:Signers) whose ECDSA P-256 signature (IEEE P1363 r||s, base64)
// over SignedText covers the answer; unsigned or unverified, the Harness lays the comment as untrusted text.
public sealed record RulingAnswer(string Id, string Repository, int Story, long CommentId, string Comment, string? By = null, string? Signer = null, string? Signature = null)
{
    public string SignedText()
    {
        return string.Create(CultureInfo.InvariantCulture, $"nsail-ruling\n{Id}\n{Repository}\n{Story}\n{CommentId}\n{By?.Length}\n{By}\n{Comment}");
    }
}
