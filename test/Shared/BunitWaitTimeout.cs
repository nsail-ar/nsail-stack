// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Runtime.CompilerServices;
using Bunit;

namespace NSail.Testing;

// The one leash every bUnit wait holds, so no wait site passes its own: bUnit takes a site's
// timeout over this default, and a site's short one undercuts the CI ceiling it was raised for.
// bUnit's one-second default assumes idle iron; the CI runners share their machine with sibling
// jobs, and a wait that loses the scheduling race fails a correct test. The leash is only how
// long a WRONG assertion holds the run — a passing wait returns the moment its condition does —
// so patience costs a green run nothing. Locally it is the longest any wait has needed, short
// enough that a hung wait still surfaces at a developer's desk.
internal static class BunitWaitTimeout
{
    [ModuleInitializer]
    internal static void Widen()
    {
        BunitContext.DefaultWaitTimeout = Environment.GetEnvironmentVariable("CI") == "true"
            ? TimeSpan.FromSeconds(30)
            : TimeSpan.FromSeconds(10);
    }
}
