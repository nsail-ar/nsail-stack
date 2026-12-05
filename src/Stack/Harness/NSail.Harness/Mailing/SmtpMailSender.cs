// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace NSail.Harness.Mailing;

// The relay of HarnessOptions.Mail, over STARTTLS when the server offers it and signed in when a user is set.
public sealed class SmtpMailSender(HarnessOptions options) : IMailSender
{
    public async Task Send(OutgoingMail mail, CancellationToken ct = default)
    {
        var relay = options.Mail;
        if (string.IsNullOrWhiteSpace(relay.Host) || string.IsNullOrWhiteSpace(relay.From))
        {
            throw new InvalidOperationException("Harness:Mail names no Host or From: the harness has no relay to send through");
        }

        using var message = Compose(mail, relay.From);
        using var client = new SmtpClient();
        await client.ConnectAsync(relay.Host, relay.Port, SecureSocketOptions.StartTlsWhenAvailable, ct);
        if (relay.ResolveUser() is { } user)
        {
            await client.AuthenticateAsync(user, relay.ResolvePassword() ?? "", ct);
        }

        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }

    // The text, and beside it the HTML with its images inside the mail; an image whose file is missing
    // is left out rather than failing the mail.
    internal static MimeMessage Compose(OutgoingMail mail, string from)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(from));
        foreach (var address in mail.To)
        {
            message.To.Add(MailboxAddress.Parse(address));
        }

        message.Subject = mail.Subject;
        var body = new BodyBuilder { TextBody = mail.Text, HtmlBody = mail.Html };
        if (mail.Html is not null)
        {
            foreach (var image in mail.Images.Where(i => File.Exists(i.Path)))
            {
                body.LinkedResources.Add(image.Path).ContentId = image.ContentId;
            }
        }

        message.Body = body.ToMessageBody();
        return message;
    }
}
