// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using NSail.Localization;
using NSail.Dates;
using NSail.Messaging.Runtime.Validation;

namespace NSail.Components;

public partial class NsDateField<TValue>
{
    bool _hasPending;
    DateTime? _pending;
    DateTime? _displaced;
    bool _touched;
    DateBox? _box;

    // One instance for the field's whole life, never rebuilt per render: the vendor compares
    // its Converter parameter by reference and re-points the picker at a fresh one as if the
    // rules had changed, and the text this one is holding on to — what somebody typed that is
    // not a date — would go with it. The culture is read through the closure instead, so a
    // language change reaches the same instance.
    readonly DateTextConverter _text;

    /// <summary>The earliest day this field accepts, when another field sets it — a Hasta
    /// beside its Desde. The calendar starts there and an earlier day is refused under this
    /// field, so a pair cannot silently invert. Unset is unbounded.</summary>
    [Parameter]
    public TValue? NotBefore { get; set; }

    /// <summary>What the bounding field is called, for the refusal's words. Unset names the
    /// bounding date itself.</summary>
    [Parameter]
    public string? NotBeforeLabel { get; set; }

    public NsDateField()
    {
        _text = new DateTextConverter(() => RegionCulture.For(Language));
    }

    // Drawn from here rather than from markup because DateBox is internal, which a markup tag
    // cannot name. Converter is handed BEFORE Date on purpose: the vendor writes its box from the
    // converter the moment Date is assigned, and Blazor assigns parameters in the order they are
    // added, so a converter added after the value it is meant to format arrives one render too
    // late and the first date a page hands in is drawn by the vendor's own (measured: an es-AR
    // value rendered "7/8/2026" against the "07/08/2026" the shape promises).
    RenderFragment Picker => builder =>
    {
        builder.OpenComponent<DateBox>(0);
        builder.AddComponentParameter(1, nameof(MudDatePicker.Converter), _text);
        builder.AddComponentParameter(2, nameof(MudDatePicker.Date), MudDate);
        builder.AddComponentParameter(3, nameof(MudDatePicker.DateChanged), EventCallback.Factory.Create<DateTime?>(this, OnDateChanged));
        builder.AddComponentParameter(4, nameof(MudDatePicker.TextChanged), EventCallback.Factory.Create<string?>(this, OnTextChanged));
        builder.AddComponentParameter(5, nameof(MudDatePicker.MinDate), MudMinDate);
        builder.AddComponentParameter(6, nameof(MudDatePicker.MaxDate), MudMaxDate);
        builder.AddComponentParameter(7, nameof(MudDatePicker.Label), GetLabel());
        builder.AddComponentParameter(8, nameof(MudDatePicker.Placeholder), GetPlaceholder());
        builder.AddComponentParameter(9, nameof(MudDatePicker.Required), IsRequired);
        builder.AddComponentParameter(10, nameof(MudDatePicker.Disabled), IsDisabled);
        builder.AddComponentParameter(11, nameof(MudDatePicker.ReadOnly), IsReadOnly);
        builder.AddComponentParameter(12, nameof(MudDatePicker.Adornment), IsReadOnly ? Adornment.None : Adornment.End);
        builder.AddComponentParameter(13, nameof(MudDatePicker.Editable), true);
        builder.AddComponentParameter(14, nameof(MudDatePicker.Culture), RegionCulture.For(Language));
        builder.AddComponentParameter(15, nameof(MudDatePicker.Variant), Variant.Outlined);
        builder.AddComponentParameter(16, nameof(MudDatePicker.Margin), Margin.Dense);
        builder.AddComponentParameter(17, nameof(MudDatePicker.Error), HasError());
        builder.AddComponentParameter(18, nameof(MudDatePicker.ErrorText), GetErrorText());
        builder.AddComponentParameter(19, nameof(MudDatePicker.UserAttributes), InputAttributes);
        builder.AddComponentReferenceCapture(20, box => _box = (DateBox)box);
        builder.CloseComponent();
    };

    // The vendor picker re-renders itself off the EditContext validation event (NsFieldBase's
    // own subscription) before the Value round-trips back down as a parameter from the page —
    // a bare `ConvertToDateTime(Value)` would read that one render's stale null and, because
    // MudDatePicker reformats its Text on every externally-set Date, wipe what was just typed.
    // The optimistic value survives until OnParametersSet confirms the round trip landed.
    DateTime? MudDate => _hasPending ? _pending : ConvertToDateTime(Value);

    // The calendar's last selectable day is derived from the bound member's own [NotFuture],
    // never named by a page: the field that refuses a date must not offer it first, and a
    // bound written beside the declaration is a second copy that drifts. A member declaring
    // nothing keeps the vendor's unbounded calendar, and a value already past the bound still
    // displays — MudDatePicker reads MaxDate when a day is picked or typed, not when one is
    // handed in (measured, NsCodedRefusalTests), so a row on file with a future date opens
    // showing it instead of silently emptying itself.
    DateTime? MudMaxDate => Declared<NotFutureAttribute>() is null ? null : BusinessDate.Today.ToDateTime(TimeOnly.MinValue);

    DateTime? MudMinDate => EqualityComparer<TValue?>.Default.Equals(NotBefore, default) ? null : ConvertToDateTime(NotBefore);

    // The field says what shape it takes before anything is typed — the active culture's own
    // field order and separators, the active language's own letters. A caller's own words
    // still win.
    string? GetPlaceholder()
    {
        return Placeholder ?? DatePlaceholder.For(RegionCulture.For(Language), Strings);
    }

    // Text the box could not be read as a date answers before anything the model has to say:
    // it is about what is on the screen in front of the person, and a "required" under a box
    // that visibly holds something answers a question nobody asked. Read straight off the seam
    // that raised it rather than through the form, so a field standing outside one still says it.
    protected override string? GetErrorText()
    {
        return DateText.Refusal(_text.Refused, RegionCulture.For(Language), Strings) ?? base.GetErrorText();
    }

    // The same words the form is handed, so the box and the submit refuse for one reason. The
    // bound is read off the value, so it travels only here, and only once somebody has picked or
    // typed a day here or the form has asked: a page opened on an inverted pair is not greeted
    // in red, though the vendor reformats the box's text on that first render.
    protected override string? GetOwnProblem()
    {
        var culture = RegionCulture.For(Language);

        return DateText.Refusal(_text.Refused, culture, Strings) ?? BeforeBound(culture);
    }

    // Read off the optimistic value rather than Value, which a typed date has not reached yet:
    // the refusal and the submit answer for what the box shows.
    string? BeforeBound(CultureInfo culture)
    {
        if (!(_touched || Asked) || MudMinDate is not { } bound || MudDate is not { } date || date >= bound)
        {
            return null;
        }

        var than = string.IsNullOrWhiteSpace(NotBeforeLabel) ? DateText.Format(bound, culture) : NotBeforeLabel;

        return Strings.Translate("Problems.NotBefore", new Dictionary<string, string> { ["than"] = than });
    }

    // The optimistic value is a bet on the round trip, and it is dropped the moment the bet is
    // settled EITHER WAY: the value coming back as the date picked (it landed), or coming back
    // as anything else at all — a date the page itself moved to, which is a decision that
    // outranks what the box is holding. Compared against the value the pick displaced rather
    // than against the pick, because only "still the old value" means the round trip is still
    // in flight; everything else means the page has spoken. A read of _pending alone cannot
    // tell those apart, and the box kept a day the page had already moved off.
    protected override void OnParametersSet()
    {
        base.OnParametersSet();

        if (_hasPending && ConvertToDateTime(Value) != _displaced)
        {
            _hasPending = false;
        }
    }

    // What the box is showing right now, kept once per bet: a second pick while one is still
    // in flight is still waiting on the same round trip, so the first pick's displaced value
    // is the one that settles both.
    void TakePending(DateTime? date)
    {
        if (!_hasPending)
        {
            _displaced = ConvertToDateTime(Value);
        }

        _pending = date;
        _hasPending = true;
    }

    // A box the converter refused is NOT a box somebody emptied, and the vendor raises the same
    // DateChanged(null) for both — only the converter can tell them apart, and it already has.
    // Writing that null through replaces what the model holds with a date NOBODY ENTERED: a
    // non-nullable binding takes default(DateOnly), which is 0001-01-01 and looks like a date all
    // the way to the server. Left alone, the model keeps what it held and the refusal below
    // stops the submit, so the screen and the saved row cannot disagree.
    //
    // An echo of the value already held is the vendor's and nobody's pick (SetPicked), so it
    // places no bet either.
    async Task OnDateChanged(DateTime? value)
    {
        var date = ConvertFromDateTime(value);

        if (_text.Refused is null && Echoes(date))
        {
            NotifyOwnProblemChanged();

            return;
        }

        _touched = true;
        TakePending(value);

        if (_text.Refused is null)
        {
            await SetPicked(date);
        }

        NotifyOwnProblemChanged();
    }

    // Raised when the box is left, never per keystroke: nothing is bound to the input event, so
    // what the person types stays theirs until then. The read redraws and re-posts the refusal —
    // the refusal above is the seam's own state and no parameter carries it down, and the
    // vendor debounces its date event for 100ms after the last one, so a box that holds nothing
    // and is left holding text nobody can read may raise no date event at all: without this the
    // form would never hear about that one.
    //
    // The same debounce is why a readable text becomes the optimistic date right here: a day
    // picked off the calendar writes the text at once and its date 100ms later, and the redraw
    // below would hand the picker the date the model still holds in between — which it takes as
    // set from outside, putting the old day back over the one just picked.
    //
    // A readable text is written back in the culture's shape, the one write this makes: the box
    // was left, so there is no typing for it to overwrite. Unreadable text stays as typed.
    async Task OnTextChanged(string? text)
    {
        var culture = RegionCulture.For(Language);

        if (DateText.TryParse(text, culture, out var read))
        {
            // The vendor's reformat of a value it was handed is an echo, not somebody's day.
            _touched |= _hasPending || read != ConvertToDateTime(Value);
            TakePending(read);

            if (DateText.Format(read, culture) is var shaped && shaped != text && _box is not null)
            {
                await _box.Shape(shaped);
            }
        }

        NotifyOwnProblemChanged();

        StateHasChanged();
    }

    static DateTime? ConvertToDateTime(TValue? value)
    {
        return value switch
        {
            null => null,
            DateTime dateTime => dateTime.Date,
            DateOnly dateOnly => dateOnly.ToDateTime(TimeOnly.MinValue),
            DateTimeOffset dateTimeOffset => TimeZoneInfo.ConvertTime(dateTimeOffset, TimeZoneInfo.Local).Date,
            _ => null
        };
    }

    static TValue? ConvertFromDateTime(DateTime? value)
    {
        if (value is null)
        {
            return default;
        }

        var target = typeof(TValue);

        if (target == typeof(DateTime))
        {
            return (TValue)(object)value.Value;
        }

        if (target == typeof(DateTime?))
        {
            return (TValue)(object)value;
        }

        if (target == typeof(DateOnly))
        {
            return (TValue)(object)DateOnly.FromDateTime(value.Value);
        }

        if (target == typeof(DateOnly?))
        {
            return (TValue)(object)DateOnly.FromDateTime(value.Value);
        }

        if (target == typeof(DateTimeOffset))
        {
            return (TValue)(object)new DateTimeOffset(value.Value);
        }

        if (target == typeof(DateTimeOffset?))
        {
            return (TValue)(object)new DateTimeOffset(value.Value);
        }

        return default;
    }
}
