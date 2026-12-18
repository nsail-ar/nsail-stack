// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using NSail.Settings;

namespace NSail.Settings.Tests;

public sealed class UserScopedSettings
{
    public string? Value { get; set; }
}

[SystemSettings]
public sealed class SystemScopedSettings
{
    public string? Value { get; set; }
}

public sealed class SettingsManagerTests
{
    [Fact]
    public void Storage_keys_come_from_the_metadata_provider()
    {
        Assert.Equal("Settings.UserScopedSettings", new NSail.Metadata.MetadataProvider().KeyFor(typeof(UserScopedSettings)));
    }

    [Fact]
    public void IsSystem_reads_the_marker_attribute()
    {
        Assert.False(SettingsManager.IsSystem(typeof(UserScopedSettings)));
        Assert.True(SettingsManager.IsSystem(typeof(SystemScopedSettings)));
    }

    [Fact]
    public async Task A_read_with_no_row_answers_no_row_read()
    {
        var services = new ServiceCollection();

        services.AddSettings();

        using var provider = services.BuildServiceProvider();
        var settings = provider.GetRequiredService<SettingsManager>();

        var stored = await settings.Read<SystemScopedSettings>();
        StoredSettings<SystemScopedSettings> converted = new SystemScopedSettings();

        Assert.Equal(StoredSettings.NoRow, stored.Version);
        Assert.Equal(StoredSettings.NoRow, converted.Version);
        Assert.NotEqual(StoredSettings.Unconditional, StoredSettings.NoRow);
    }

    [Fact]
    public async Task A_host_with_no_store_ignores_every_save()
    {
        var services = new ServiceCollection();

        services.AddSettings();

        using var provider = services.BuildServiceProvider();
        var settings = provider.GetRequiredService<SettingsManager>();

        await settings.Save(new SystemScopedSettings { Value = "saved" }, StoredSettings.NoRow);

        Assert.Null((await settings.Read<SystemScopedSettings>()).Value.Value);
    }

    [Theory]
    [InlineData(StoredSettings.Unconditional, null, true)]
    [InlineData(StoredSettings.Unconditional, 7u, true)]
    [InlineData(StoredSettings.NoRow, null, true)]
    [InlineData(StoredSettings.NoRow, 7u, false)]
    [InlineData(7u, 7u, true)]
    [InlineData(7u, 8u, false)]
    [InlineData(7u, null, true)]
    public void A_save_is_admitted_by_the_version_it_carries(uint version, uint? stored, bool admitted)
    {
        Assert.Equal(admitted, StoredSettings.Admits(version, stored));
    }
}
