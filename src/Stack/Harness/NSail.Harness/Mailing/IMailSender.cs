// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Mailing;

// Sends the harness's own mail: one message, plain text, to every address given.
public interface IMailSender
{
    Task Send(IReadOnlyCollection<string> to, string subject, string body, CancellationToken ct = default);
}
