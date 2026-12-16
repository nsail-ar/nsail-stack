// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;
using NSail.Messaging;
using NSail.Messaging.Runtime.Validation;

namespace NSail.Telemetry.Browser;

// A public door by necessity: the error splash and a failed sign-in page both happen before a
// session exists. The ceiling is per caller; the handler adds one per session.
[Throttled(60)]
[Http(Post, "api/telemetry/browser-errors")]
public class ReportBrowserErrors : IMessage
{
    /// <summary>The browser's own id for this page load, minted client-side: it groups one
    /// person's errors and is never an identity.</summary>
    public Guid Session { get; set; }

    [MaxLength(200)]
    public string Page { get; set; } = string.Empty;

    [Validated]
    [MaxLength(20)]
    public List<BrowserErrorModel> Errors { get; set; } = [];
}
