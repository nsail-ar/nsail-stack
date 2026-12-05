// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Mailing;

// How the harness sends its own mail (a Standup worker's): SmtpMailSender through Harness:Mail, or a
// host's own.
public interface IMailSender
{
    Task Send(OutgoingMail mail, CancellationToken ct = default);
}
