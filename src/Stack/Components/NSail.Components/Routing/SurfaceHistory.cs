// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>
/// How each named surface's current open landed in browser history, for one running app, and
/// whether it is a satellite, and whether the main page holds unsaved work.
/// The surface that opens an overlay and the one that closes it are never the same object —
/// the open is written by the surface underneath, and the overlay's own context is keyed by
/// the route inside it (NsSurface), so it is torn down and rebuilt whenever that route moves
/// — which is why the answer lives beside them rather than inside either.
///
/// Nothing recorded means nothing was pushed, and that is the whole of the deep-link case: an
/// address pasted fresh or a reload starts this service empty, so the surface it arrives with
/// closes by rewriting the address and Back never leaves the app. The push record survives a
/// close — it stays true for as long as its entry stays in the browser's stack, so a surface
/// that comes back through Forward still knows how it got there. The satellite seal does not:
/// it belongs to one open and is cleared when the surface closes.
/// </summary>
public sealed class SurfaceHistory
{
    readonly HashSet<string> _pushed = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _satellites = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Asks the main surface whether its page holds unsaved work; set by its host.</summary>
    internal Func<bool>? PageChanges { get; set; }

    internal bool PageHasChanges()
    {
        return PageChanges?.Invoke() ?? false;
    }

    /// <summary>Records how a surface was just opened, replacing what its previous open
    /// recorded: a name is one surface, so it holds one open at a time.</summary>
    public void Opened(Surface surface, bool pushed, bool satellite = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(surface.Name);

        if (satellite)
        {
            _satellites.Add(surface.Name);
        }
        else
        {
            _satellites.Remove(surface.Name);
        }

        if (pushed)
        {
            _pushed.Add(surface.Name);
            return;
        }

        _pushed.Remove(surface.Name);
    }

    internal void Satellite(Surface surface)
    {
        _satellites.Add(surface.Name);
    }

    /// <summary>Forgets that the surface was a satellite: the seal belongs to one open, and a
    /// later open that does not record itself (a pasted address, Forward) is not a satellite.</summary>
    internal void Closed(Surface surface)
    {
        _satellites.Remove(surface.Name);
    }

    /// <summary>Whether closing <paramref name="surface"/> pops the entry its open pushed
    /// instead of rewriting the address in place.</summary>
    public bool Pops(Surface surface)
    {
        ArgumentException.ThrowIfNullOrEmpty(surface.Name);

        return _pushed.Contains(surface.Name);
    }

    /// <summary>Whether the current open of <paramref name="surface"/> is a satellite feeding
    /// a form still standing underneath: its save closes it and carries nowhere.</summary>
    public bool IsSatellite(Surface surface)
    {
        ArgumentException.ThrowIfNullOrEmpty(surface.Name);

        return _satellites.Contains(surface.Name);
    }
}
