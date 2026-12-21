// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Security.Cryptography.X509Certificates;

namespace NSail.Backup;

/// <summary>Where the DataProtection key ring lives for an install. Deliberate rather than
/// the framework default, which picks a machine-dependent home the archive cannot find and a
/// restored install would not inherit: without the key ring every sealed secret in a restored
/// install — the storage credential, the Google grant, the ARCA certificate — is unreadable.</summary>
public static class KeyRing
{
    public const string FolderName = "keyring";

    public const string ArchiveFolder = "keyring/";

    /// <summary>The setting naming the certificate the ring's keys are encrypted with at rest: a
    /// .pfx file with its private key and no password, absolute or relative to the content
    /// root.</summary>
    public const string CertificateKey = "Security:KeyRingCertificate";

    /// <summary>Outside <see cref="ArchiveFolder"/>, so a restore never takes it for a key.</summary>
    public const string CertificateEntry = "keyring.pfx";

    public static DirectoryInfo Home(string contentRootPath)
    {
        var path = Path.Combine(contentRootPath, "data", FolderName);

        return new DirectoryInfo(path);
    }

    public static string? CertificatePath(string contentRootPath, string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        return Path.GetFullPath(configured, contentRootPath);
    }

    public static string NoCertificateAt(string path)
    {
        return $"{CertificateKey} names '{path}', and there is no file there.";
    }

    public static X509Certificate2 LoadCertificate(string path)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(NoCertificateAt(path));
        }

        var certificate = X509CertificateLoader.LoadPkcs12FromFile(path, null);

        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();

            throw new InvalidOperationException($"{CertificateKey} names '{path}', which holds no private key: the ring's keys could be encrypted and never read back.");
        }

        return certificate;
    }
}
