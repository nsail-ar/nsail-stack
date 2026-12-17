// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

public partial class NsTimeField<TValue>
{
    bool _hasPending;
    TimeSpan? _pending;
    TimeSpan? _displaced;

    // One instance for the field's whole life: it holds the text it refused, and the vendor
    // re-points the picker at a fresh converter as if the rules had changed.
    readonly TimeTextConverter _text = new();

    // The optimistic value survives until OnParametersSet sees the round trip settle, so a
    // redraw between the typed text and the value coming back down does not put the old hour
    // over what was just typed (NsDateField.MudDate).
    TimeSpan? MudTime => _hasPending ? _pending : ConvertToTimeSpan(Value);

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
        var picked = ConvertFromTimeSpan(value);

        if (_text.Refused is null && Echoes(picked))
        {
            NotifyOwnProblemChanged();

            return;
        }

        TakePending(value);

        if (_text.Refused is null)
        {
            await SetPicked(picked);
        }

        NotifyOwnProblemChanged();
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
