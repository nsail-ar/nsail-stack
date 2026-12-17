// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// The token a Packages worker prunes the organization's container packages with: one that may read and
// delete them, apart from the harness's own, which may do neither. None, the worker prunes nothing.
public sealed class ContainerPackagesOptions
{
    public string? Token { get; set; }
    public string? TokenFile { get; set; }

    public string? ResolveToken()
    {
        return !string.IsNullOrWhiteSpace(Token) ? Token.Trim()
            : !string.IsNullOrWhiteSpace(TokenFile) && File.Exists(TokenFile) && File.ReadAllText(TokenFile).Trim() is { Length: > 0 } read ? read : null;
    }
}
