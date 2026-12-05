// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>
/// The scheme the page is painted in, published by <c>NsTheme</c> from the same resolution that
/// paints it, so what draws by URL (<c>NsRemoteImage</c>) never decides it a second time. Null
/// is "neither the reader nor the brand picked and no device has answered yet".
/// </summary>
public sealed class PageScheme
{
    public bool? Dark { get; private set; }

    public event Action? Changed;

    public void Set(bool? dark)
    {
        if (Dark == dark)
        {
            return;
        }

        Dark = dark;
        Changed?.Invoke();
    }
}
