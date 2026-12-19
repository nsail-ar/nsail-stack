// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using NSail.Components.Tests.Fixtures;
using Xunit;

namespace NSail.Components.Tests;

// What a Runner owes an act that outlived the component it belonged to. The ordering is not
// exotic: a send refused by the credential wall tears the page out from under its own submit
// (the auth state goes anonymous and the route view drops the subtree), and the submit's
// continuation then asks for one more run — NsForm's post-save refetch. Driven at the seam
// because no bUnit render can hold a handler open across its own component's disposal.
public sealed class RunnerAfterDisposeTests
{
    [Fact]
    public async Task A_run_asked_for_after_the_component_ended_does_nothing()
    {
        var runner = new Runner(new Host());
        var ran = false;

        runner.Dispose();

        await runner.Run(() =>
        {
            ran = true;

            return Task.CompletedTask;
        });

        Assert.False(ran);
    }

    // The submit's own shape, and the one that broke: the handler is in flight when the component
    // ends, and what runs AFTER the handler — outside the first run, not inside it, so no catch of
    // the Runner's own covers it — asks the same Runner for one more act.
    [Fact]
    public async Task An_act_that_outlived_its_component_finishes_without_throwing_at_its_caller()
    {
        var runner = new Runner(new Host());
        var answered = new TaskCompletionSource();
        var refetched = false;

        var submit = Submit();

        runner.Dispose();

        answered.SetResult();

        await submit;

        Assert.False(refetched);

        async Task Submit()
        {
            await runner.Run(() => answered.Task);

            await runner.Run(() =>
            {
                refetched = true;

                return Task.CompletedTask;
            });
        }
    }

    // A run starts with synchronous callbacks into its component — IsRunningChanged, the host's
    // StateChanged, the surface's first unit of work — and any of them can end the component
    // before the act is called.
    [Theory]
    [InlineData(Window.IsRunningChanged)]
    [InlineData(Window.HostStateChanged)]
    [InlineData(Window.SurfaceEnter)]
    public async Task A_component_that_ends_while_its_run_starts_ends_the_run_quietly(Window window)
    {
        var surface = Surface();
        var host = new Host(surface);
        var log = new RunnerLog();
        var runner = new Runner(host, log);
        var ran = false;

        switch (window)
        {
            case Window.IsRunningChanged:
                runner.IsRunningChanged += _ => runner.Dispose();
                break;
            case Window.HostStateChanged:
                host.Changed = runner.Dispose;
                break;
            case Window.SurfaceEnter:
                surface.StateChanged += runner.Dispose;
                break;
        }

        await runner.Run(_ =>
        {
            ran = true;

            return Task.CompletedTask;
        });

        Assert.False(ran);
        Assert.Empty(log.Entries);
        Assert.Empty(host.Reports);
        Assert.False(surface.HasWork);
    }

    public enum Window
    {
        IsRunningChanged,
        HostStateChanged,
        SurfaceEnter,
    }

    static SurfaceContext Surface()
    {
        var routes = new RouteTable(typeof(RunnerAfterDisposeTests).Assembly, []);

        return new SurfaceContext(null, new Navigation(), routes, new Js(), new SurfaceHistory());
    }

    sealed class Host : IRunHost
    {
        readonly SurfaceContext? _surface;

        public Host(SurfaceContext? surface = null)
        {
            _surface = surface;
        }

        public List<ProblemEventArgs> Reports { get; } = [];

        public Action? Changed { get; set; }

        public SurfaceContext? Surface
        {
            get { return _surface; }
        }

        public object Source
        {
            get { return this; }
        }

        public Task Report(ProblemEventArgs args)
        {
            Reports.Add(args);

            return Task.CompletedTask;
        }

        public void StateChanged()
        {
            Changed?.Invoke();
        }
    }

    sealed class Navigation : NavigationManager
    {
        public Navigation()
        {
            Initialize("https://app.test/", "https://app.test/");
        }
    }

    sealed class Js : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            return default;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            return default;
        }
    }
}
