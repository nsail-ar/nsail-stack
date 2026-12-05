// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;

namespace NSail.Components.Tests.Fixtures;

/// <summary>The JS calls a component made, copied on its dispatcher: a render landing off the
/// test's thread records its own calls into the same list, and an enumeration it outruns throws
/// "Collection was modified".</summary>
static class DispatcherCalls
{
    public static Task<JSRuntimeInvocation[]> CallsAsync<TComponent>(this IRenderedComponent<TComponent> cut, BunitJSInterop js)
        where TComponent : IComponent
    {
        return cut.InvokeAsync(() => js.Invocations.ToArray());
    }
}
