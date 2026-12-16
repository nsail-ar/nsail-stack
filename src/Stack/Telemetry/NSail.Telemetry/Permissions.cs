// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using NSail.SourceGeneration.Annotations;

namespace NSail.Telemetry;

internal static partial class Permissions
{
    [Generated(Policies.Handlers)]
    [Source(Assembly = "NSail.Telemetry.Sdk")]
    internal static partial void AddTelemetryPermissions(this IServiceCollection services);
}
