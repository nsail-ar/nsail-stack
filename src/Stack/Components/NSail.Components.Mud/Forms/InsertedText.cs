// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.JSInterop;

namespace NSail.Components;

/// <summary>What the page calls back with a text inserted into a lookup's box with a line break,
/// as the box would have read it; a class of its own so the field's public API carries no
/// invokable.</summary>
internal sealed class InsertedText(Func<string, Task> insert)
{
    [JSInvokable]
    public Task Insert(string text)
    {
        return insert(text);
    }
}
