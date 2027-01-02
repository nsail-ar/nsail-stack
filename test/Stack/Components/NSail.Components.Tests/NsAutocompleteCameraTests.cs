// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>nsail#5052: a lookup that asks for the camera carries the text field's camera — the
/// same named button, surface and strings (NsTextFieldCameraTests) — and a code it reads is
/// answered as a reader's code and Enter: one answer taken, several left in the open list, none
/// said. The end's passive mark stays beside the button.</summary>
public sealed class NsAutocompleteCameraTests : BunitContext, IAsyncLifetime
{
    const string Button = ".mud-input-adornment button";

    static readonly SelectRef Frame = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "7798123456789 Armazón Ray-Ban");
    static readonly SelectRef Black = new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "Armazón Vulk negro");
    static readonly SelectRef Tan = new(Guid.Parse("44444444-4444-4444-4444-444444444444"), "Armazón Vulk tostado");

    readonly List<Guid> _values = [];
    readonly List<SelectRef> _picked = [];

    public NsAutocompleteCameraTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddStringsFromAssembly(typeof(NsAutocomplete<,>).Assembly);
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton(new RouteTable(typeof(NsAutocompleteCameraTests).Assembly, []));
        Services.AddScoped<RootSurface>();
        Services.AddScoped<SurfaceHistory>();
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<string?>("nsapp.scanStart", _ => true).SetResult(null);
    }

    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    IRenderedComponent<SearchLookupHost> Mount(bool camera = true, string language = "es", bool noValue = false)
    {
        Services.GetRequiredService<LanguageProvider>().Current = language;
        JSInterop.Setup<bool>("nsapp.canScan").SetResult(true);

        return Render<SearchLookupHost>(p =>
        {
            p.Add(x => x.Rows, [Frame, Black, Tan])
                .Add(x => x.Lazy, true)
                .Add(x => x.Camera, camera)
                .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value => _values.Add(value)));

            if (noValue)
            {
                p.Add(x => x.OnPick, EventCallback.Factory.Create<SelectRef>(this, item => _picked.Add(item)));
            }
        });
    }

    async Task Read(IRenderedComponent<SearchLookupHost> cut, string code)
    {
        await cut.InvokeAsync(() => cut.Find(Button).ClickAsync(new MouseEventArgs()));
        Assert.Single(cut.FindAll(".ns-camera video"));

        var call = (await cut.CallsAsync(JSInterop)).Last(invocation => invocation.Identifier == "nsapp.scanStart");
        var reader = Assert.IsType<DotNetObjectReference<NsCamera.CameraReader>>(call.Arguments[2]).Value;

        await cut.InvokeAsync(() => reader.Read(code));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ns-camera")));
    }

    [Theory]
    [InlineData("es", "Leer con la cámara")]
    [InlineData("en", "Scan with the camera")]
    public void ALookupThatAsksDrawsTheNamedCameraButtonBesideItsGlyph(string language, string name)
    {
        var cut = Mount(language: language);

        Assert.Equal(name, Assert.Single(cut.FindAll(Button)).GetAttribute("aria-label"));
        Assert.Contains("ns-lookup-lazy", cut.Find(".ns-lookup-keys").ClassList);
        Assert.NotNull(cut.Find(".ns-camera-field .mud-input-adornment-icon-button[aria-label]"));
    }

    [Fact]
    public async Task ALookupThatDoesNotAskDrawsNoCamera()
    {
        var cut = Mount(camera: false);

        Assert.Empty(cut.FindAll(Button));
        Assert.Contains("ns-lookup-lazy", cut.Find(".ns-lookup-keys").ClassList);
        Assert.DoesNotContain(await cut.CallsAsync(JSInterop), invocation => invocation.Identifier == "nsapp.canScan");
    }

    [Fact]
    public async Task ACodeWithOneAnswerIsTaken()
    {
        var cut = Mount();

        await Read(cut, "7798123456789");

        cut.WaitForAssertion(() => Assert.Equal([Frame.Id], _values));
        Assert.Contains(await cut.CallsAsync(JSInterop), invocation => invocation.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ACodeWithSeveralAnswersLeavesThemInTheOpenList()
    {
        var cut = Mount();

        await Read(cut, "Vulk");

        cut.WaitForAssertion(
            () => Assert.Equal([Black.DisplayName, Tan.DisplayName], cut.FindAll(".mud-list-item").Select(item => item.TextContent.Trim())));
        Assert.Empty(_values);
    }

    [Fact]
    public async Task ACodeWithNoAnswerSaysSo()
    {
        var cut = Mount();

        await Read(cut, "7799000004787");

        cut.WaitForAssertion(
            () => Assert.Equal("Ningún resultado para «7799000004787».", cut.Find(".ns-lookup-none").TextContent.Trim()));
        Assert.Empty(_values);
    }

    [Fact]
    public async Task InTheNoValueModeACodeReadIsHandedOverAndTheBoxEmpties()
    {
        var cut = Mount(noValue: true);

        await Read(cut, "7798123456789");

        cut.WaitForAssertion(() => Assert.Equal([Frame], _picked));
        cut.WaitForAssertion(() => Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty));
        Assert.Empty(_values);
    }

    // The spent text is cut only off what the box reports; a read code never came from the box,
    // so one that starts with the last pick's code is answered whole.
    [Fact]
    public async Task InTheNoValueModeACodeReadAfterAPickIsAnsweredWhole()
    {
        var cut = Mount(noValue: true);

        await Read(cut, "7798123456789");

        cut.WaitForAssertion(() => Assert.Equal([Frame], _picked));
        cut.WaitForAssertion(() => Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty));

        await Read(cut, "77981234567890");

        cut.WaitForAssertion(
            () => Assert.Equal("Ningún resultado para «77981234567890».", cut.Find(".ns-lookup-none").TextContent.Trim()));
        Assert.Equal([Frame], _picked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACodeReadThatNothingAnsweredIsReplacedByTheNextScan(bool noValue)
    {
        var cut = Mount(noValue: noValue);

        await Read(cut, "2990000501011");

        cut.WaitForAssertion(() => Assert.Equal("2990000501011", cut.Find("input").GetAttribute("value")));

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        _ = cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "29900005010117798123456789" }));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        cut.WaitForAssertion(() => Assert.Equal([Frame.Id], noValue ? _picked.Select(item => item.Id) : _values));
        Assert.DoesNotContain("29900005010117798123456789", cut.Instance.Asked);
    }
}
