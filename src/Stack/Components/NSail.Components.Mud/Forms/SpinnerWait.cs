// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;

namespace NSail.Components;

// The one wait a field holds its spinner back by (NsAutocomplete, NsTextField.Reading): a read
// that ends within Delay never flashes it. Watch runs on every render, the place a read going out
// or coming back is seen; the clock is the app's TimeProvider where one is registered, so a test
// that drives time drives this wait too.
sealed class SpinnerWait(IServiceProvider services, Func<bool> reading, Func<Task> render) : IDisposable
{
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(150);

    readonly TimeProvider _clock = services.GetService<TimeProvider>() ?? TimeProvider.System;

    CancellationTokenSource? _wait;

    // Set once a read has been out for Delay; dropped on the first render after it ends.
    public bool Due { get; private set; }

    public void Watch()
    {
        if (!reading())
        {
            Cancel();
            Due = false;

            return;
        }

        if (Due || _wait is not null)
        {
            return;
        }

        _wait = new CancellationTokenSource();
        _ = ShowLater(_wait.Token);
    }

    async Task ShowLater(CancellationToken token)
    {
        try
        {
            await Task.Delay(Delay, _clock, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _wait = null;

        if (reading())
        {
            Due = true;
            await render();
        }
    }

    void Cancel()
    {
        _wait?.Cancel();
        _wait = null;
    }

    public void Dispose()
    {
        Cancel();
    }
}
