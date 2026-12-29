// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;

namespace NSail.Harness;

// The version a machine runs, as its status, its report and its gate's verdicts name it.
static class HarnessVersion
{
    public static string? Current { get; } = Of(typeof(HarnessVersion).Assembly);

    public static string? Of(Assembly assembly)
    {
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    }
}
