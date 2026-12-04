// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Mailing;

// A mail the harness sends: its text for every reader, and an HTML body beside it for the readers
// that show one, whose images travel inside the mail (an `<img src="cid:{ContentId}">`), so a reader
// that blocks remote images still shows them.
public sealed record OutgoingMail(IReadOnlyCollection<string> To, string Subject, string Text, string? Html = null)
{
    public IReadOnlyList<MailImage> Images { get; init; } = [];
}

public sealed record MailImage(string ContentId, string Path);
