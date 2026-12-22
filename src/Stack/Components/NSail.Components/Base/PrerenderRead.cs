// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

// A region's read (NsLoad, NsForm's OnLoad, NsPage's OnCreatedAsync) while the server prerenders
// a page the WebAssembly client renders again. Its answer would sit under the splash and be read
// a second time, so NsPartial.Send refuses to go out and cancels the read, which leaves the region
// not read yet; NsPartial.Handoff, whose answer the client adopts, still sends. Decided at the
// send rather than before the read because only the read itself knows which of the two it calls.
// Whatever runs before the first send still runs: a page's synchronous setup in OnCreatedAsync is
// what its prerendered markup is drawn from.
sealed class PrerenderRead
{
    static readonly AsyncLocal<PrerenderRead?> Ambient = new();

    readonly Action _cancel;
    bool _refused;

    PrerenderRead(Action cancel)
    {
        _cancel = cancel;
    }

    // Answers whether the read was refused. Async so the scope ends with the read: an AsyncLocal
    // set in an async method flows into what it awaits and never back out to the caller.
    public static async Task<bool> Run(NsComponent region, Func<Task> read, Action cancel)
    {
        if (!region.IsPrerendering)
        {
            await read();

            return false;
        }

        var scope = new PrerenderRead(cancel);

        Ambient.Value = scope;

        await read();

        return scope._refused;
    }

    // Called by NsPartial before a component's lifecycle runs: a read's continuation renders
    // inline, and a child initialized there is not the read and must send as it always did.
    public static async Task Outside(Func<Task> run)
    {
        Ambient.Value = null;

        await run();
    }

    public static bool IsActive => Ambient.Value is not null;

    public static void Refuse()
    {
        if (Ambient.Value is not { } scope)
        {
            return;
        }

        scope._refused = true;

        scope._cancel();

        throw new PrerenderRefusal();
    }
}

// A cancellation every Runner swallows, its own or not: a read that sends from inside another
// component's Run (a page act called from a region's OnLoad) is still refused, not failed.
sealed class PrerenderRefusal : OperationCanceledException
{
}
