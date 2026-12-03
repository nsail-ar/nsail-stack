// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using NSail.Localization;

namespace NSail.Components;

/// <summary>The camera surface a field reads a code with (<c>NsTextField.Camera</c>,
/// <c>NsAutocomplete.Camera</c>): one surface, one set of strings, whichever field opens it. The
/// field draws the button and answers what this hands back.</summary>
public partial class NsCamera
{
    const string CameraKey = "Components.NsTextField.Camera";
    const string CameraCloseKey = "Components.NsTextField.CameraClose";
    const string CameraDeniedKey = "Components.NsTextField.CameraDenied";
    const string CameraMissingKey = "Components.NsTextField.CameraMissing";

    ElementReference _video;
    DotNetObjectReference<CameraReader>? _reader;
    bool _open;
    bool _started;
    bool _closed;
    readonly string _scanId = Guid.NewGuid().ToString("N");
    bool _disposed;

    [Inject]
    IJSRuntime JS { get; init; } = default!;

    [Inject]
    StringManager Strings { get; init; } = default!;

    [CascadingParameter]
    EscapeHolds? Holds { get; set; }

    /// <summary>The code the camera read; the camera has already closed.</summary>
    [Parameter]
    public EventCallback<string> OnRead { get; set; }

    /// <summary>The sentence a camera that could not open is said with, under the field.</summary>
    [Parameter]
    public EventCallback<string> OnFailed { get; set; }

    /// <summary>Every way out — a read, a close, a failure — once the render that removed the
    /// camera is done, so the field's hand on the cursor is the last.</summary>
    [Parameter]
    public EventCallback OnClosed { get; set; }

    /// <summary>The button's name, the camera's own string.</summary>
    public string Label => Strings.Translate(CameraKey);

    /// <summary>Whether this browser reads codes at all (its own <c>BarcodeDetector</c>).</summary>
    public async Task<bool> CanScanAsync()
    {
        try
        {
            return await JS.InvokeAsync<bool>("nsapp.canScan");
        }
        catch (Exception failure) when (failure is JSException or InvalidOperationException or ObjectDisposedException or TaskCanceledException)
        {
            return false;
        }
    }

    public void Open()
    {
        _open = true;
        _started = false;

        StateHasChanged();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (Holds is not null && !_disposed)
        {
            await Holds.Set(this, _open);
        }

        // After the render that took the camera away, so the vendor's focus trap has already
        // handed the cursor back to its opener and the field's hand is the last.
        if (_closed && !_open)
        {
            _closed = false;
            await OnClosed.InvokeAsync();
        }

        if (_open && !_started)
        {
            _started = true;
            await StartCamera();
        }
    }

    async Task StartCamera()
    {
        _reader ??= DotNetObjectReference.Create(new CameraReader(Read));

        string? failure;
        try
        {
            failure = await JS.InvokeAsync<string?>("nsapp.scanStart", _scanId, _video, _reader);
        }
        catch (Exception thrown) when (thrown is JSException or InvalidOperationException or ObjectDisposedException or TaskCanceledException)
        {
            failure = "Error";
        }

        if (failure is null || !_open)
        {
            return;
        }

        _open = false;
        _closed = true;
        await OnFailed.InvokeAsync(Strings.Translate(failure is "NotAllowedError" or "SecurityError" ? CameraDeniedKey : CameraMissingKey));
        StateHasChanged();
    }

    async Task CameraKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Escape")
        {
            await CloseCamera();
        }
    }

    async Task CloseCamera()
    {
        if (!_open)
        {
            return;
        }

        _open = false;
        await StopCamera();
        _closed = true;
        StateHasChanged();
    }

    async Task StopCamera()
    {
        try
        {
            await JS.InvokeVoidAsync("nsapp.scanStop", _scanId);
        }
        catch (Exception failure) when (failure is JSException or JSDisconnectedException or InvalidOperationException or ObjectDisposedException or TaskCanceledException)
        {
            // The circuit or the page is already gone, and the camera with it.
        }
    }

    Task Read(string code)
    {
        return InvokeAsync(() => Enter(code));
    }

    async Task Enter(string code)
    {
        if (!_open)
        {
            return;
        }

        _open = false;
        await StopCamera();
        await OnRead.InvokeAsync(code);
        _closed = true;
        StateHasChanged();
    }

    public void Dispose()
    {
        _disposed = true;

        if (_open)
        {
            _open = false;
            _ = StopCamera();
        }

        _ = Holds?.Set(this, false);
        _reader?.Dispose();
    }

    /// <summary>What the camera's script calls back with the code it read; a class of its own so
    /// the surface's public API carries no invokable.</summary>
    internal sealed class CameraReader(Func<string, Task> read)
    {
        [JSInvokable]
        public Task Read(string code)
        {
            return read(code);
        }
    }
}
