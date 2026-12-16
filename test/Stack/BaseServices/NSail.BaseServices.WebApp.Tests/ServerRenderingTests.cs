// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using NSail.Components;

namespace NSail.BaseServices.WebApp.Tests;

/// <summary><c>/_blazor</c> is mapped only where an app can open a circuit, and whether it can is
/// read off its assemblies: a render mode nobody names cannot be rendered.</summary>
public sealed class ServerRenderingTests
{
    // The libraries every app composes name WebAssembly alone, so an app that adds nothing of
    // its own maps no circuit.
    [Fact]
    public void An_app_of_the_Stack_libraries_alone_serves_no_circuit()
    {
        Assert.False(ServerRendering.Used([typeof(NsRouter).Assembly, typeof(NSail.BaseServices.WebApp.Setup).Assembly]));
    }

    [Fact]
    public void An_assembly_that_names_the_server_mode_serves_one()
    {
        Assert.True(ServerRendering.Names(typeof(ServerRenderedPage).Assembly));
        Assert.True(ServerRendering.Used([typeof(ServerRenderedPage).Assembly]));
    }
}

public sealed class ServerRenderedPage : ComponentBase
{
    public static IComponentRenderMode Mode => RenderMode.InteractiveServer;
}
