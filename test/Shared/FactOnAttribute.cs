// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Xunit;

namespace NSail.Testing;

// A fact that runs only on one platform and reports itself skipped elsewhere, never green. "unix" is
// every platform but Windows.
public sealed class FactOnAttribute : FactAttribute
{
    public FactOnAttribute(string platform, bool skipAsRoot = false)
    {
        Skip = Platform.Skip(platform, skipAsRoot);
    }
}

// The theory form of FactOn.
public sealed class TheoryOnAttribute : TheoryAttribute
{
    public TheoryOnAttribute(string platform)
    {
        Skip = Platform.Skip(platform);
    }
}

static class Platform
{
    public static string? Skip(string platform, bool skipAsRoot = false)
    {
        var here = platform == "unix" ? !OperatingSystem.IsWindows() : OperatingSystem.IsOSPlatform(platform);
        if (!here)
        {
            return $"runs on {platform} only";
        }

        return skipAsRoot && Environment.UserName == "root" ? "root reads past file modes" : null;
    }
}
