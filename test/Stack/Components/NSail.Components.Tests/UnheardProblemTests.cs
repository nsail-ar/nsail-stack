// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Context;
using NSail.Metadata;
using NSail.Problems;

namespace NSail.Components.Tests;

/// <summary>A problem nobody listens to still reaches the person: the form holding the act draws
/// it, or the error toast says it. Driven through the real dialog host and the real snackbar,
/// because a stand-in for either would hide the surface with no page this is about.</summary>
public sealed class UnheardProblemTests : BunitContext, IAsyncLifetime
{
    const string Reason = "El importe supera el saldo.";

    public UnheardProblemTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Problems.Unknown"] = "Algo salió mal",
        })]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton<Mediator>(new CapturingMediator());
        Services.AddSingleton<MessageContextAccessor>();
        Services.AddSingleton(new RouteTable(typeof(UnheardProblemTests).Assembly, []));
        AddAuthorization().SetAuthorized("probe");
    }

    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    [Fact]
    public async Task ARefusedActInADialogWithNoPage_ShowsItsReasonAsTheErrorToast()
    {
        var host = Open<DialogActProbeBody>(Refuse);

        await Press(host, ".probe-act");

        AssertToast(Reason);
        Assert.Single(host.FindAll(".dialog-act-body"));
    }

    [Fact]
    public async Task AnActThatFailsUnforeseenInADialogWithNoPage_SaysSomethingWentWrong()
    {
        var host = Open<DialogActProbeBody>(_ => throw new InvalidOperationException("boom"));

        await Press(host, ".probe-act");

        AssertToast("Algo salió mal");
    }

    [Fact]
    public async Task AComponentThatAnswersItsOwnProblem_IsTheOnlyOneThatSaysIt()
    {
        var answered = new List<string>();
        var host = Open<DialogActProbeBody>(Refuse, EventCallback.Factory.Create<ProblemEventArgs>(this, args =>
        {
            answered.Add(args.Problem.Issues.Single().Message);
            args.Handled = true;
        }));

        await Press(host, ".probe-act");

        Assert.Equal([Reason], answered);
        Assert.Empty(Toasts);
    }

    [Fact]
    public async Task APageInADialog_SaysItsProblemOnce()
    {
        var host = Open<DialogPageProbeBody>(Refuse);

        await Press(host, ".probe-act");

        AssertToast(Reason);
    }

    /// <summary>The act and the submit of a form in a dialog with no page are refused in the same
    /// places: under the field the reason names, or at the form's foot.</summary>
    [Theory]
    [InlineData(".probe-act", true)]
    [InlineData(".probe-act", false)]
    [InlineData(".probe-submit", true)]
    [InlineData(".probe-submit", false)]
    public async Task AFormInADialogWithNoPage_DrawsTheRefusal_AndNoToastRepeatsIt(string pressed, bool anchored)
    {
        var host = Open<DialogFormActProbeBody>(_ => throw Refusal(anchored ? nameof(FormProblemModel.Name) : null));

        await Press(host, pressed);

        host.WaitForAssertion(() =>
        {
            var field = host.FindComponent<MudTextField<string>>().Instance;
            var feet = host.FindAll(".ns-form-problem");

            Assert.Equal(anchored ? Reason : null, field.Error ? field.ErrorText : null);
            Assert.Equal(anchored ? [] : [Reason], feet.Select(foot => foot.TextContent.Trim()));
        });
        Assert.Empty(Toasts);
    }

    /// <summary>The dialog is gone and the form in it with it, so nothing on screen can carry the
    /// refusal of an act that ran to its end — and the person asked for it.</summary>
    [Theory]
    [InlineData(typeof(DialogActProbeBody), ".probe-act")]
    [InlineData(typeof(DialogPageProbeBody), ".probe-act")]
    [InlineData(typeof(DialogFormActProbeBody), ".probe-act")]
    [InlineData(typeof(DialogFormActProbeBody), ".probe-submit")]
    public async Task ARefusalThatArrivesAfterItsDialogClosed_StillShows(Type body, string pressed)
    {
        var answer = new TaskCompletionSource();
        var host = Open(body, _ => answer.Task);

        var press = Press(host, pressed);

        await Close(host);
        Assert.Empty(Toasts);

        await host.InvokeAsync(() => answer.SetException(Refusal()));
        await press;

        AssertToast(Reason);
    }

    [Theory]
    [InlineData(typeof(DialogActProbeBody))]
    [InlineData(typeof(DialogFormActProbeBody))]
    public async Task AnActCancelledBecauseItsDialogClosed_SaysNothing(Type body)
    {
        var host = Open(body, token =>
        {
            var answer = new TaskCompletionSource();
            token.Register(() => answer.TrySetCanceled(token));

            return answer.Task;
        });

        var press = Press(host, ".probe-act");

        await Close(host);
        await press;

        Assert.Empty(Toasts);
    }

    [Fact]
    public async Task AProblemOnTheRootSurface_ShowsAsTheToast()
    {
        await Services.GetRequiredService<RootSurface>().Surface.Report(new ProblemEventArgs(Refusal().ToProblem()));

        AssertToast(Reason);
    }

    [Fact]
    public async Task AMenuRowRefusedAfterItsMenuClosed_ShowsAsTheToast()
    {
        var answer = new TaskCompletionSource();
        var cut = Render<MenuHost>(parameters => parameters
            .Add(host => host.Extra, new ActionItem { Name = "PayLate", OnClick = () => answer.Task }));

        await cut.Find(".mud-menu button").ClickAsync(new MouseEventArgs());

        var choice = cut.FindAll(".mud-menu-item")
            .Single(item => item.TextContent.Contains("PayLate", StringComparison.Ordinal))
            .ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ns-menu-popover.mud-popover-open")));

        await cut.InvokeAsync(() => answer.SetException(Refusal()));
        await choice;

        AssertToast(Reason);
    }

    [Fact]
    public async Task AComponentOnNoSurface_ShowsItsRefusalAsTheToast()
    {
        var cut = Render<DialogActProbeBody>(parameters => parameters.Add(body => body.Act, Refuse));

        Assert.Null(cut.Instance.Surface);

        await cut.Find(".probe-act").ClickAsync(new MouseEventArgs());

        AssertToast(Reason);
    }

    [Fact]
    public async Task AnAsyncFieldOnNoSurface_ShowsItsRefusalAsTheToast()
    {
        var cut = Render<MudPopoverProvider>();
        var field = Render<NsAutocomplete<string, string>>();

        Assert.Null(field.Instance.Surface);

        await cut.InvokeAsync(() => field.Instance.Report(new ProblemEventArgs(Refusal().ToProblem())));

        AssertToast(Reason);
    }

    /// <summary>A root surface built by hand has no toast to fall to, and a report on it ends
    /// quietly.</summary>
    [Fact]
    public async Task ARootSurfaceBuiltByHand_StillTakesAReport()
    {
        var args = new ProblemEventArgs(Refusal().ToProblem());
        var root = new RootSurface(
            Services.GetRequiredService<NavigationManager>(),
            Services.GetRequiredService<RouteTable>(),
            Services.GetRequiredService<IJSRuntime>(),
            new SurfaceHistory());

        await root.Surface.Report(args);

        Assert.False(args.Handled);
        Assert.Empty(Toasts);
    }

    /// <summary>A session that ended with the act in flight: the scope the toast comes from is
    /// disposed, and the late refusal throws at nobody.</summary>
    [Fact]
    public async Task ARefusalAfterTheSessionEnded_EndsQuietly()
    {
        var args = new ProblemEventArgs(Refusal().ToProblem());
        var provider = new ServiceCollection().BuildServiceProvider();
        var session = provider.CreateAsyncScope();
        var root = new RootSurface(
            Services.GetRequiredService<NavigationManager>(),
            Services.GetRequiredService<RouteTable>(),
            Services.GetRequiredService<IJSRuntime>(),
            new SurfaceHistory(),
            session.ServiceProvider);

        await session.DisposeAsync();
        await root.Surface.Report(args);

        Assert.False(args.Handled);
    }

    IEnumerable<Snackbar> Toasts => Services.GetRequiredService<ISnackbar>().ShownSnackbars;

    void AssertToast(string words)
    {
        var toast = Assert.Single(Toasts);

        Assert.Equal(words, toast.Message);
        Assert.Equal(Severity.Error, toast.Severity);
    }

    static Task Refuse(CancellationToken cancellationToken)
    {
        throw Refusal();
    }

    static BusinessException Refusal(string? source = null)
    {
        return new BusinessException(new Problem(
            code: "RuleViolation",
            title: "The operation could not be completed",
            issues: [new Issue("AmountOverBalance", Reason, source)],
            status: 422));
    }

    IRenderedComponent<DialogHostFixture> Open<TBody>(Func<CancellationToken, Task> act, EventCallback<ProblemEventArgs> answers = default)
        where TBody : IComponent
    {
        var host = Render<DialogHostFixture>();
        var dialogs = Services.GetRequiredService<DialogManager>();
        var parameters = new Dictionary<string, object?> { [nameof(DialogActProbeBody.Act)] = act };

        if (answers.HasDelegate)
        {
            parameters[nameof(NsComponent.OnProblem)] = answers;
        }

        // Open completes when the dialog CLOSES, so awaiting it here would hang the test.
        _ = host.InvokeAsync(() => dialogs.Open<TBody>("Dialog title", parameters));

        host.WaitForElement(".dialog-act-body");

        return host;
    }

    IRenderedComponent<DialogHostFixture> Open(Type body, Func<CancellationToken, Task> act)
    {
        return body == typeof(DialogActProbeBody) ? Open<DialogActProbeBody>(act)
            : body == typeof(DialogPageProbeBody) ? Open<DialogPageProbeBody>(act)
            : Open<DialogFormActProbeBody>(act);
    }

    static Task Press(IRenderedComponent<DialogHostFixture> host, string button)
    {
        return host.Find(button).ClickAsync(new MouseEventArgs());
    }

    // Through the surface and not the X, which a form refuses for the length of its save.
    static async Task Close(IRenderedComponent<DialogHostFixture> host)
    {
        var surface = ((NsComponent)host.FindComponent<DynamicComponent>().Instance.Instance!).Surface!;

        await host.InvokeAsync(surface.Close);

        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".dialog-act-body")));
    }
}
