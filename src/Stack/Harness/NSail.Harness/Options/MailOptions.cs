// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// The SMTP relay the harness sends its own mail through (a Standup worker's): the server, the
// address it sends from, and a sign-in — inline or from a file (a box hands its credentials over as
// files). With no Host the harness sends nothing, and a worker that would send fails saying so.
public sealed class MailOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? From { get; set; }
    public string? User { get; set; }
    public string? UserFile { get; set; }
    public string? Password { get; set; }
    public string? PasswordFile { get; set; }

    // An image shown at the top of an HTML mail (a PNG), inside the mail; relative to the host's folder.
    public string? Logo { get; set; }

    public string? ResolveUser()
    {
        return Resolve(User, UserFile);
    }

    public string? ResolvePassword()
    {
        return Resolve(Password, PasswordFile);
    }

    static string? Resolve(string? inline, string? file)
    {
        if (!string.IsNullOrWhiteSpace(inline)) return inline.Trim();
        return !string.IsNullOrWhiteSpace(file) && File.Exists(file) ? File.ReadAllText(file).Trim() : null;
    }
}
