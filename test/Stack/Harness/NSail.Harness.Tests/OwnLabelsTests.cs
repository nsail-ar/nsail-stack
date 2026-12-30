// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using NSail.Harness.Api;
using NSail.Harness.GitHub;
using NSail.Harness.Hosting;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// A live start creates the harness's own labels the board lacks, and what it cannot create stops nothing
// and is read in the status.
[Collection(nameof(PassFailureTests))]
public sealed class OwnLabelsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("own-labels").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    static async Task<HarnessStatus> StatusOf(HarnessLoop loop)
    {
        var pressure = Stub<IPressure>.Make(new Dictionary<string, Func<object?[], object?>> { ["Read"] = _ => null });
        var options = new HarnessOptions { Machine = "box", Repositories = [new RepositoryOptions { Name = FakeGitHub.Repo }] };
        return await new HarnessHandler(loop, options, null!, null!, null!, new LoadSamples(TimeSpan.FromMinutes(5)), new NoAgent(), null!, pressure, null!, null!).Handle(new GetStatus());
    }

    string Page(HarnessLoop loop)
    {
        var html = new StringBuilder();
        StatusPage.Badges(html, loop, 0, new JobHistory(_root), new BuildLeases(1), new LoadSamples(TimeSpan.FromMinutes(5)), DateTimeOffset.UtcNow);
        return html.ToString();
    }

    static List<string> Without(params string[] labels)
    {
        return [.. Labels.All.Except(labels)];
    }

    [Fact]
    public void TheHarnessesOwnLabelsAreItsWholeNamesAndNoPrefix()
    {
        Assert.Equal(18, Labels.All.Count);
        Assert.Superset(new HashSet<string>([.. Labels.SeatForbidden, Labels.NoWalk, Labels.NoCarry, Labels.Bug, Labels.Telemetry]), Labels.All.ToHashSet());
        Assert.DoesNotContain(Labels.AreaPrefix, Labels.All);
    }

    [Fact]
    public async Task AStartCreatesEachLabelTheBoardLacksAndWritesNoOther()
    {
        // One held in another case is the board's own.
        var hub = new FakeGitHub { Known = [.. Without(Labels.Telemetry, Labels.Screened, Labels.Bug), "Bug"] };
        using var harness = new FakeGitHub.Harness(hub);

        await harness.Start();

        Assert.Equal(2, hub.LabelWrites.Count);
        Assert.All(hub.LabelWrites, w => Assert.StartsWith($"POST /repos/{FakeGitHub.Repo}/labels ", w, StringComparison.Ordinal));
        Assert.Contains(hub.LabelWrites, w => w.Contains("\"telemetry\"", StringComparison.Ordinal));
        Assert.Contains(hub.LabelWrites, w => w.Contains("\"screened\"", StringComparison.Ordinal));
        Assert.Null((await StatusOf(harness.Loop)).LabelsFailing);
    }

    // The label that sends a walk to the test tenant means nothing on a board whose releases have no rings.
    [Theory]
    [InlineData(null, false)]
    [InlineData(RingMode.None, false)]
    [InlineData(RingMode.Own, true)]
    public async Task TheTestTenantsWalkLabelIsCreatedOnlyWhereReleasesHaveRings(RingMode? mode, bool created)
    {
        var hub = new FakeGitHub { Known = Without(Labels.WalkOnTest) };
        var options = new HarnessOptions { Machine = "box", Mode = HarnessMode.Live, Repositories = [new RepositoryOptions { Name = FakeGitHub.Repo }] };
        options.Products["shop"] = new ProductOptions { Name = "Shop", Ring = mode is { } m ? new RingOptions { Mode = m } : null };
        using var harness = new FakeGitHub.Harness(hub, options);

        await harness.Start();

        Assert.Equal(created, hub.LabelWrites.Any(w => w.Contains($"\"{Labels.WalkOnTest}\"", StringComparison.Ordinal)));
        Assert.Null((await StatusOf(harness.Loop)).LabelsFailing);
    }

    [Fact]
    public async Task ALabelTheTokenMayNotCreateIsNamedInTheLogTheStatusAndThePageAndTheHarnessStarts()
    {
        var hub = new FakeGitHub { Known = Without(Labels.Telemetry, Labels.Halving), LabelCreate = HttpStatusCode.Forbidden };
        var log = new HousekeepingTests.Lines();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.Equal("labels the board lacks and the harness could not create: halving, telemetry", (await StatusOf(harness.Loop)).LabelsFailing);
        Assert.Contains("could not create: halving, telemetry", Page(harness.Loop), StringComparison.Ordinal);
        Assert.Contains(log.Said, l => l.Level == LogLevel.Warning && l.Text.Contains("could not create: halving, telemetry", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ABoardWhoseLabelsCannotBeReadIsWrittenNothingAndTheHarnessStarts()
    {
        var hub = new FakeGitHub { Known = [], LabelsRead = HttpStatusCode.InternalServerError };
        var log = new HousekeepingTests.Lines();
        using var harness = new FakeGitHub.Harness(hub, log: log);

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.Empty(hub.LabelWrites);
        Assert.Contains("labels could not be read", (await StatusOf(harness.Loop)).LabelsFailing, StringComparison.Ordinal);
        Assert.Contains(log.Said, l => l.Level == LogLevel.Warning && l.Text.Contains("labels could not be read", StringComparison.Ordinal));
    }

    // The provider's failure is every label's: the start does not wait it out once a label.
    [Fact]
    public async Task AProviderThatFailsACreateIsAskedNoMoreAndEveryLabelLeftIsNamed()
    {
        var hub = new FakeGitHub { Known = Without(Labels.Halving, Labels.Telemetry), LabelCreate = HttpStatusCode.BadGateway };
        using var harness = new FakeGitHub.Harness(hub);

        await harness.Start();

        Assert.Single(hub.LabelWrites);
        Assert.EndsWith("halving, telemetry", (await StatusOf(harness.Loop)).LabelsFailing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALabelAnotherHarnessCreatedMeanwhileIsNoError()
    {
        var hub = new FakeGitHub
        {
            Known = Without(Labels.Telemetry),
            LabelCreate = HttpStatusCode.UnprocessableEntity,
            LabelRefusal = """{"message":"Validation Failed","errors":[{"resource":"Label","code":"already_exists","field":"name"}],"documentation_url":"https://docs.github.com/rest/issues/labels#create-a-label","status":"422"}""",
        };
        using var harness = new FakeGitHub.Harness(hub);

        await harness.Start();

        Assert.Single(hub.LabelWrites);
        Assert.Null((await StatusOf(harness.Loop)).LabelsFailing);
    }

    [Fact]
    public async Task ADebugStartNeitherReadsNorCreatesALabel()
    {
        var hub = new FakeGitHub { Known = [] };
        using var harness = new FakeGitHub.Harness(hub, new HarnessOptions { Machine = "box", Mode = HarnessMode.Debug, Repositories = [new RepositoryOptions { Name = FakeGitHub.Repo }] });

        await harness.Start();

        Assert.DoesNotContain(hub.Calls, c => c.Call.Contains("/labels", StringComparison.Ordinal));
    }
}
