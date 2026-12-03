// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>What a view drawn in place receives from the presenter drawing it
/// (ActionItem.View): the presenter's values at the moment it draws, and the way back.</summary>
public sealed class ActionView
{
    readonly Func<Task> _end;

    public ActionView(IReadOnlyDictionary<string, object?> values, Func<Task> end)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(end);

        Values = values;
        _end = end;
    }

    /// <summary>Values the presenter adds at the moment it draws the view, the way a presenter
    /// adds query values to a page's address.</summary>
    public IReadOnlyDictionary<string, object?> Values { get; }

    /// <summary>The value the presenter added under this name, or default where it added none
    /// or one of another type.</summary>
    public T? Get<T>(string name)
    {
        return Values.TryGetValue(name, out var value) && value is T typed ? typed : default;
    }

    /// <summary>The view ends itself, done or cancelled: the presenter goes back to what it
    /// showed before. The surface around it is never closed by this.</summary>
    public Task End()
    {
        return _end();
    }
}
