// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Tests;

// A fact that runs only on one platform and reports itself skipped elsewhere, never green. "unix" is
// every platform but Windows.
public sealed class FactOnAttribute : FactAttribute
{
    public FactOnAttribute(string platform)
    {
        Skip = Platform.Skip(platform);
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

// A fact about the node PlaywrightNode lends, skipped on a machine whose PATH has none it would lend.
public sealed class FactWithNodeAttribute : FactAttribute
{
    public FactWithNodeAttribute()
    {
        var probe = new Dictionary<string, string> { ["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "" };
        NSail.Harness.Lanes.PlaywrightNode.Lend(probe).GetAwaiter().GetResult();
        Skip = probe.ContainsKey(NSail.Harness.Lanes.PlaywrightNode.Variable) ? null : $"needs a node of at least {NSail.Harness.Lanes.PlaywrightNode.Oldest} on the PATH";
    }
}

static class Platform
{
    public static string? Skip(string platform)
    {
        var here = platform == "unix" ? !OperatingSystem.IsWindows() : OperatingSystem.IsOSPlatform(platform);
        return here ? null : $"runs on {platform} only";
    }
}
