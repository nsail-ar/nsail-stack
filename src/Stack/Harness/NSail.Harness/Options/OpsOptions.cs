// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// The Ops this Harness reports to. No Url, it reports nowhere.
public sealed class OpsOptions
{
    public string? Url { get; set; }
    public string? Token { get; set; }
    public string? TokenFile { get; set; }
    public int Minutes { get; set; } = 5;

    // The most a report's body weighs, in bytes: under Ops' own ceiling, which refuses rather than cuts.
    // Never less than OpsReporter.MinBytes.
    public int MaxBytes { get; set; } = 60 * 1024;

    // Whether this machine takes the settings Ops holds for it (OpsSettings); off, it keeps its own
    // files' values and refuses Ops' altogether, the kept ones included.
    public bool TakeSettings { get; set; } = true;

    // Ops signers whose answers the seats read as the crew's: key id to the base64 SubjectPublicKeyInfo
    // of its ECDSA P-256 key. An answer not signed by one of them reaches the seats as untrusted text.
    public Dictionary<string, string> Signers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? ResolveToken()
    {
        return !string.IsNullOrWhiteSpace(Token) ? Token.Trim()
            : !string.IsNullOrWhiteSpace(TokenFile) && File.Exists(TokenFile) ? File.ReadAllText(TokenFile).Trim() : null;
    }
}
