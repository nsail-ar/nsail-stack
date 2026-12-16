// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Runtime.CompilerServices;

namespace NSail.Testing;

// A desk set to `es` or to UTC would change what a test proves: a decimal formats with a comma,
// a local day ends at another hour. The suites run in the invariant culture and in Buenos
// Aires, whatever the box says; a test that needs another says so itself. The zone is set
// before anything reads TimeZoneInfo.Local, which caches the first answer (POSIX hosts honour
// TZ; Windows ignores it, so a test there names its zone).
internal static class InvariantCulture
{
    internal const string Zone = "America/Argentina/Buenos_Aires";

    [ModuleInitializer]
    internal static void Pin()
    {
        Environment.SetEnvironmentVariable("TZ", Zone);
        TimeZoneInfo.ClearCachedData();

        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
    }
}

// Linked into every test assembly with the initializer, so a pin the host read past, or a
// project that set another zone, turns red in the assembly it happened in.
public class PinnedCultureAndZoneTests
{
    [Fact]
    public void TheCultureIsInvariant()
    {
        Assert.Equal(CultureInfo.InvariantCulture, CultureInfo.DefaultThreadCurrentCulture);
        Assert.Equal(CultureInfo.InvariantCulture, CultureInfo.DefaultThreadCurrentUICulture);
        Assert.Equal(CultureInfo.InvariantCulture, CultureInfo.CurrentCulture);
    }

    [Fact]
    public void TheZoneIsBuenosAires()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(InvariantCulture.Zone, TimeZoneInfo.Local.Id);
    }
}
