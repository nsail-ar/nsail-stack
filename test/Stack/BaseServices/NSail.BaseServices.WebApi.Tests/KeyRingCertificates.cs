// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>Key-ring certificates as an install's configuration names them: password-less
/// PKCS#12 files.</summary>
static class KeyRingCertificates
{
    static readonly Lazy<string> Made = new(() =>
    {
        // Beside the binaries and kept across runs: the hosts that ask for it share the ring under
        // that same folder, and a new certificate each run would leave the last run's keys unread.
        var path = Path.Combine(AppContext.BaseDirectory, "keyring-tests.pfx");

        if (!File.Exists(path))
        {
            var staging = path + "." + Guid.NewGuid().ToString("N");

            Write(staging, "nsail-tests");

            File.Move(staging, path, overwrite: true);
        }

        return path;
    });

    /// <summary>The certificate a host outside Development is given so it starts.</summary>
    public static string Shared
    {
        get
        {
            return Made.Value;
        }
    }

    public static void Write(string path, string subject)
    {
        using var key = RSA.Create(2048);

        var request = new CertificateRequest($"CN={subject}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12));
    }
}
