// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.GitHub;
using NSail.Harness.Jobs;
using NSail.Harness.Mailing;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

public class StandupTests
{
    static readonly DateTimeOffset Fired = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    sealed class Outbox : IMailSender
    {
        public Task Send(IReadOnlyCollection<string> to, string subject, string body, CancellationToken ct = default)
        {
            return Task.CompletedTask;
        }
    }

    static StatusMark Sent(DateTimeOffset at)
    {
        return new StatusMark("abc", Markers.StandupContext("standup"), true, at);
    }

    [Fact]
    public void AFiringIsDueUntilAMailIsSentAfterIt()
    {
        Assert.True(HarnessLoop.StandupDue([], "standup", Fired));
        Assert.True(HarnessLoop.StandupDue([Sent(Fired.AddDays(-1))], "standup", Fired));
        Assert.False(HarnessLoop.StandupDue([Sent(Fired.AddMinutes(3))], "standup", Fired));
        Assert.False(HarnessLoop.StandupDue([], "standup", null));
    }

    [Fact]
    public void ADueStandupIsPlannedAndOneNotDueIsNot()
    {
        var o = new HarnessOptions { Workers = { ["standup"] = new WorkerOptions { Type = "Standup", To = ["a@example.com"] } } };
        var workers = Worker.Compile(o);

        var due = WorkerPlanner.Make(new Fixture().Build() with { DueStandups = ["standup"] }, workers, new PlannerOptions());
        var idle = WorkerPlanner.Make(new Fixture().Build(), workers, new PlannerOptions());

        var item = Assert.Single(due.Items);
        Assert.Equal(WorkKind.Standup, item.Kind);
        Assert.Equal("standup", item.Worker);
        Assert.Equal("standup-standup", HarnessLoop.CutOf(item));
        Assert.Empty(idle.Items);
    }

    [Fact]
    public void TheMailSaysWhatClosedWhatRunsWhatWaitsAndWhatShipped()
    {
        var facts = new StandupFacts(
            Fired.AddDays(-1),
            Fired,
            [new StandupStory(10, "Quotes print their total", "")],
            [new StandupStory(11, "Invoices list by date", "")],
            [new StandupStory(12, "Logo on the receipt", "")],
            [new StandupStory(13, "Stock by branch", "ruling")],
            [new StandupStory(14, "Cash close", ""), .. Enumerable.Range(100, 20).Select(n => new StandupStory(n, $"story {n}", ""))],
            [new Release("web/1.4.0", Fired.AddHours(-2))],
            [new Release("api/2.0.1", Fired.AddDays(-3)), new Release("web/1.4.0", Fired.AddHours(-2))],
            [new StandupSuite("Web", true, "0123456789abcdef", Fired.AddHours(-3)), new StandupSuite("Api", false, "fedcba9876543210", Fired.AddHours(-1)), new StandupSuite("Docs", null, null, null)]);

        var (subject, body) = StandupJob.Render(facts, TimeZoneInfo.FindSystemTimeZoneById("America/Argentina/Buenos_Aires"), "dev1");

        Assert.Equal("Standup 2026-12-04: 1 cerradas, 1 en curso, 1 releases", subject);
        Assert.Contains("Desde 03/12 09:00 hasta 04/12 09:00", body, StringComparison.Ordinal);
        Assert.Contains("Hecho (cerradas): 1\n  #10 Quotes print their total\n", body, StringComparison.Ordinal);
        Assert.Contains("En curso (In-Progress y Review): 1\n  #11 Invoices list by date\n", body, StringComparison.Ordinal);
        Assert.Contains("#12 Logo on the receipt", body, StringComparison.Ordinal);
        Assert.Contains("#13 Stock by branch [ruling]", body, StringComparison.Ordinal);
        Assert.Contains("Lo que sigue (Ready, p1 primero): 21\n  #14 Cash close\n", body, StringComparison.Ordinal);
        Assert.Contains("… y 6 más", body, StringComparison.Ordinal);
        Assert.Contains("Releases publicadas\n  web/1.4.0  (04/12 07:00)\n", body, StringComparison.Ordinal);
        Assert.Contains("  api/2.0.1  (01/12 09:00)\n  web/1.4.0", body, StringComparison.Ordinal);
        Assert.Contains("Web: verde en 01234567, 04/12 06:00", body, StringComparison.Ordinal);
        Assert.Contains("Api: ROJA (frena su release) en fedcba98", body, StringComparison.Ordinal);
        Assert.Contains("Docs: sin veredicto", body, StringComparison.Ordinal);
        Assert.EndsWith("— el Harness, desde dev1\n", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStandupWithNoOneToWriteToOrNoSenderFailsSaying()
    {
        var nobody = await Run(new WorkerOptions { Type = "Standup" }, new Outbox());
        var unsent = await Run(new WorkerOptions { Type = "Standup", To = ["a@example.com"] }, null);

        Assert.True(nobody.Failed);
        Assert.Contains("names no one in To", nobody.Summary, StringComparison.Ordinal);
        Assert.True(unsent.Failed);
        Assert.Contains("no mail sender", unsent.Summary, StringComparison.Ordinal);
    }

    static async Task<JobOutcome> Run(WorkerOptions worker, IMailSender? mail)
    {
        var o = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }], Workers = { ["standup"] = worker } };
        var repo = new GitHubRepository(null!, o.Repositories[0], o.Names(), "t");
        var ctx = new JobContext(new MemoryBoard(), new RepositorySet([(repo, o.Repositories[0])]), new Dictionary<string, Lanes.Workspace>(), new NoAgent(), o, [],
            NullLoggerFactory.Instance, new BuildLeases(1)) { Mail = mail };
        var log = Path.GetTempFileName();
        try
        {
            return await new StandupJob(new WorkItem(WorkKind.Standup, null, null, "standup", "due", Worker: "standup"), ctx).Run(0, log, CancellationToken.None);
        }
        finally
        {
            File.Delete(log);
        }
    }
}
