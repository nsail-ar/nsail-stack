// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A text input inside a form with a submit button saves the whole document on Enter —
/// the browser's implicit submission — and that is the SAME keystroke a box with an
/// <c>OnCommit</c> answers: a counter passing ten boxes over a barcode reader closed the sale on
/// the first one. So a box that answers Enter itself stamps <c>data-ns-commits</c> on its input
/// and the keyboard layer takes the default away for it (ns.js, onDocumentKeyDown — the same
/// listener that answers an open combobox's Enter).
///
/// The mark is DERIVED and never a parameter: it is on wherever something actually hangs on the
/// commit, so a plain field in a one-field form still submits on Enter the way it always did.
/// <para>This is the markup half, the same split NsComboboxExpandedMarkTests keeps: the guard
/// cannot be proved at this layer — bUnit renders through AngleSharp, which performs no implicit
/// form submission — so what is pinned here is the attribute the keystroke-time read keys on, and
/// the submission itself is held where a browser runs a form with a committing box in it.</para>
/// </summary>
public sealed class NsFieldTakesEnterMarkTests : BunitContext, IAsyncLifetime
{
    public NsFieldTakesEnterMarkTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        JSInterop.Mode = JSRuntimeMode.Loose;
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
    public void ABoxWithSomethingHangingOnItsCommit_TakesTheEnter()
    {
        var cut = Render<NsTextField>(ps => ps
            .Add(p => p.Value, "7791234567890")
            .Add(p => p.OnCommit, EventCallback.Factory.Create<string?>(this, _ => { })));

        Assert.Equal("true", cut.Find("input").GetAttribute("data-ns-commits"));
    }

    /// <summary>A box that names its commit key draws it as a key mark while empty, aria-hidden and
    /// out of the placeholder; typed text takes the room back.</summary>
    [Fact]
    public void ABoxWithAKeyHint_DrawsTheKeyWhileEmpty()
    {
        var cut = Render<NsTextField>(ps => ps
            .Add(p => p.Placeholder, "Name or code")
            .Add(p => p.KeyHint, "Enter"));

        var mark = cut.Find(".ns-search-box.ns-search-keyed .ns-search-key");
        Assert.Equal("Enter", mark.TextContent.Trim());
        Assert.Equal("true", mark.GetAttribute("aria-hidden"));
        Assert.DoesNotContain("Enter", cut.Find("input").GetAttribute("placeholder") ?? string.Empty, StringComparison.Ordinal);

        cut.Render(ps => ps.Add(p => p.Value, "rayban"));

        Assert.Empty(cut.FindAll(".ns-search-key"));
    }

    [Fact]
    public void ABoxWithoutAKeyHint_HasNoWrapper()
    {
        var cut = Render<NsTextField>(ps => ps.Add(p => p.Value, "hello"));

        Assert.Empty(cut.FindAll(".ns-search-box"));
    }

    /// <summary>The whole reason the mark is derived: a field that only binds has no second
    /// meaning for the key to collide with, and taking Enter from those forms would cost every
    /// one-field screen its own habit.</summary>
    [Fact]
    public void ABoxThatOnlyBinds_LeavesTheEnterToTheForm()
    {
        var cut = Render<NsTextField>(ps => ps.Add(p => p.Value, "hello"));

        Assert.Null(cut.Find("input").GetAttribute("data-ns-commits"));
    }

    /// <summary>Enter is text in a textarea (<c>CommitsOnEnter</c>), so it never ends the entry
    /// there and there is nothing to take: the key writes a newline and the form is not in it.</summary>
    [Fact]
    public void ATextArea_LeavesTheEnterAlone_EvenWithACommitHandler()
    {
        var cut = Render<NsTextArea>(ps => ps
            .Add(p => p.Value, "a note")
            .Add(p => p.OnCommit, EventCallback.Factory.Create<string?>(this, _ => { })));

        Assert.Null(cut.Find("textarea").GetAttribute("data-ns-commits"));
    }

    /// <summary>nsail#2337: a search-first lookup answers Enter itself — it resolves the text
    /// that was typed, which is the whole of what a reader's code plus Enter means — so the
    /// collision is the same one and the mark is the same: a code ended with Enter in a filter bar
    /// or in a one-field dialog must not send the question on the keystroke that was only finding
    /// the article. While there is something to resolve, which is this family's own rule: the term
    /// is in the box and no list on screen answers it yet (held open here, which is the state the
    /// reader's own burst presses the key in).</summary>
    [Fact]
    public async Task ASearchFirstLookupWithATermToResolve_TakesTheEnter()
    {
        var cut = Render<SearchLookupHost>(ps => ps
            .Add(p => p.Lazy, true)
            .Add(p => p.Gate, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task));

        var input = cut.Find("input");

        // The box has to be the one being typed into for the vendor to read the text at all,
        // which is the state any keystroke of this kind lands in.
        await input.FocusAsync(new FocusEventArgs());

        await input.InputAsync(new ChangeEventArgs { Value = "7798123456789" });

        Assert.Equal("true", cut.Find("input").GetAttribute("data-ns-commits"));
    }

    /// <summary>And an EMPTY one does not, for the same reason a box that only binds does not:
    /// there is no term for the key to resolve, so nothing of this field's own collides with it
    /// and the question a filter bar or a one-field dialog IS still goes on Enter. The states the
    /// mark comes off in are the keystroke's own (NsAutocompleteReaderEnterTests).</summary>
    [Fact]
    public void AnEmptySearchFirstLookup_LeavesTheEnterToTheForm()
    {
        var cut = Render<SearchLookupHost>(ps => ps.Add(p => p.Lazy, true));

        Assert.Null(cut.Find("input").GetAttribute("data-ns-commits"));
    }

    /// <summary>A BROWSED lookup that searches by the term takes it too, by the same rule as a
    /// lazy one: a term is in the box and no list answers it yet, so the key is the field's to
    /// resolve and not the form's.</summary>
    [Fact]
    public async Task ABrowsedSearchingLookupWithATermToResolve_TakesTheEnter()
    {
        var cut = Render<SearchLookupHost>(ps => ps
            .Add(p => p.Lazy, false)
            .Add(p => p.Gate, term => string.IsNullOrWhiteSpace(term)
                ? Task.CompletedTask
                : new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task));

        var input = cut.Find("input");

        await input.FocusAsync(new FocusEventArgs());

        await input.InputAsync(new ChangeEventArgs { Value = "7798123456789" });

        Assert.Equal("true", cut.Find("input").GetAttribute("data-ns-commits"));
    }

    /// <summary>A browsed lookup with an empty box has no term to resolve, so it leaves the key to
    /// the form.</summary>
    [Fact]
    public void AnEmptyBrowsedLookup_LeavesTheEnterToTheForm()
    {
        var cut = Render<SearchLookupHost>(ps => ps.Add(p => p.Lazy, false));

        Assert.Null(cut.Find("input").GetAttribute("data-ns-commits"));
    }

    /// <summary>The whole typed family carries it, not NsTextField alone: a money cell that
    /// saves on Enter is the same collision as a chip list's entry box.</summary>
    [Fact]
    public void AMoneyFieldWithACommitHandler_TakesTheEnter()
    {
        var cut = Render<NsMoneyField<decimal?>>(ps => ps
            .Add(p => p.Value, 0m)
            .Add(p => p.OnCommit, EventCallback.Factory.Create<decimal?>(this, _ => { })));

        Assert.Equal("true", cut.Find("input").GetAttribute("data-ns-commits"));
    }
}
