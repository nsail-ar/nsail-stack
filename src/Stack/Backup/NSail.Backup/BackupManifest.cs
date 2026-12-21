// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Backup;

/// <summary>What the archive says about itself, so a restore can refuse before it writes
/// anything. A backup returns an install to the exact state it was in — same server, same
/// schema — so the combination the dump was taken with travels inside the archive.</summary>
public sealed record BackupManifest
{
    public const int PlainArchiveVersion = 1;

    /// <summary>Written by an encrypted archive that carries no certificate, so a build that
    /// cannot unseal one refuses it by version instead of restoring ciphertext.</summary>
    public const int EncryptedArchiveVersion = 2;

    /// <summary>Written only by an archive that carries the key ring's certificate, so a build
    /// that would leave it behind refuses it by version instead of restoring keys nothing can
    /// read.</summary>
    public const int CertificateArchiveVersion = 3;

    /// <summary>The newest format this build writes and reads.</summary>
    public const int CurrentArchiveVersion = CertificateArchiveVersion;

    public const string EntryName = "manifest.json";

    public int ArchiveVersion { get; init; } = PlainArchiveVersion;

    public required string Product { get; init; }

    public required string Database { get; init; }

    /// <summary>Server version reported by the Postgres the dump was taken from.</summary>
    public required string PostgresVersion { get; init; }

    /// <summary>The last applied EF migration id. Two installs share a schema when they share
    /// this string; anything else is a guess.</summary>
    public required string SchemaVersion { get; init; }

    public required DateTime TakenAtUtc { get; init; }

    public bool HasKeyRing { get; init; }

    /// <summary>The certificate the ring's keys are encrypted with travels too
    /// (<see cref="KeyRing.CertificateEntry"/>), sealed whenever the keys are.</summary>
    public bool HasKeyRingCertificate { get; init; }

    /// <summary>The dump and the key ring are sealed under the operator's passphrase. False
    /// says the archive is readable by anyone who holds the file.</summary>
    public bool Encrypted { get; init; }

    /// <summary>Base64 salt of the passphrase key derivation; empty when not encrypted.</summary>
    public string KeySalt { get; init; } = "";

    public int KeyIterations { get; init; }
}
