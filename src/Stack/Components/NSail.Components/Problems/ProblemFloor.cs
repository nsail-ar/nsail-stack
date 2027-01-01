// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;

namespace NSail.Components;

// What answers a problem nothing else answered, and the one copy of that order: the form holding
// the act that raised it, then the toast. A page ends here after its own answer, and so does
// every problem with no page to hear it (ui/surfaces.md, Who answers a problem).
static class ProblemFloor
{
    internal static async Task Answer(ProblemEventArgs args, IFormProblems? form, ProblemManager? problems)
    {
        if (!args.Handled && form is not null && form.Place(args.Problem))
        {
            args.Handled = true;
        }

        if (!args.Handled && problems is not null)
        {
            await problems.Report(args);
        }
    }

    internal static Task Answer(ProblemEventArgs args, IFormProblems? form, IServiceProvider? services)
    {
        return Answer(args, form, Resolve(services));
    }

    // Asked at the report and never held: a ProblemManager of a product's own may itself depend on
    // the root surface. None registered is a host with no toast to show. A scope already disposed
    // is a session that ended with the act in flight: there is no person left to tell.
    static ProblemManager? Resolve(IServiceProvider? services)
    {
        try
        {
            return services?.GetService<ProblemManager>();
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }
}
