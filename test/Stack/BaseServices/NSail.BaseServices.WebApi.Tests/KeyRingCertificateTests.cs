// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSail.Backup;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>The key ring is encrypted at rest with the certificate the configuration names, so
/// its files copied to a host that holds another certificate, or none, open nothing. Each host
/// reads its own copy of the files, the way a ring copied to another environment is read.</summary>
public sealed class KeyRingCertificateTests : IDisposable
{
    const string Purpose = "NSail.Tests.Ticket";

    readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("nsail-keyring-certificate");

    public void Dispose()
    {
        _workspace.Delete(recursive: true);
    }

    [Fact]
    public async Task What_a_host_seals_opens_only_where_its_certificate_is()
    {
        var a = Certificate("a");
        var b = Certificate("b");

        var sealer = Root("sealer");

        var ticket = await Seal(sealer, a, "ticket");

        Assert.All(KeyRing.Home(sealer).GetFiles("*.xml"), key => Assert.Contains("<encryptedSecret", File.ReadAllText(key.FullName), StringComparison.Ordinal));

        Assert.Equal("ticket", await Open(CopyOf(sealer, "same"), a, ticket));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => Open(CopyOf(sealer, "other"), b, ticket));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => Open(CopyOf(sealer, "none"), null, ticket));
    }

    [Fact]
    public async Task A_key_written_before_the_certificate_keeps_opening_what_it_sealed()
    {
        var root = Root("before");

        var ticket = await Seal(root, null, "ticket");

        Assert.All(KeyRing.Home(root).GetFiles("*.xml"), key => Assert.DoesNotContain("<encryptedSecret", File.ReadAllText(key.FullName), StringComparison.Ordinal));

        Assert.Equal("ticket", await Open(root, Certificate("a"), ticket));
    }

    [Fact]
    public async Task Outside_Development_a_host_naming_no_certificate_refuses_to_start()
    {
        await using var app = Host(Root("production"), null, Environments.Production);

        var refusal = Assert.Throws<InvalidOperationException>(app.UseBaseWebApi);

        Assert.Contains(KeyRing.CertificateKey, refusal.Message, StringComparison.Ordinal);
    }

    // The restore verb runs between Build and UseBaseWebApi on a machine whose certificate is
    // still inside the archive, so the host builds and writes no key until the file is there.
    [Fact]
    public async Task A_host_naming_a_certificate_not_yet_on_disk_builds_writes_no_key_and_refuses_to_start()
    {
        var root = Root("restoring");
        var absent = Path.Combine(_workspace.FullName, "vault", "keyring.pfx");

        await using var app = Host(root, absent, Environments.Production);

        var protector = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose);

        var unwritten = Assert.Throws<CryptographicException>(() => protector.Protect("ticket"));
        var refusal = Assert.Throws<InvalidOperationException>(app.UseBaseWebApi);

        Assert.Contains(KeyRing.CertificateKey, unwritten.InnerException?.Message, StringComparison.Ordinal);
        Assert.Contains(absent, refusal.Message, StringComparison.Ordinal);
        Assert.Empty(KeyRing.Home(root).Exists ? KeyRing.Home(root).GetFiles("*.xml") : []);
    }

    [Fact]
    public async Task Outside_Development_a_host_naming_its_certificate_starts()
    {
        await using var app = Host(Root("production"), Certificate("a"), Environments.Production);

        app.UseBaseWebApi();
    }

    [Fact]
    public async Task Development_starts_with_no_certificate()
    {
        await using var app = Host(Root("development"), null, Environments.Development);

        app.UseBaseWebApi();
    }

    string Root(string name)
    {
        return _workspace.CreateSubdirectory(name).FullName;
    }

    string Certificate(string name)
    {
        var path = Path.Combine(_workspace.FullName, name + ".pfx");

        if (!File.Exists(path))
        {
            KeyRingCertificates.Write(path, name);
        }

        return path;
    }

    string CopyOf(string root, string name)
    {
        var copy = Root(name);
        var ring = Directory.CreateDirectory(KeyRing.Home(copy).FullName);

        foreach (var key in KeyRing.Home(root).GetFiles("*.xml"))
        {
            key.CopyTo(Path.Combine(ring.FullName, key.Name));
        }

        return copy;
    }

    static async Task<string> Seal(string root, string? certificate, string payload)
    {
        await using var app = Host(root, certificate, Environments.Development);

        return app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose).Protect(payload);
    }

    static async Task<string> Open(string root, string? certificate, string sealedPayload)
    {
        await using var app = Host(root, certificate, Environments.Development);

        return app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose).Unprotect(sealedPayload);
    }

    static WebApplication Host(string root, string? certificate, string environment)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment,
            ContentRootPath = root
        });

        builder.WebHost.UseTestServer();
        builder.Configuration["Security:TrustedProxies:0"] = "10.0.0.1";

        if (certificate is not null)
        {
            builder.Configuration[KeyRing.CertificateKey] = certificate;
        }

        builder.AddBaseWebApi();
        builder.Services.AddAuthentication();

        return builder.Build();
    }
}
