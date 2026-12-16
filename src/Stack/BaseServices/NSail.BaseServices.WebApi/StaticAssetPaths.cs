// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.BaseServices.WebApi;

/// <summary>The paths whose files belong to no tenant: the framework's own files and the
/// libraries' static content. Under a tenant-resolving mode they skip tenancy and
/// authentication, because there is no tenant to resolve and no row to protect.</summary>
static class StaticAssetPaths
{
    public static bool Is(PathString path)
    {
        return path.StartsWithSegments("/_framework") || path.StartsWithSegments("/_content");
    }
}
