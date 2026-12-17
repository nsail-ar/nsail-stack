// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components.Forms;
using NSail.Localization;
using NSail.Metadata;
using NSail.Problems;

namespace NSail.Components;

// Where a "no" is drawn, for every host that has fields on screen when one arrives: an issue
// naming a field the host actually RENDERED goes under that field, and everything else — a
// member no field bound, a rule naming itself, a problem carrying no issue at all — is one
// strip at the host's foot (intentional-ui.md, Refusal placement). NsForm places a document's
// refusal with it, and the hosts with a row open inside one — an NsListEditor, an editable
// NsTable — place that row's, so no two of them come to place the same refusal in two different
// ways, and the host that joins them next writes neither half.
//
// The field tracker is the same object because it answers the same question: only a field that
// announced itself may carry a message, so the set that decides that is the set the placement
// reads.
sealed class RefusalPlacement(StringManager strings, MetadataProvider metadata) : IFieldTracker
{
    readonly HashSet<FieldIdentifier> _rendered = [];
    readonly HashSet<FieldIdentifier> _placed = [];
    readonly List<string> _unplaced = [];

    EditContext? _context;
    ValidationMessageStore? _messages;

    /// <summary>The tracker this one is nested in — the form a list editor stands inside. What
    /// a nested tracker hears it passes on (NsTab's own rule), so a field inside an open row is
    /// still known to the form and to the tab whose badge reads it.</summary>
    public IFieldTracker? Parent { get; set; }

    /// <summary>What anchored nowhere, in the order the problem itemized it — the host's own
    /// foot strip, which exists only while this is not empty, so a clean host reserves no room
    /// for the possibility.</summary>
    public IReadOnlyList<string> Unplaced => _unplaced;

    /// <summary>Whether the standing refusal drew under at least one field — what the host hands
    /// the cursor to (NsForm). One drawn only at the foot has no field to move to.</summary>
    public bool AtField { get; private set; }

    /// <summary>The context the messages are posted to and the fields read them back off. A
    /// host that owns one (a form's document) binds its own; a host editing inside someone
    /// else's (a row inside a form) binds the one it was handed, which is what lets the row's
    /// fields read a message without a second cascade. Null lets the context go — what this
    /// placement had standing on it is lifted first.</summary>
    public void Bind(EditContext? context)
    {
        if (ReferenceEquals(_context, context))
        {
            return;
        }

        // A store's messages outlive the store object: dropping the reference leaves them
        // posted on a context that stays, where the host that owns the context cannot reach
        // them — its own submit would then fail validation with nothing on screen to explain
        // it. So the placement lifts its own answer before letting the context go.
        Release();

        _context = context;

        if (context is null)
        {
            return;
        }

        _messages = new ValidationMessageStore(context);
        context.OnValidationRequested += LiftOnValidation;
        context.OnFieldChanged += LiftOnEdit;
    }

    public void Track(FieldIdentifier identifier)
    {
        _rendered.Add(identifier);
        Parent?.Track(identifier);
    }

    public void Untrack(FieldIdentifier identifier)
    {
        _rendered.Remove(identifier);
        Parent?.Untrack(identifier);
    }

    /// <summary>Forgets every field announced so far: for a host whose document was replaced —
    /// the new one renders its own set, and a member left over from the old one would carry a
    /// message under an input nobody can see — and for a row host closing the row it held open,
    /// whose boxes are still on screen until the next render lands. What was passed on goes with
    /// it, or the host ABOVE places its own answer under an input that is leaving: the submit
    /// settles the row, the server then refuses that very row by name, and the message would be
    /// posted under a box that unmounts a tick later, leaving nothing on screen to carry
    /// it.</summary>
    public void Forget()
    {
        foreach (var identifier in _rendered)
        {
            Parent?.Untrack(identifier);
        }

        _rendered.Clear();
    }

    /// <summary>Lifts whatever was drawn last time. Posted messages and the foot strip go
    /// together — a refusal is one answer, and half of it left standing is a lie about the
    /// other half.</summary>
    public void Clear()
    {
        _messages?.Clear();
        _placed.Clear();
        _unplaced.Clear();
        AtField = false;
        _context?.NotifyValidationStateChanged();
    }

    // The next attempt on the context re-answers it, so the answer standing on it is lifted
    // first: an anchored refusal stands "until its field is edited or the next attempt"
    // (intentional-ui.md, Refusal placement), and a validation request is that attempt for
    // every placement on the context — the host that owns it and the open row inside it alike.
    // Without this the row's own store is the one nobody can lift: the form clears its own and
    // then validates, the row's messages still count, Validate() answers false and the submit
    // returns having drawn nothing — a Guardar that goes mute.
    // Nothing is lost by lifting it: what still refuses re-posts in the same pass (every field's
    // own problem, the annotations validator's), so the submit answers or runs, never neither. The
    // one answer that cannot re-post itself is a refusal a page's OnCommit decided, which nobody
    // re-raises — so the submit settles the rows still open BEFORE it validates, asking that rule
    // again rather than replaying its verdict (NsForm.Settle, IFormRows).
    void LiftOnValidation(object? sender, ValidationRequestedEventArgs args)
    {
        Clear();
    }

    // An edit of the field a refusal names lifts that refusal alone: it judged a value no longer
    // on screen, and only the next attempt re-checks it (intentional-ui.md, Refusal placement).
    // The other fields' messages and the foot strip judged values still standing, so they stay.
    // A field raises this for an edit only — never for a value its page pushed in, nor for an
    // echo of the one it holds (NsFieldBase.SetValue) — so a load lifts nothing.
    void LiftOnEdit(object? sender, FieldChangedEventArgs args)
    {
        if (_messages is null || !_placed.Remove(args.FieldIdentifier))
        {
            return;
        }

        _messages.Clear(args.FieldIdentifier);
        AtField = _placed.Count > 0;
        _context?.NotifyValidationStateChanged();
    }

    void Release()
    {
        if (_context is null)
        {
            return;
        }

        _context.OnValidationRequested -= LiftOnValidation;
        _context.OnFieldChanged -= LiftOnEdit;

        Clear();

        _messages = null;
        _context = null;
    }

    /// <summary>Draws the problem and answers whether it drew anything, which is what tells the
    /// host nothing is left to report elsewhere. A host with no context bound has no field on
    /// screen to draw under and places nothing.</summary>
    public bool Place(Problem? problem, object model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (_context is null || _messages is null)
        {
            return false;
        }

        _messages.Clear();
        _placed.Clear();
        _unplaced.Clear();
        AtField = false;

        if (problem is null)
        {
            _context.NotifyValidationStateChanged();

            return false;
        }

        // A refusal with nothing itemized still has to say something: the title is all it
        // carries, and silence is the one answer a host is not allowed to give.
        if (problem.Issues.Count == 0)
        {
            _unplaced.Add(strings.Translate(problem));
        }

        foreach (var issue in problem.Issues)
        {
            var message = Describe(issue, problem);

            // Being a real property is not enough — a property of the message the screen
            // binds through a local list of its own has no input rendered for it, and a
            // refusal placed there would disappear. Only a field that announced itself here can
            // carry a message.
            var identifier = string.IsNullOrWhiteSpace(issue.Source)
                ? null
                : TryCreateFieldIdentifier(model, issue.Source);

            if (identifier is { } field && _rendered.Contains(field))
            {
                _messages.Add(field, message);
                _placed.Add(field);
                AtField = true;
            }
            else
            {
                _unplaced.Add(identifier is { } member ? Named(member, message) : message);
            }
        }

        _context.NotifyValidationStateChanged();

        return true;
    }

    /// <summary>What an issue says: the sender's own localized words, falling back to the
    /// problem's title for an issue that carries none — the Stack invents no wording for a
    /// refusal.</summary>
    public string Describe(Issue issue, Problem problem)
    {
        var message = strings.Translate(issue);

        return string.IsNullOrWhiteSpace(message) ? strings.Translate(problem) : message;
    }

    // A member no field anchors reads at the foot with its label, so the strip names what is
    // missing instead of a bare "Obligatorio". A member with no translated label keeps the
    // sender's words alone: the Stack never shows a key.
    string Named(FieldIdentifier member, string message)
    {
        var key = metadata.KeyFor(member.Model.GetType(), member.FieldName);

        if (!strings.TryTranslate(key, out var label) || string.IsNullOrWhiteSpace(label))
        {
            return message;
        }

        if (message.Length == 0)
        {
            return label;
        }

        var text = message.Any(char.IsWhiteSpace) || message.Length == 0
            ? message
            : char.ToLower(message[0], System.Globalization.CultureInfo.CurrentCulture) + message[1..];

        return $"{label}: {text}";
    }

    static FieldIdentifier? TryCreateFieldIdentifier(object model, string path)
    {
        var current = model;
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length == 0)
        {
            return null;
        }

        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (Step(current, parts[i]) is not { } next)
            {
                return null;
            }

            current = next;
        }

        // The last segment is checked too: an issue about a rule ("HasChildren") must not
        // pass as a field, or its message would be attached to an input that never renders. A
        // collection element carries no property of its own by that name, so a path ending on
        // one ("Addresses[1]", a rule about the row with no member) finds nothing here either —
        // the row has no single field to draw under, so it falls to the host's foot like any
        // other unplaced issue.
        var (name, index) = SplitIndex(parts[^1]);

        if (index is not null || current.GetType().GetProperty(name) is null)
        {
            return null;
        }

        return new FieldIdentifier(current, name);
    }

    // One segment of the path NsForm resolves: a plain member name, or one indexing into a
    // [Validated] collection by the position MessageValidator named it at ("Addresses[1]").
    static object? Step(object current, string part)
    {
        var (name, index) = SplitIndex(part);
        var property = current.GetType().GetProperty(name);

        if (property is null || property.GetValue(current) is not { } value)
        {
            return null;
        }

        if (index is null)
        {
            return value;
        }

        if (value is not System.Collections.IEnumerable elements)
        {
            return null;
        }

        var position = 0;

        foreach (var element in elements)
        {
            if (position == index)
            {
                return element;
            }

            position++;
        }

        return null;
    }

    static (string Name, int? Index) SplitIndex(string part)
    {
        var open = part.IndexOf('[');

        if (open < 0 || part[^1] != ']' || !int.TryParse(part[(open + 1)..^1], out var index))
        {
            return (part, null);
        }

        return (part[..open], index);
    }
}
