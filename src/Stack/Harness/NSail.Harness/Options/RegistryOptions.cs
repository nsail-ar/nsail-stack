// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// The registry a cut pushes its images to. The token stays in its file: a cut reads it when it logs
// in and hands it to that one process on its standard input, so it is no variable of any lane.
public sealed class RegistryOptions
{
    public string? Host { get; set; }
    public string? User { get; set; }

    // A file holding the token that may push.
    public string? TokenFile { get; set; }
}
