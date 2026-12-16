// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using NSail.SourceGeneration.Annotations;

namespace NSail.Telemetry;

internal static partial class Endpoints
{
    [Generated(Http.Endpoints)]
    internal static partial void AddTelemetryEndpoints(this IServiceCollection services);
}
