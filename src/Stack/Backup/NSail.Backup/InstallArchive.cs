// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.IO.Compression;
using System.Text.Json;

namespace NSail.Backup;

/// <summary>One archive that carries everything an install IS: its data, its settings — they
/// are rows — and the DataProtection key ring that makes its sealed secrets readable again.
/// The manifest travels inside so the archive can be refused before a byte of it is written
/// anywhere.</summary>
public static class InstallArchive
{
    static readonly JsonSerializerOptions ManifestFormat = new() { WriteIndented = true };

    public static async Task<BackupManifest> Create(InstallDescriptor install, Stream destination, string? passphrase = null, CancellationToken cancelToken = default)
    {
        var workspace = Directory.CreateTempSubdirectory("nsail-backup");

        try
        {
            var dumpFilePath = Path.Combine(workspace.FullName, Postgres.DumpEntryName);

            InstallBackup.RefuseAnotherDatabase(install);

            var certificate = install.KeyRingCertificatePath;

            if (certificate is not null && !File.Exists(certificate))
            {
                throw new BackupFailure($"{KeyRing.NoCertificateAt(certificate)} The ring's keys would travel without what opens them.");
            }

            await Postgres.Dump(install.DumpConnectionString ?? install.ConnectionString, dumpFilePath, cancelToken);

            var keyRing = new DirectoryInfo(install.KeyRingPath);

            var salt = passphrase is null ? [] : ArchiveCipher.NewSalt();
            var cipher = passphrase is null ? null : ArchiveCipher.Derive(passphrase, salt, ArchiveCipher.DefaultIterations);

            var manifest = new BackupManifest
            {
                ArchiveVersion = certificate is not null ? BackupManifest.CertificateArchiveVersion
                    : cipher is not null ? BackupManifest.EncryptedArchiveVersion
                    : BackupManifest.PlainArchiveVersion,
                Encrypted = cipher is not null,
                KeySalt = Convert.ToBase64String(salt),
                KeyIterations = cipher is null ? 0 : ArchiveCipher.DefaultIterations,
                Product = install.Product,
                Database = DatabaseName(install.ConnectionString),
                PostgresVersion = await Postgres.ServerVersion(install.ConnectionString, cancelToken),
                SchemaVersion = install.SchemaVersion,
                TakenAtUtc = DateTime.UtcNow,
                HasKeyRing = keyRing.Exists && keyRing.EnumerateFiles().Any(),
                HasKeyRingCertificate = certificate is not null
            };

            using (var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true))
            {
                var manifestEntry = archive.CreateEntry(BackupManifest.EntryName);

                await using (var manifestStream = manifestEntry.Open())
                {
                    await JsonSerializer.SerializeAsync(manifestStream, manifest, ManifestFormat, cancelToken);
                }

                await AddFile(archive, dumpFilePath, Postgres.DumpEntryName, cipher, cancelToken);

                if (keyRing.Exists)
                {
                    foreach (var key in keyRing.EnumerateFiles("*.xml"))
                    {
                        await AddFile(archive, key.FullName, KeyRing.ArchiveFolder + key.Name, cipher, cancelToken);
                    }
                }

                if (certificate is not null)
                {
                    await AddFile(archive, certificate, KeyRing.CertificateEntry, cipher, cancelToken);
                }
            }

            return manifest;
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    /// <summary>The archive file, created owner-only: it holds the whole database and the key
    /// ring, and a umask-default mode would let any local account read both.</summary>
    public static FileStream CreateFile(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, options);
    }

    public static async Task<BackupManifest> ReadManifest(Stream source, CancellationToken cancelToken = default)
    {
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);

        return await ReadManifest(archive, cancelToken);
    }

    /// <summary>Replace, not merge: the database is rebuilt from the dump, and the key ring's keys
    /// are replaced by the archive's, staged first and swapped in only once the database
    /// restored. <see cref="RestorePlan"/> raises the
    /// refusals the manifest decides; an encrypted archive's missing or wrong passphrase, and a
    /// truncated one, raise <see cref="BackupFailure"/> here, before the database is touched.</summary>
    public static async Task Restore(InstallDescriptor install, Stream source, string? passphrase = null, CancellationToken cancelToken = default)
    {
        var workspace = Directory.CreateTempSubdirectory("nsail-restore");

        try
        {
            using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);

            var manifest = await ReadManifest(archive, cancelToken);

            var cipher = manifest.Encrypted ? DeriveCipher(manifest, passphrase) : null;

            var dumpEntry = archive.GetEntry(Postgres.DumpEntryName)
                ?? throw new BackupFailure($"The archive carries no '{Postgres.DumpEntryName}'.");

            var dumpFilePath = Path.Combine(workspace.FullName, Postgres.DumpEntryName);

            await Extract(dumpEntry, dumpFilePath, cipher, cancelToken);

            var keys = archive.Entries
                .Where(entry => entry.FullName.StartsWith(KeyRing.ArchiveFolder, StringComparison.Ordinal))
                .Where(entry => Path.GetFileName(entry.FullName).Length > 0)
                .ToList();

            // Unsealed inside the ring's own directory (a mount cannot be renamed, and a move
            // across volumes is a copy) before anything is replaced: a wrong passphrase or a
            // failed extract fails here, with the install untouched.
            var certificateEntry = archive.GetEntry(KeyRing.CertificateEntry);

            if (certificateEntry is not null && install.KeyRingCertificatePath is null)
            {
                throw new BackupFailure(CertificateNowhere);
            }

            var keyRing = Directory.CreateDirectory(install.KeyRingPath);

            var staging = keys.Count == 0 && certificateEntry is null ? null : CreateStaging(keyRing);

            var stagedCertificate = staging is null ? null : Path.Combine(staging.FullName, KeyRing.CertificateEntry);

            try
            {
                foreach (var key in keys)
                {
                    await Extract(key, Path.Combine(staging!.FullName, Path.GetFileName(key.FullName)), cipher, cancelToken);
                }

                var writesCertificate = false;

                if (certificateEntry is not null)
                {
                    await Extract(certificateEntry, stagedCertificate!, cipher, cancelToken);

                    writesCertificate = RefuseUnwritableCertificate(stagedCertificate!, install.KeyRingCertificatePath!);
                }

                await Postgres.Restore(install.ConnectionString, dumpFilePath, cancelToken);

                if (staging is null)
                {
                    return;
                }

                // Ahead of the keys it opens, and copied over rather than moved: the file the
                // setting names may be a mount of its own.
                if (certificateEntry is not null)
                {
                    if (writesCertificate)
                    {
                        File.Copy(stagedCertificate!, install.KeyRingCertificatePath!, overwrite: true);
                    }

                    File.Delete(stagedCertificate!);
                }

                // Moved in before the stale keys go, so the ring is never without a key.
                var restored = new HashSet<string>(StringComparer.Ordinal);

                foreach (var key in staging.GetFiles())
                {
                    key.MoveTo(Path.Combine(keyRing.FullName, key.Name), overwrite: true);

                    restored.Add(key.Name);
                }

                // An archive with no keys leaves the ring as it is, whether or not it carries a
                // certificate.
                if (keys.Count > 0)
                {
                    foreach (var stale in keyRing.GetFiles("*.xml").Where(stale => !restored.Contains(stale.Name)))
                    {
                        stale.Delete();
                    }
                }
            }
            finally
            {
                staging?.Refresh();

                if (staging?.Exists == true)
                {
                    staging.Delete(recursive: true);
                }
            }
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    internal static string CertificateNowhere
    {
        get
        {
            return $"This archive's keys are encrypted with a certificate it carries, and this install names no {KeyRing.CertificateKey} to write it to. Set it, then restore.";
        }
    }

    // Judged before the database is touched, so a target the restore cannot write refuses with
    // the install as it was. False when it already holds the same bytes, so a read-only mount of
    // the right certificate restores.
    static bool RefuseUnwritableCertificate(string staged, string target)
    {
        if (Directory.Exists(target))
        {
            throw new BackupFailure($"{KeyRing.CertificateKey} names '{target}', which is a directory: it names the certificate's file. Nothing was restored.");
        }

        try
        {
            if (File.Exists(target))
            {
                if (File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(staged)))
                {
                    return false;
                }

                using (File.Open(target, FileMode.Open, FileAccess.Write))
                {
                }
            }
            else
            {
                var folder = Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                using (new FileStream(Path.Combine(folder.FullName, ".restore-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BackupFailure($"{KeyRing.CertificateKey} names '{target}', which this restore cannot read or write ({exception.Message}). Nothing was restored.");
        }

        return true;
    }

    // Owner-only: the keys sit in it unsealed, and a restore killed midway leaves it behind.
    static DirectoryInfo CreateStaging(DirectoryInfo keyRing)
    {
        var path = Path.Combine(keyRing.FullName, ".restore-" + Guid.NewGuid().ToString("N"));

        if (OperatingSystem.IsWindows())
        {
            return Directory.CreateDirectory(path);
        }

        return Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    static ArchiveCipher DeriveCipher(BackupManifest manifest, string? passphrase)
    {
        if (passphrase is null)
        {
            throw new BackupFailure("This archive is encrypted and needs its passphrase.");
        }

        try
        {
            return ArchiveCipher.Derive(passphrase, Convert.FromBase64String(manifest.KeySalt), manifest.KeyIterations);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            throw new BackupFailure("This archive's manifest carries no usable encryption parameters.");
        }
    }

    internal static async Task AddFile(ZipArchive archive, string path, string entryName, ArchiveCipher? cipher, CancellationToken cancelToken)
    {
        // A sealed entry is incompressible.
        var level = cipher is not null
            ? CompressionLevel.NoCompression
            : entryName == Postgres.DumpEntryName ? CompressionLevel.SmallestSize : CompressionLevel.Optimal;
        var entry = archive.CreateEntry(entryName, level);

        await using var entryStream = entry.Open();
        await using var file = File.OpenRead(path);

        if (cipher is null)
        {
            await file.CopyToAsync(entryStream, cancelToken);

            return;
        }

        await cipher.Encrypt(file, entryStream, entryName, cancelToken);
    }

    internal static async Task Extract(ZipArchiveEntry entry, string path, ArchiveCipher? cipher, CancellationToken cancelToken)
    {
        await using var entryStream = entry.Open();
        await using var file = File.Create(path);

        if (cipher is null)
        {
            await entryStream.CopyToAsync(file, cancelToken);

            return;
        }

        await cipher.Decrypt(entryStream, file, entry.FullName, cancelToken);
    }

    public static string NameFor(BackupManifest manifest)
    {
        return $"{manifest.Product.ToLowerInvariant()}-{manifest.TakenAtUtc:yyyyMMdd-HHmmss}.nsail.zip";
    }

    internal static async Task<BackupManifest> ReadManifest(ZipArchive archive, CancellationToken cancelToken)
    {
        var entry = archive.GetEntry(BackupManifest.EntryName)
            ?? throw new BackupFailure($"The archive carries no '{BackupManifest.EntryName}' and cannot be identified.");

        await using var stream = entry.Open();

        return await JsonSerializer.DeserializeAsync<BackupManifest>(stream, cancellationToken: cancelToken)
            ?? throw new BackupFailure("The archive's manifest is empty.");
    }

    static string DatabaseName(string connectionString)
    {
        return new Npgsql.NpgsqlConnectionStringBuilder(connectionString).Database ?? "";
    }
}
