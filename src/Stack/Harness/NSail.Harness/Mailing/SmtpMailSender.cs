// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace NSail.Harness.Mailing;

// The relay of HarnessOptions.Mail, over STARTTLS when the server offers it and signed in when a user is set.
public sealed class SmtpMailSender(HarnessOptions options) : IMailSender
{
    public async Task Send(IReadOnlyCollection<string> to, string subject, string body, CancellationToken ct = default)
    {
        var mail = options.Mail;
        if (string.IsNullOrWhiteSpace(mail.Host) || string.IsNullOrWhiteSpace(mail.From))
        {
            throw new InvalidOperationException("Harness:Mail names no Host or From: the harness has no relay to send through");
        }

        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(mail.From));
        foreach (var address in to)
        {
            message.To.Add(MailboxAddress.Parse(address));
        }

        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = body };

        using var client = new SmtpClient();
        await client.ConnectAsync(mail.Host, mail.Port, SecureSocketOptions.StartTlsWhenAvailable, ct);
        if (mail.ResolveUser() is { } user)
        {
            await client.AuthenticateAsync(user, mail.ResolvePassword() ?? "", ct);
        }

        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }
}
