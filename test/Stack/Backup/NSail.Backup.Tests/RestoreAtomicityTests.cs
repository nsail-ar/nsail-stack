// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSail.Data;

namespace NSail.Backup.Tests;

/// <summary>A restore that fails changes nothing, and one that succeeds keeps the audit trail.</summary>
public sealed class RestoreAtomicityTests : IAsyncLifetime
{
    static readonly string Server =
        ConnectionStrings.Complete("Host=localhost;Database=postgres");

    readonly string _name = "nsail_rest_" + Guid.NewGuid().ToString("N")[..12];
    readonly string _dumpFilePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".dump");

    string Install
    {
        get
        {
            return new NpgsqlConnectionStringBuilder(Server) { Database = _name }.ConnectionString;
        }
    }

    public async Task InitializeAsync()
    {
        await Sql(Server, $"CREATE DATABASE \"{_name}\"");
        await Sql(Install, "CREATE TABLE notes (id int PRIMARY KEY, body text); INSERT INTO notes VALUES (1, 'before')");
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();

        await Sql(Server, $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");

        File.Delete(_dumpFilePath);
    }

    [Fact]
    public async Task ACorruptDumpLeavesTheDataIntact()
    {
        await File.WriteAllTextAsync(_dumpFilePath, "this is not a dump");

        await Assert.ThrowsAsync<BackupFailure>(() => Postgres.Restore(Install, _dumpFilePath));

        Assert.Equal("before", await Scalar("SELECT body FROM notes WHERE id = 1"));
    }

    // The live audit table outgrew the dump's, so the epilogue's insert fails after the schema
    // was dropped and the whole dump went in: only the single transaction brings the data back.
    [Fact]
    public async Task ARestoreThatFailsAfterTheDropLeavesTheDataIntact()
    {
        await Sql(Install, BackupAuditRow("in-the-dump"));

        await Postgres.Dump(Install, _dumpFilePath);

        await Sql(Install, $"ALTER TABLE {BackupAudit.TableName} ADD COLUMN later text");

        await Sql(Install, "UPDATE notes SET body = 'changed'");

        await Assert.ThrowsAsync<BackupFailure>(() => Postgres.Restore(Install, _dumpFilePath));

        Assert.Equal("changed", await Scalar("SELECT body FROM notes WHERE id = 1"));
        Assert.Equal("later", await Scalar($"SELECT attname FROM pg_attribute WHERE attrelid = 'public.{BackupAudit.TableName}'::regclass AND attname = 'later'"));
    }

    [Fact]
    public async Task ARestoreKeepsTheAuditRowsWrittenAfterTheBackup()
    {
        await Postgres.Dump(Install, _dumpFilePath);

        await Sql(Install, BackupAuditRow("after-the-backup"));

        await Sql(Install, "UPDATE notes SET body = 'changed'");

        await Postgres.Restore(Install, _dumpFilePath);

        Assert.Equal("before", await Scalar("SELECT body FROM notes WHERE id = 1"));
        Assert.Equal("1", await Scalar($"SELECT count(*) FROM {BackupAudit.TableName} WHERE archive = 'after-the-backup'"));
    }

    [Fact]
    public async Task ARestoreLeavesNoObjectTheDumpDidNotHold()
    {
        await Postgres.Dump(Install, _dumpFilePath);

        await Sql(Install, "CREATE TABLE later (id int)");

        await Postgres.Restore(Install, _dumpFilePath);

        Assert.Equal("", await Scalar("SELECT to_regclass('public.later')::text"));
    }

    [Fact]
    public async Task AFailedRestoreLeavesThePreviousRingIntactAndNoStagingBehind()
    {
        var ring = Directory.CreateTempSubdirectory("nsail-ring");

        try
        {
            await File.WriteAllTextAsync(Path.Combine(ring.FullName, "key-old.xml"), "old");

            await using var archive = new MemoryStream();

            using (var zip = new System.IO.Compression.ZipArchive(archive, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                await WriteManifest(zip);

                await using (var dump = zip.CreateEntry(Postgres.DumpEntryName).Open())
                {
                    await dump.WriteAsync("not a dump"u8.ToArray());
                }

                zip.CreateEntry(KeyRing.ArchiveFolder + "key-new.xml");
            }

            archive.Position = 0;

            var install = new InstallDescriptor
            {
                Product = "Test",
                ConnectionString = Install,
                KeyRingPath = ring.FullName,
                SchemaVersion = "x"
            };

            await Assert.ThrowsAsync<BackupFailure>(() => InstallArchive.Restore(install, archive));

            Assert.Equal(["key-old.xml"], ring.GetFileSystemInfos().Select(entry => entry.Name).ToArray());
        }
        finally
        {
            ring.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ARestoreReplacesTheRingWithTheArchivesKeys()
    {
        var ring = Directory.CreateTempSubdirectory("nsail-ring");

        try
        {
            await File.WriteAllTextAsync(Path.Combine(ring.FullName, "key-old.xml"), "old");

            await Postgres.Dump(Install, _dumpFilePath);

            await using var archive = new MemoryStream();

            using (var zip = new System.IO.Compression.ZipArchive(archive, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                await WriteManifest(zip);

                System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, _dumpFilePath, Postgres.DumpEntryName);
                zip.CreateEntry(KeyRing.ArchiveFolder + "key-new.xml");
            }

            archive.Position = 0;

            var install = new InstallDescriptor
            {
                Product = "Test",
                ConnectionString = Install,
                KeyRingPath = ring.FullName,
                SchemaVersion = "x"
            };

            await InstallArchive.Restore(install, archive);

            Assert.Equal(["key-new.xml"], ring.GetFileSystemInfos().Select(entry => entry.Name).ToArray());
        }
        finally
        {
            ring.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AnEncryptedArchiveRestoresOnlyWithItsPassphrase()
    {
        var ring = Directory.CreateTempSubdirectory("nsail-ring");

        try
        {
            await File.WriteAllTextAsync(Path.Combine(ring.FullName, "key-a.xml"), "a");

            await using var archive = new MemoryStream();

            await InstallArchive.Create(Descriptor(ring), archive, "right passphrase");

            await File.WriteAllTextAsync(Path.Combine(ring.FullName, "key-a.xml"), "changed");
            await File.WriteAllTextAsync(Path.Combine(ring.FullName, "key-b.xml"), "b");

            await Sql(Install, "UPDATE notes SET body = 'changed'");

            archive.Position = 0;

            await Assert.ThrowsAsync<BackupFailure>(() => InstallArchive.Restore(Descriptor(ring), archive, "wrong passphrase"));

            Assert.Equal("changed", await Scalar("SELECT body FROM notes WHERE id = 1"));
            Assert.Equal(["key-a.xml", "key-b.xml"], ring.GetFileSystemInfos().Select(entry => entry.Name).Order().ToArray());

            archive.Position = 0;

            await InstallArchive.Restore(Descriptor(ring), archive, "right passphrase");

            Assert.Equal("before", await Scalar("SELECT body FROM notes WHERE id = 1"));
            Assert.Equal(["key-a.xml"], ring.GetFileSystemInfos().Select(entry => entry.Name).ToArray());
            Assert.Equal("a", await File.ReadAllTextAsync(Path.Combine(ring.FullName, "key-a.xml")));
        }
        finally
        {
            ring.Delete(recursive: true);
        }
    }

    // A restore recreates the public schema, so the next backup is taken from one initdb did not
    // make: its archive must restore just the same.
    [Fact]
    public async Task AnArchiveOfARestoredInstallRestores()
    {
        var ring = Directory.CreateTempSubdirectory("nsail-ring");

        try
        {
            await using var first = new MemoryStream();

            await InstallArchive.Create(Descriptor(ring), first);

            first.Position = 0;

            await InstallArchive.Restore(Descriptor(ring), first);

            await using var second = new MemoryStream();

            await InstallArchive.Create(Descriptor(ring), second);

            await Sql(Install, "UPDATE notes SET body = 'changed'");

            second.Position = 0;

            await InstallArchive.Restore(Descriptor(ring), second);

            Assert.Equal("before", await Scalar("SELECT body FROM notes WHERE id = 1"));
        }
        finally
        {
            ring.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AnArchiveWithoutKeysLeavesTheInstallsRingAsItIs()
    {
        var empty = Directory.CreateTempSubdirectory("nsail-ring");
        var ring = Directory.CreateTempSubdirectory("nsail-ring");

        try
        {
            await using var archive = new MemoryStream();

            var manifest = await InstallArchive.Create(Descriptor(empty), archive);

            Assert.False(manifest.HasKeyRing);

            using (var zip = new System.IO.Compression.ZipArchive(archive, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true))
            {
                Assert.DoesNotContain(zip.Entries, entry => entry.FullName.StartsWith(KeyRing.ArchiveFolder, StringComparison.Ordinal) && entry.Name.Length > 0);
            }

            await File.WriteAllTextAsync(Path.Combine(ring.FullName, "key-live.xml"), "live");
            await Sql(Install, "UPDATE notes SET body = 'changed'");

            archive.Position = 0;

            await InstallArchive.Restore(Descriptor(ring), archive);

            Assert.Equal("before", await Scalar("SELECT body FROM notes WHERE id = 1"));
            Assert.Equal(["key-live.xml"], ring.GetFileSystemInfos().Select(entry => entry.Name).ToArray());
        }
        finally
        {
            empty.Delete(recursive: true);
            ring.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AnArchiveCarriesTheRingsKeysAndSaysSo()
    {
        var ring = Directory.CreateTempSubdirectory("nsail-ring");

        try
        {
            await File.WriteAllTextAsync(Path.Combine(ring.FullName, "key-a.xml"), "a");
            await File.WriteAllTextAsync(Path.Combine(ring.FullName, "note.txt"), "not a key");

            await using var archive = new MemoryStream();

            var manifest = await InstallArchive.Create(Descriptor(ring), archive);

            Assert.True(manifest.HasKeyRing);

            using var zip = new System.IO.Compression.ZipArchive(archive, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true);

            Assert.Equal([KeyRing.ArchiveFolder + "key-a.xml"], zip.Entries.Where(entry => entry.FullName.StartsWith(KeyRing.ArchiveFolder, StringComparison.Ordinal)).Select(entry => entry.FullName).ToArray());
        }
        finally
        {
            ring.Delete(recursive: true);
        }
    }

    // The other machine holds neither the keys nor the certificate: both come from the archive,
    // and what the first install sealed opens there.
    [Fact]
    public async Task AnArchiveCarriesTheRingsCertificateSealedAndARestoreElsewhereOpensWhatItSealed()
    {
        var source = Directory.CreateTempSubdirectory("nsail-install");
        var target = Directory.CreateTempSubdirectory("nsail-install");

        try
        {
            var ring = source.CreateSubdirectory("keyring");
            var certificate = Path.Combine(source.FullName, "keyring.pfx");

            WriteCertificate(certificate);

            var sealedSecret = Protector(ring, certificate).Protect("storage credential");

            await using var archive = new MemoryStream();

            var manifest = await InstallArchive.Create(Descriptor(ring) with { KeyRingCertificatePath = certificate }, archive, "right passphrase");

            Assert.True(manifest.HasKeyRingCertificate);
            Assert.Equal(BackupManifest.CertificateArchiveVersion, manifest.ArchiveVersion);

            using (var zip = new System.IO.Compression.ZipArchive(archive, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true))
            {
                await using var carried = zip.GetEntry(KeyRing.CertificateEntry)!.Open();
                await using var bytes = new MemoryStream();

                await carried.CopyToAsync(bytes);

                var clear = await File.ReadAllBytesAsync(certificate);

                Assert.True(bytes.ToArray().AsSpan().IndexOf(clear.AsSpan(0, 64)) < 0);
            }

            var restoredRing = target.CreateSubdirectory("keyring");
            var restoredCertificate = Path.Combine(target.FullName, "vault", "keyring.pfx");

            archive.Position = 0;

            await InstallArchive.Restore(Descriptor(restoredRing) with { KeyRingCertificatePath = restoredCertificate }, archive, "right passphrase");

            Assert.Equal("storage credential", Protector(restoredRing, restoredCertificate).Unprotect(sealedSecret));
        }
        finally
        {
            source.Delete(recursive: true);
            target.Delete(recursive: true);
        }
    }

    // A file where the setting's folder should be blocks the write even for root and on any OS;
    // a setting that names a folder is a secret mounted as a directory.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACertificateTheRestoreCannotWriteRefusesBeforeTheDatabaseIsTouched(bool namesAFolder)
    {
        var install = Directory.CreateTempSubdirectory("nsail-install");

        try
        {
            var ring = install.CreateSubdirectory("keyring");
            var certificate = Path.Combine(install.FullName, "keyring.pfx");

            WriteCertificate(certificate);

            Protector(ring, certificate).Protect("storage credential");

            await using var archive = new MemoryStream();

            await InstallArchive.Create(Descriptor(ring) with { KeyRingCertificatePath = certificate }, archive);

            var keys = ring.GetFiles("*.xml").Select(key => key.Name).Order().ToArray();

            await Sql(Install, "UPDATE notes SET body = 'changed'");

            var vault = Path.Combine(install.FullName, "vault");

            if (namesAFolder)
            {
                Directory.CreateDirectory(vault);
            }
            else
            {
                await File.WriteAllTextAsync(vault, "a file where the setting expects a folder");
            }

            var target = namesAFolder ? vault : Path.Combine(vault, "keyring.pfx");

            archive.Position = 0;

            var refusal = await Assert.ThrowsAsync<BackupFailure>(() => InstallArchive.Restore(Descriptor(ring) with { KeyRingCertificatePath = target }, archive));

            Assert.Contains(KeyRing.CertificateKey, refusal.Message, StringComparison.Ordinal);
            Assert.Equal("changed", await Scalar("SELECT body FROM notes WHERE id = 1"));
            Assert.Equal(keys, ring.GetFileSystemInfos().Select(entry => entry.Name).Order().ToArray());
        }
        finally
        {
            install.Delete(recursive: true);
        }
    }

    static void WriteCertificate(string path)
    {
        using var key = RSA.Create(2048);

        var request = new CertificateRequest("CN=nsail-tests", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12));
    }

    // Wired as AddBaseWebApi wires it, on a service collection of its own.
    static IDataProtector Protector(DirectoryInfo ring, string certificatePath)
    {
        var certificate = KeyRing.LoadCertificate(certificatePath);

        var services = new ServiceCollection();

        services
            .AddDataProtection()
            .SetApplicationName("NSail.Tests")
            .PersistKeysToFileSystem(ring)
            .ProtectKeysWithCertificate(certificate)
            .UnprotectKeysWithAnyCertificate(certificate);

        return services.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>().CreateProtector("NSail.Tests.Secret");
    }

    InstallDescriptor Descriptor(DirectoryInfo ring)
    {
        return new InstallDescriptor
        {
            Product = "Test",
            ConnectionString = Install,
            KeyRingPath = ring.FullName,
            SchemaVersion = "x"
        };
    }

    static async Task WriteManifest(System.IO.Compression.ZipArchive zip)
    {
        var manifest = new BackupManifest
        {
            Product = "Test",
            Database = "test",
            PostgresVersion = "18",
            SchemaVersion = "x",
            TakenAtUtc = DateTime.UtcNow,
            HasKeyRing = true
        };

        await using var entry = zip.CreateEntry(BackupManifest.EntryName).Open();

        await System.Text.Json.JsonSerializer.SerializeAsync(entry, manifest);
    }

    static string BackupAuditRow(string archive)
    {
        return $"""
            create table if not exists {BackupAudit.TableName} (
                id uuid primary key, operation text not null, actor text not null,
                occurred_at timestamptz not null, product text not null, schema_version text not null,
                postgres_version text not null, archive text not null, archive_taken_at timestamptz not null);
            insert into {BackupAudit.TableName} values (gen_random_uuid(), 'backup', 'a', now(), 'p', 's', 'v', '{archive}', now())
            """;
    }

    static async Task Sql(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);

        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);

        await command.ExecuteNonQueryAsync();
    }

    async Task<string> Scalar(string sql)
    {
        await using var connection = new NpgsqlConnection(Install);

        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);

        return Convert.ToString(await command.ExecuteScalarAsync()) ?? "";
    }
}
