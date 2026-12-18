// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components;
using NSail.Icons;

using NSail.Localization;
using NSail.Metadata;
using NSail.Text;

namespace NSail.Components;

/// <summary>Contributed action: a link (PageType, or Url for an address the route table does not
/// hold), a command (OnClick), a menu (Menu) or a view drawn in place (View) — exactly one of
/// them. A page's URL comes from the
/// route table at render, never written. Name drives the localized label ("Actions.{Name}").</summary>
public sealed class ActionItem
{
    public required string Name { get; init; }

    public Glyph? Icon { get; init; }

    /// <summary>Renders instead of the glyph on icon chrome — a contributor whose action IS
    /// its own image (a person's avatar) rather than a fixed catalog entry. A plain Blazor
    /// primitive, so Stack stays domain-free: the contributor's own kit builds the fragment
    /// (a stored image), never named or typed here. Mutually exclusive with Icon in
    /// spirit, never combined — the glyph is what a contributor with no image falls back to.</summary>
    public RenderFragment? Content { get; init; }

    /// <summary>Destination page of a link action; its own authorize attributes gate it.</summary>
    public Type? PageType { get; init; }

    /// <summary>Route parameters for PageType, as an anonymous object.</summary>
    public object? Parameters { get; init; }

    /// <summary>Where the link opens: one of the app's surfaces (Surfaces.Aside/Modal),
    /// one of the reserved targets (Surfaces.Auto, Surfaces.Main), or the browser
    /// (Surfaces.Blank).</summary>
    public Surface? Target { get; init; }

    /// <summary>A destination the route table does not hold — a document this host serves outside
    /// the router, another site — which the act opens in a new browser tab, always: there is no
    /// surface for the router to hand it to, so Target is not read. Drawn as a real anchor only
    /// where WebAddress.IsNavigable admits it (a root-relative path, http, https, mailto) and
    /// withheld otherwise; never asked of the PageGate, which has no page to ask. NsMenuItem
    /// and NsActionToolbar honour it; NsAction, which draws commands, does not.</summary>
    public string? Url { get; init; }

    // One answer for every face that draws the item, so the toolbar's row and its kebab cannot
    // disagree on the same address.
    internal bool RefusesUrl => PageType is null && Url is not null && !WebAddress.IsNavigable(Url, withinApp: true);

    public Func<Task>? OnClick { get; init; }

    /// <summary>The body of an anchored menu the action's own face opens — the third kind of
    /// act, beside going somewhere and doing something: offering a choice. The host renders it
    /// in an NsMenu whose trigger is this item's Icon or Content, so a contributor gets the
    /// house's menu without naming a vendor type. A plain Blazor primitive for the same reason
    /// Content is one: the contributor's own kit builds the fragment (its own component,
    /// loading its own data), never named or typed here.</summary>
    public RenderFragment? Menu { get; init; }

    /// <summary>A view the presenter draws in place, where it chooses — nothing navigates and no
    /// surface opens. The presenter hands it an ActionView: its own values at that moment, and
    /// the End that tells it the view is over. A plain Blazor primitive for the reason Menu is
    /// one. Drawn, not ruled: no Stack presenter draws it, and each withholds the item rather
    /// than draw a dead act.</summary>
    public RenderFragment<ActionView>? View { get; init; }

    // What every Stack presenter withholds: none of them draws in place.
    internal bool InPlace => View is not null;

    /// <summary>Sort key across all contributors; ties keep contribution order.</summary>
    public int Weight { get; init; }

    /// <summary>The action's affinity: the host renders a separator in its overflow menu
    /// between two consecutive items that do not share one, so a kebab reads as families of
    /// acts and not as a list. Any enum the caller owns — an affinity is the caller's own
    /// vocabulary and the Stack knows no domain, and typing it as an enum is what keeps a page
    /// from writing a number it pulled from air. Unset is "the rest", which is where every
    /// contributed action lands without declaring anything.</summary>
    public Enum? Group { get; init; }

    /// <summary>The heading this act sits under, for a presenter that draws its acts as a
    /// grouped list: a key several contributors join without knowing each other, its label
    /// "Actions.Headings.{Heading}" at render (ActionHeading). Unlike Group it is drawn, not
    /// ruled — the toolbar's kebab ignores it, and no Stack presenter draws it. Null sits under
    /// no heading.</summary>
    public string? Heading { get; init; }

    /// <summary>Glyph of the Heading this act joins, not of the act itself — ignored when Heading
    /// is null. Contributors sharing a Heading need not agree: the last one contributed wins,
    /// the convention SettingsItem.GroupIcon keeps.</summary>
    public Glyph? HeadingIcon { get; init; }

    public bool Disabled { get; init; }

    /// <summary>Whether the work this act starts is still going, by the page's own state — a
    /// task still on the box, long after the click returned. The act wears the face of a click
    /// in flight (the turning glyph, the loading word) and refuses presses until the page hands
    /// a new item with this false. The click's own moment needs nothing here: NsAction holds
    /// it.</summary>
    public bool Running { get; init; }

    /// <summary>Whether this act changes what the form around it holds. True is the default and
    /// covers every deed, so an act drawn under an NsForm that refuses writes — ReadOnly,
    /// Disabled, or frozen for the length of a submit — is withheld without the screen that drew
    /// it saying anything (NsActBase). False is the act that must survive there: it probes, it
    /// opens a conversation, it goes somewhere. It says so once, here, because the toolbar
    /// renders a contributed item and forwards no parameter of its own.</summary>
    public bool Writes { get; init; } = true;

    /// <summary>The tone of the STATE this act is about, painted on its own glyph — the status
    /// channel's vocabulary (NsStatusText, NsStatusDot), not a second palette and not an
    /// intention: an act is Danger because it destroys something, never because what it reports
    /// is bad news. It is what lets one contributed verb say which of several states a row is
    /// in without a word in a cell that has none. Null is the ordinary ink, which is what every
    /// act that reports no state carries.</summary>
    public NsSeverity? Severity { get; init; }

    /// <summary>The act's intention, drawn as a fill only by a presenter that draws its acts as
    /// buttons (NsActionToolbar.Buttons). Danger is read everywhere else too: an icon row sets
    /// the act apart and a menu row draws it in the error ink. Default is the ordinary button;
    /// Main is named only by the act that is its surface's one accent.</summary>
    public NsAs As { get; init; }

    /// <summary>The action's label: "Actions.{Name}" when the action names its own, otherwise
    /// the destination page's own title — the same derivation NsPageLink makes, so a page's
    /// fixed link becomes an ActionItem without paying for a second string to keep in
    /// sync.</summary>
    public string GetLabel(StringManager strings, MetadataProvider metadata)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(metadata);

        if (strings.TryTranslate($"Actions.{Name}", out var named))
        {
            return named;
        }

        if (PageType is not null && strings.TryTranslate(metadata.KeyFor(PageType, "Title"), out var title))
        {
            return title;
        }

        return Name;
    }
}
