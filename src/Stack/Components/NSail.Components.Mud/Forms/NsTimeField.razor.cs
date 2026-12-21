// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components;

namespace NSail.Components;

public partial class NsTimeField<TValue>
{
    bool _hasPending;
    TimeSpan? _pending;
    TimeSpan? _displaced;
    bool _restoring;

    // One instance for the field's whole life: it holds the text it refused, and the vendor
    // re-points the picker at a fresh converter as if the rules had changed.
    readonly TimeTextConverter _text = new();

    // Bound with no receiver, so raising it re-renders nothing on its own: the vendor's Time
    // setter raises TimeChanged(null) on EVERY render while its box holds text it could not
    // read, and the render an ordinary callback adds after each one is the next render — a loop
    // that never yields (NsDateTimeField). OnTimeChanged renders when it has something new.
    readonly EventCallback<TimeSpan?> _timeChanged;

    public NsTimeField()
    {
        _timeChanged = new EventCallback<TimeSpan?>(null, (Func<TimeSpan?, Task>)OnTimeChanged);
    }

    // The optimistic value survives until OnParametersSet sees the round trip settle, so a
    // redraw between the typed text and the value coming back down does not put the old hour
    // over what was just typed (NsDateField.MudDate).
    TimeSpan? MudTime => _restoring ? null
        : _hasPending ? _pending
        : ConvertToTimeSpan(Value);

    protected override string? GetErrorText()
    {
        return Refusal() ?? base.GetErrorText();
    }

    protected override string? GetOwnProblem()
    {
        return Refusal();
    }

    string? Refusal()
    {
        return TimeText.Refusal(_text.Refused, Strings);
    }

    protected override void OnAfterRender(bool firstRender)
    {
        base.OnAfterRender(firstRender);

        if (_restoring)
        {
            _restoring = false;

            StateHasChanged();
        }
    }

    protected override void OnParametersSet()
    {
        base.OnParametersSet();

        if (_hasPending && ConvertToTimeSpan(Value) != _displaced)
        {
            _hasPending = false;
        }
    }

    void TakePending(TimeSpan? time)
    {
        if (!_hasPending)
        {
            _displaced = ConvertToTimeSpan(Value);
        }

        _pending = time;
        _hasPending = true;
    }

    // A box the converter refused is not a box somebody emptied, though the vendor raises
    // TimeChanged(null) for both: writing the null would replace the held value with one
    // nobody entered, so the refusal stands instead and blocks the submit (NsDateField).
    async Task OnTimeChanged(TimeSpan? value)
    {
        if (_text.Refused is not null)
        {
            if (_hasPending && _pending is null)
            {
                return;
            }

            TakePending(null);
        }
        else if (value is null && default(TValue) is not null)
        {
            // A value that cannot be null holds an hour always: the one held stands and the box
            // takes it back, since midnight would be an hour nobody entered. The vendor repaints
            // only when Time changes, so it is handed null for one render and the held hour on
            // the next.
            _hasPending = false;
            _restoring = true;
        }
        else
        {
            var picked = ConvertFromTimeSpan(value);

            if (Echoes(picked))
            {
                return;
            }

            TakePending(value);

            await SetPicked(picked);
        }

        NotifyOwnProblemChanged();

        StateHasChanged();
    }

    void OnTextChanged(string? text)
    {
        if (TimeText.TryParse(text, out var read))
        {
            TakePending(read);
        }

        NotifyOwnProblemChanged();

        StateHasChanged();
    }

    static TimeSpan? ConvertToTimeSpan(TValue? value)
    {
        return value switch
        {
            null => null,
            TimeSpan timeSpan => timeSpan,
            TimeOnly timeOnly => timeOnly.ToTimeSpan(),
            _ => null
        };
    }

    static TValue? ConvertFromTimeSpan(TimeSpan? value)
    {
        if (value is null)
        {
            return default;
        }

        var target = typeof(TValue);

        if (target == typeof(TimeSpan))
        {
            return (TValue)(object)value.Value;
        }

        if (target == typeof(TimeSpan?))
        {
            return (TValue)(object)value;
        }

        if (target == typeof(TimeOnly))
        {
            return (TValue)(object)TimeOnly.FromTimeSpan(value.Value);
        }

        if (target == typeof(TimeOnly?))
        {
            return (TValue)(object)TimeOnly.FromTimeSpan(value.Value);
        }

        return default;
    }
}
