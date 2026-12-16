// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Telemetry.Browser;

/// <summary>Where in the browser the error was caught. An enum so it travels through the log
/// scrubber, which keeps no free text.</summary>
public enum BrowserErrorSource
{
    /// <summary>An <c>ILogger</c> call at Error or above.</summary>
    Log = 0,

    /// <summary>An error boundary caught a render, lifecycle or event-handler exception.</summary>
    Boundary = 1,

    /// <summary>The page's <c>error</c> event: a script that threw outside any promise.</summary>
    Window = 2,

    /// <summary>The page's <c>unhandledrejection</c> event.</summary>
    Promise = 3,
}
