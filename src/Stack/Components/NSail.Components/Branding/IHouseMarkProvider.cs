// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>
/// The one place a host fills its <see cref="HouseMark"/>, read by every face and page that
/// draws it handed no URL. The default fills none, so nothing is drawn and nothing requested.
/// Synchronous: <c>NsSplash</c> reads it in the host's document, before any circuit exists.
/// </summary>
public interface IHouseMarkProvider
{
    HouseMark? Mark { get; }
}

public sealed class StaticHouseMarkProvider : IHouseMarkProvider
{
    public StaticHouseMarkProvider(HouseMark? mark)
    {
        Mark = mark;
    }

    public HouseMark? Mark { get; }
}
