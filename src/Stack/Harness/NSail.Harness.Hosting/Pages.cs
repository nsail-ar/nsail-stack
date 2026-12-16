// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Routing;
using NSail.Harness.Api;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness.Hosting;

// What a person opens in a browser: the status page, the plan and what it holds (/plan) and the jobs (/jobs): each searched and a page at a time, one
// job and its log (/jobs/{id}), and a log as plain text (/jobs/{id}/log). The API is the
// Sdk's messages (/api/harness/*, /scalar).
public static class Pages
{
    public static void MapPages(this WebApplication app)
    {
        app.MapGet("/", (HarnessLoop loop, HarnessOptions o, JobHistory history, BuildLeases leases, JobStats stats, LoadSamples load, Agents.IAgent agent, string? range) =>
            Results.Content(StatusPage.Render(loop, o, history, leases, stats, load, agent, range), "text/html; charset=utf-8"))
            .ExcludeFromDescription();
        app.MapGet("/login", () =>
            Results.Content("<form method=\"post\" action=\"/login\"><label>Control token <input type=\"password\" name=\"token\" autofocus></label> <button>Sign in</button></form>", "text/html; charset=utf-8"))
            .ExcludeFromDescription();
        app.MapLogin();
        app.MapGet("/jobs", (HarnessOptions o, JobHistory history, string? role, string? result, int? story, int? page, string? q) =>
            Results.Content(JobsPage.List(o, history, role, result, story, page, q), "text/html; charset=utf-8"))
            .ExcludeFromDescription();
        app.MapGet("/plan", (HarnessLoop loop, HarnessOptions o, string? q, string? tier, int? page, int? held) =>
            Results.Content(PlanPage.List(o, loop.Last?.Plan, q, tier, page, held), "text/html; charset=utf-8"))
            .ExcludeFromDescription();
        app.MapGet("/jobs/{id}", (string id, HarnessOptions o, JobHistory history, int? tail) =>
            JobsPage.One(o, history, id, tail) is { } html ? Results.Content(html, "text/html; charset=utf-8") : Results.NotFound())
            .WithMetadata(new ControlOnlyAttribute())
            .ExcludeFromDescription();
        app.MapGet("/jobs/{id}/log", (string id, JobHistory history, int? tail) =>
        {
            var job = history.Jobs().LastOrDefault(j => j.Id == id);
            if (job is null || !File.Exists(job.LogPath)) return Results.NotFound();
            return Results.Text(JobActivity.LastLines(job.LogPath, tail ?? 200), "text/plain; charset=utf-8");
        }).WithMetadata(new ControlOnlyAttribute());
    }

    // The form's POST, with its own throttle: an address past its failures is answered 429 before
    // the form is read, so a right token in the refused minute is refused too.
    public static void MapLogin(this IEndpointRouteBuilder app)
    {
        var throttle = new LoginThrottle(TimeProvider.System);
        app.MapPost("/login", async (HttpContext http, HarnessOptions o) =>
        {
            var caller = http.Connection.RemoteIpAddress;
            if (throttle.Refuses(caller)) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            var form = await http.Request.ReadFormAsync();
            var token = form["token"].ToString();
            if (!ControlGate.IsControl(o, token))
            {
                throttle.Failed(caller);
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }
            ControlGate.SignIn(http, token);
            return Results.Redirect("/jobs");
        }).ExcludeFromDescription();
    }
}
