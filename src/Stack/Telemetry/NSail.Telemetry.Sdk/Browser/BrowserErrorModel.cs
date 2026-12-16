// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;

namespace NSail.Telemetry.Browser;

/// <summary>One error as the browser saw it, reduced to what source code wrote: where it was
/// caught, the logger's category, the exception's type and its frames. The exception's message
/// is never sent — it is free to quote what the person typed.</summary>
public class BrowserErrorModel
{
    public BrowserErrorSource Source { get; set; }

    [MaxLength(200)]
    [RegularExpression(@"^[A-Za-z0-9_.`+<>\-]*$")]
    public string Category { get; set; } = string.Empty;

    [MaxLength(200)]
    [RegularExpression(@"^[A-Za-z0-9_.`+<>\-]*$")]
    public string Type { get; set; } = string.Empty;

    [MaxLength(4000)]
    public string Stack { get; set; } = string.Empty;
}
