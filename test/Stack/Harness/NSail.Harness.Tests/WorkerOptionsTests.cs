// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// What a workers configuration must say to start, and how a machine's Local changes a shared one.
public class WorkerOptionsTests
{
    static HarnessOptions Bind(params (string Key, string Value)[] settings)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => "Harness:" + s.Key, s => (string?)s.Value))
            .Build();
        var o = config.GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        o.Seats.TryAdd("builder", new AgentOptions { Signature = "Builder", PromptFile = "p.md" });
        return o;
    }

    static string Problem(params (string, string)[] settings)
    {
        return Assert.Throws<InvalidOperationException>(() => Worker.Compile(Bind(settings))).Message;
    }

    [Fact]
    public void AnUnknownTypeIsNamed()
    {
        Assert.Contains("Harness:Workers:x: no type Deploy", Problem(("Workers:x:Type", "Deploy")));
    }

    // A Release that presses nothing is a check: it needs its suite and its name, not a Workflow or Paths.
    [Fact]
    public void AReleaseWithNoWorkflowIsACheckThatNeedsItsSuite()
    {
        (string, string)[] check = [("Workers:i:Type", "Release"), ("Workers:i:Product", "Integration"), ("Workers:i:When:Schedule:Start", "0 2 * * *")];
        (string, string)[] build = [("Repositories:0:Name", "acme/app"), ("Repositories:0:Build:Solution", "S.sln"), ("Repositories:0:Build:Integration:0", "Acme.Data.Testing")];

        Assert.Contains("a Release needs a Workflow", Problem(check));
        Assert.Contains("it names none", Problem([.. check, ("Workers:i:Integration", "true")]));
        var worker = Assert.Single(Worker.Compile(Bind([.. check, .. build, ("Workers:i:Integration", "true")])));
        Assert.Equal("suite:integration", worker.Options.ReleaseKey);
    }

    [Fact]
    public void ACutNeedsAnotherReleaseWorkersSuiteByItsProduct()
    {
        (string, string)[] cut = [("Workers:r:Type", "Release"), ("Workers:r:Product", "Web"), ("Workers:r:Workflow", "release-web.yml"), ("Workers:r:Paths", "web.paths"), ("Workers:r:When:Schedule:Start", "0 2 * * *")];

        Assert.Contains("no Release worker has that Product", Problem([.. cut, ("Workers:r:Needs", "Integration")]));
        Assert.Contains("not its own", Problem([.. cut, ("Workers:r:Needs", "web")]));
    }

    static readonly (string, string)[] Cut =
    [
        ("Repositories:0:Name", "acme/app"), ("Repositories:0:Build:Solution", "S.sln"),
        ("Workers:r:Type", "Release"), ("Workers:r:Product", "Web"), ("Workers:r:Workflow", "release-web.yml"), ("Workers:r:Paths", "web.paths"),
        ("Workers:r:Suite", "test/{Product}.E2E/{Product}.E2E.csproj"), ("Workers:r:When:Schedule:Start", "0 2 * * *"),
    ];

    static readonly (string, string)[] Image =
    [
        ("Workers:r:Image:Project", "src/{Product}/Acme.{Product}.csproj"), ("Workers:r:Image:Dockerfile", "deploy/Dockerfile"), ("Workers:r:Image:Name", "registry.example/acme/{product}"),
    ];

    // A cut's image is whole or the start refuses it: what to publish, how to build it, what to call it.
    [Fact]
    public void AnImageNamesItsProjectItsDockerfileAndItsName()
    {
        Assert.Contains("an Image needs a Project", Problem([.. Cut, Image[1], Image[2]]));
        Assert.Contains("an Image needs a Dockerfile", Problem([.. Cut, Image[0], Image[2]]));
        Assert.Contains("an Image needs a Name", Problem([.. Cut, Image[0], Image[1]]));
        Assert.Contains("Image:Also:0 needs a Dockerfile and a Name", Problem([.. Cut, .. Image, ("Workers:r:Image:Also:0:Name", "registry.example/acme/agent")]));
        Assert.Contains("TokenFile needs a Host and a User", Problem([.. Cut, .. Image, ("Registry:TokenFile", "/run/keys/registry"), ("Registry:Host", "registry.example")]));

        var worker = Assert.Single(Worker.Compile(Bind([.. Cut, .. Image,
            ("Workers:r:Image:Args:VERSION", "{version}"), ("Workers:r:Image:Secrets:PACKAGES_TOKEN", "${file:/run/keys/packages}"),
            ("Workers:r:Image:Also:0:Name", "registry.example/acme/agent"), ("Workers:r:Image:Also:0:Dockerfile", "deploy/agent.Dockerfile"),
            ("Registry:TokenFile", "/run/keys/registry"), ("Registry:Host", "registry.example"), ("Registry:User", "acme-bot")])));
        var image = worker.Options.Image!;
        Assert.Equal(("deploy/Dockerfile", "{version}", "${file:/run/keys/packages}", "deploy/agent.Dockerfile"),
            (image.Dockerfile, image.Args["VERSION"], image.Secrets["PACKAGES_TOKEN"], Assert.Single(image.Also).Dockerfile));
    }

    // A check cuts nothing, so it ships no image; nor does a cut whose suite is the integration tests.
    [Fact]
    public void ACheckHasNoImage()
    {
        (string, string)[] integration = [("Repositories:0:Build:Integration:0", "Acme.Data.Testing"), ("Workers:r:Integration", "true")];

        Assert.Contains("a check cuts nothing", Problem([.. Cut.Where(s => s.Item1 is not ("Workers:r:Workflow" or "Workers:r:Paths")), .. Image]));
        Assert.Contains("a check cuts nothing", Problem([.. Cut.Where(s => s.Item1 != "Workers:r:Suite"), .. integration, .. Image]));
    }

    // A rehearsal is configuration read like a When's schedule: a bad one, or one on a worker that ships
    // nothing to rehearse for, stops the harness at start.
    [Fact]
    public void ARehearsalIsAReleaseThatShipsOwnAndABadOneIsNamed()
    {
        (string, string)[] check = [("Repositories:0:Name", "acme/app"), ("Repositories:0:Build:Solution", "S.sln"), ("Repositories:0:Build:Integration:0", "Acme.Data.Testing"),
            ("Workers:i:Type", "Release"), ("Workers:i:Product", "Integration"), ("Workers:i:Integration", "true"), ("Workers:i:When:Schedule:Start", "0 2 * * *")];

        var worker = Assert.Single(Worker.Compile(Bind([.. Cut, ("Workers:r:Rehearse:Start", "0 */4 * * *")])));
        Assert.Equal("0 */4 * * *", worker.Options.Rehearse?.Start);
        Assert.Contains("Harness:Workers:r:Rehearse: Schedule.Start \"every hour\" is not a cron expression", Problem([.. Cut, ("Workers:r:Rehearse:Start", "every hour")]));
        Assert.Contains("Schedule.TimeZone \"Mars/Olympus\" is not a time zone", Problem([.. Cut, ("Workers:r:Rehearse:Start", "0 */4 * * *"), ("Workers:r:Rehearse:TimeZone", "Mars/Olympus")]));
        Assert.Contains("a check runs its suite on main's head at each firing already — no Rehearse", Problem([.. check, ("Workers:i:Rehearse:Start", "0 */4 * * *")]));
        Assert.Contains("a Release with no Suite, Command or Integration cuts its head as it is — no suite to rehearse", Problem([.. Cut.Where(c => c.Item1 != "Workers:r:Suite"), ("Workers:r:Rehearse:Start", "0 */4 * * *")]));
        Assert.Contains("Packages cut on main's head with no branch — no Rehearse",Problem([.. Stack, ("Workers:s:Rehearse:Start", "0 */4 * * *")]));
        Assert.Contains("Rehearse is a Release's", Problem(("Workers:v:Type", "Verify"), ("Workers:v:Command", "v.sh"), ("Workers:v:Rehearse:Start", "0 */4 * * *")));
        Assert.Contains("a Release needs When.Schedule (its day's cut)", Problem([.. Cut.Where(c => c.Item1 != "Workers:r:When:Schedule:Start"), ("Workers:r:Rehearse:Start", "0 */4 * * *")]));
    }

    static readonly (string, string)[] Stack =
    [
        ("Repositories:0:Name", "acme/app"), ("Repositories:0:Build:Solution", "S.sln"),
        ("Repositories:1:Name", "acme/stack"), ("Repositories:1:Label", "area:stack"), ("Repositories:1:Build:Solution", "Stack.sln"),
        ("Workers:s:Type", "Release"), ("Workers:s:Product", "Stack"), ("Workers:s:Repository", "acme/stack"), ("Workers:s:TagPrefix", ""),
        ("Workers:s:Paths", "release.paths"), ("Workers:s:Suite", "Stack.sln"), ("Workers:s:When:Schedule:Start", "*/20 * * * *"),
        ("Workers:s:Packages:Pack", "Stack.sln"), ("Workers:s:Packages:Feed", "https://feed.example/index.json"),
    ];

    // A cut of packages ships what its suite built, on the repository it names: no workflow presses it.
    [Fact]
    public void PackagesArePackedFromTheSuitesBuild()
    {
        var worker = Assert.Single(Worker.Compile(Bind([.. Stack, ("Workers:s:Packages:Npm:0", "src/ui"), ("Repositories:1:Build:Npm:0", "build")])));
        Assert.Equal(("acme/stack", "", "src/ui"), (worker.Options.Repository, worker.Options.TagPrefixOf("Stack"), Assert.Single(worker.Options.Packages!.Npm)));
        Assert.Equal("web/", new WorkerOptions().TagPrefixOf("Web"));

        Assert.Contains("Packages needs a Pack", Problem([.. Stack.Where(s => s.Item1 != "Workers:s:Packages:Pack")]));
        Assert.Contains("Packages needs a Feed", Problem([.. Stack.Where(s => s.Item1 != "Workers:s:Packages:Feed")]));
        Assert.Contains("a Suite, and no Command", Problem([.. Stack.Where(s => s.Item1 != "Workers:s:Suite")]));
        Assert.Contains("a Suite, and no Command", Problem([.. Stack, ("Workers:s:Command", "make release")]));
        Assert.Contains("Repository acme/other is not one of Harness:Repositories", Problem([.. Stack.Where(s => s.Item1 != "Workers:s:Repository"), ("Workers:s:Repository", "acme/other")]));
        Assert.Contains("Packages are packed by the repository's Build", Problem([.. Stack.Where(s => s.Item1 != "Repositories:1:Build:Solution")]));
        Assert.Contains("an Image or Packages, one of them", Problem([.. Stack, ("Workers:s:Workflow", "release.yml"), ("Workers:s:Image:Project", "p.csproj"), ("Workers:s:Image:Dockerfile", "Dockerfile"), ("Workers:s:Image:Name", "registry.example/acme/stack")]));
        Assert.Contains("TokenFile needs a User", Problem([.. Stack, ("Registry:TokenFile", "/run/keys/registry")]));
        Assert.Contains("the repository's Build names no Npm", Problem([.. Stack, ("Workers:s:Packages:Npm:0", "src/ui")]));
    }

    // Only a check's green publishes, so a Publish beside a cut would be ignored: the start refuses it.
    [Fact]
    public void APublishIsOnlyACheckAndNamesItsBranchAndPath()
    {
        (string, string)[] publish = [("Workers:r:Publish:Branch", "map"), ("Workers:r:Publish:Path", "artifacts/map")];
        var check = Cut.Where(s => s.Item1 is not ("Workers:r:Workflow" or "Workers:r:Paths")).ToArray();

        Assert.Equal("map", Assert.Single(Worker.Compile(Bind([.. check, .. publish]))).Options.Publish!.Branch);
        Assert.Contains("a Publish is a check's output", Problem([.. Cut, .. publish]));
        Assert.Contains("a Publish is a check's output", Problem([.. Stack, ("Workers:s:Publish:Branch", "map"), ("Workers:s:Publish:Path", "artifacts/map")]));
        Assert.Contains("a Publish needs a Branch", Problem([.. check, publish[1]]));
        Assert.Contains("a Publish needs a Path", Problem([.. check, publish[0]]));
    }

    [Fact]
    public void AnAgentWorkerNeedsASeat()
    {
        Assert.Contains("needs a Seat", Problem(("Workers:dev:Type", "Develop")));
        Assert.Contains("no seat tim", Problem(("Workers:a:Type", "Analyze"), ("Workers:a:Seat", "tim")));
    }

    [Fact]
    public void AnEventTheTypeDoesNotHaveIsNamed()
    {
        Assert.Contains("has no such event", Problem(("Workers:dev:Type", "Develop"), ("Workers:dev:Seat", "builder"), ("Workers:dev:On:Clean:0:MoveTo", "Merged")));
    }

    [Fact]
    public void AWorkerOnItsOwnHasNoStoryToActOn()
    {
        Assert.Contains("no story to act on", Problem(("Workers:r:Type", "Release"), ("Workers:r:On:Failed:0:Comment", "x")));
        Assert.Contains("no story to act on", Problem(("Workers:v:Type", "Verify"), ("Workers:v:Target", "main"), ("Workers:v:On:Failed:0:Comment", "x")));
    }

    [Fact]
    public void AJobFiresItsOwnEventThenItsVerdictThenExecuted()
    {
        Assert.Equal(["Opened", "Succeeded", "Executed"], JobEvents.Fired(new JobOutcome("PR #1 opened", Event: "Opened")));
        Assert.Equal(["Failed", "Executed"], JobEvents.Fired(new JobOutcome("dead voyage", Failed: true)));
        Assert.Equal(["Findings", "Failed", "Executed"], JobEvents.Fired(new JobOutcome("fourth read", Event: "Findings", Failed: true)));
        // The quota wall and nothing to do are no story's doing: no event.
        Assert.Empty(JobEvents.Fired(new JobOutcome("quota", QuotaUntil: DateTimeOffset.UtcNow)));
        Assert.Empty(JobEvents.Fired(new JobOutcome("closed", Idle: true)));
    }

    [Fact]
    public void AWorkersActionsRunForWhatFiredInOrder()
    {
        var o = Bind(("Workers:dev:Type", "Develop"), ("Workers:dev:Seat", "builder"),
            ("Workers:dev:On:Executed:0:Comment", "done"),
            ("Workers:dev:On:Opened:0:AddLabel", "built"),
            ("Workers:dev:On:Failed:0:AddLabel", "sad"));
        var dev = Worker.Compile(o).Single();

        var actions = JobEvents.Actions(dev.On, new JobOutcome("PR #1 opened", Event: "Opened"));

        Assert.Equal(["Opened: AddLabel built", "Executed: Comment"], actions.Select(a => $"{a.Event}: {a.Action}"));
    }

    [Fact]
    public void AnActionDoesOneThing()
    {
        Assert.Contains("exactly one", Problem(("Workers:k:Type", "UpdateBoard"), ("Workers:k:On:Executed:0:MoveTo", "Ready"), ("Workers:k:On:Executed:0:Comment", "x")));
    }

    [Fact]
    public void AnUpdateBoardWithNothingToDoIsRefused()
    {
        Assert.Contains("does nothing", Problem(("Workers:k:Type", "UpdateBoard")));
    }

    [Fact]
    public void FilterValuesAreChecked()
    {
        Assert.Contains("Filter Pr", Problem(("Workers:k:Type", "UpdateBoard"), ("Workers:k:Filter:Pr", "maybe"), ("Workers:k:On:Executed:0:MoveTo", "Ready")));
        Assert.Contains("no state green", Problem(("Workers:k:Type", "UpdateBoard"), ("Workers:k:Filter:Checks", "red|green"), ("Workers:k:On:Executed:0:MoveTo", "Ready")));
        Assert.Contains("Title", Problem(("Workers:k:Type", "UpdateBoard"), ("Workers:k:Filter:Title", "("), ("Workers:k:On:Executed:0:MoveTo", "Ready")));
    }

    [Fact]
    public void ANamedConditionMustExist()
    {
        Assert.Contains("When uses cpu-free", Problem(("Workers:dev:Type", "Develop"), ("Workers:dev:Seat", "builder"), ("Workers:dev:When:Use:0", "cpu-free")));
    }

    [Fact]
    public void ALocalChangesOneWorkerByNameAndTurnsAnotherOff()
    {
        var shared = new Dictionary<string, string?>
        {
            ["Harness:Workers:develop:Type"] = "Develop",
            ["Harness:Workers:develop:Seat"] = "builder",
            ["Harness:Workers:develop:Priority"] = "90",
            ["Harness:Workers:review:Type"] = "Review",
            ["Harness:Workers:review:Seat"] = "builder",
            ["Harness:Workers:review:Priority"] = "40",
        };
        var local = new Dictionary<string, string?>
        {
            ["Harness:Workers:develop:Max"] = "1",
            ["Harness:Workers:review:Enabled"] = "false",
        };
        var o = new ConfigurationBuilder().AddInMemoryCollection(shared).AddInMemoryCollection(local).Build()
            .GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        o.Seats["builder"] = new AgentOptions { PromptFile = "p.md" };

        var workers = Worker.Compile(o);

        var develop = Assert.Single(workers);
        Assert.Equal(("develop", 1, 90), (develop.Name, develop.Options.Max, develop.Priority));
    }

    [Fact]
    public void AWorkersFilterLaysOverItsTypes()
    {
        var o = Bind(("Workers:round:Type", "Develop"), ("Workers:round:Seat", "builder"), ("Workers:round:Filter:Pr", "open"), ("Workers:round:Filter:Checks", "red"));

        var round = Worker.Compile(o).Single();

        Assert.Equal(("open", "red", "Ready"), (round.Filter.Pr, round.Filter.Checks, round.Filter.Status));
        Assert.False(round.TakesNew);
    }

    [Theory]
    [InlineData("Ready", "Ready", true)]
    [InlineData("Ready|In-Progress", "In-Progress", true)]
    [InlineData("!Closed", "Ready", true)]
    [InlineData("!Backlog|none", "-", false)]
    [InlineData("none", "-", true)]
    public void StatusTerms(string status, string stage, bool holds)
    {
        Assert.Equal(holds, Worker.StatusHolds(status, stage));
    }

    [Theory]
    [InlineData("ai", "ai,p1", true)]
    [InlineData("!ruling", "ai", true)]
    [InlineData("!ruling", "ruling", false)]
    [InlineData("ai|ai-dev", "ai-dev", true)]
    [InlineData("ai|ai-dev", "p1", false)]
    public void LabelTerms(string term, string labels, bool holds)
    {
        Assert.Equal(holds, Worker.LabelHolds(term, labels.Split(',').ToHashSet()));
    }

    [Fact]
    public void AWorkersMaxCapsItsJobsRunningAndPicked()
    {
        var plan = new[]
        {
            new WorkItem(WorkKind.Dev, 1, null, "rest", "rest", Worker: "develop"),
            new WorkItem(WorkKind.Dev, 2, null, "rest", "rest", Worker: "develop"),
            new WorkItem(WorkKind.Analyze, 3, null, "analyze", "analyze", Worker: "analyze"),
        };

        var picked = Capacity.Pick(plan, new Dictionary<Resource, int>(), new Limits(5, 2, 1),
            new Dictionary<string, int> { ["develop"] = 2 }, new Dictionary<string, int> { ["develop"] = 1 });

        Assert.Equal([1, 3], picked.Select(p => p.Story!.Value));
    }
}

public class EventDefaultsTests
{
    static List<string> Of(WorkKind kind, JobOutcome outcome)
    {
        return JobEvents.Actions(WorkerTypes.Of(kind)!.Defaults, outcome).Select(a => $"{a.Event}: {a.Action}").ToList();
    }

    // What the jobs used to write themselves, now each event's default: a job no worker planned ends the same.
    [Fact]
    public void TheJobsEndingsMoveTheStoryAsBefore()
    {
        Assert.Equal(["Ready: MoveTo Ready", "Ready: RemoveLabel stalled"], Of(WorkKind.Analyze, new JobOutcome("Ready", Event: "Ready")));
        Assert.Equal(["Split: MoveTo Backlog", "Split: RemoveLabel stalled"], Of(WorkKind.Analyze, new JobOutcome("split", Event: "Split")));
        Assert.Equal(["Elsewhere: MoveTo Backlog", "Elsewhere: RemoveLabel stalled"], Of(WorkKind.Analyze, new JobOutcome("elsewhere", Event: "Elsewhere")));
        Assert.Equal(["Ruling: AddLabel ruling", "Ruling: RemoveLabel stalled"], Of(WorkKind.Analyze, new JobOutcome("ruling", Event: "Ruling")));
        Assert.Equal(["Ruling: AddLabel ruling", "Ruling: MoveTo Analyze"], Of(WorkKind.Dev, new JobOutcome("ruling", Event: "Ruling")));
        Assert.Equal(["HandedOff: MoveTo Ready"], Of(WorkKind.Dev, new JobOutcome("handed off", Event: "HandedOff")));
        Assert.Equal(["Walled: AddLabel blocked", "Walled: MoveTo Backlog"], Of(WorkKind.Dev, new JobOutcome("a wall", Event: "Walled")));
        Assert.Equal(["Held: MoveTo Analyze"], Of(WorkKind.Dev, new JobOutcome("asks for a hand", Event: "Held")));
        Assert.Equal(["Held: MoveTo Analyze"], Of(WorkKind.Gate, new JobOutcome("red", Event: "Held")));
        Assert.Equal(["Landed: MoveTo Merged"], Of(WorkKind.Dev, new JobOutcome("landed", Event: "Landed")));
        Assert.Equal(["Opened: MoveTo Review"], Of(WorkKind.Dev, new JobOutcome("PR #1 opened", Event: "Opened")));
        Assert.Equal(["Pushed: MoveTo Review"], Of(WorkKind.Dev, new JobOutcome("pushed", Event: "Pushed")));
        Assert.Equal(["Answered: MoveTo Review"], Of(WorkKind.Dev, new JobOutcome("answered in words", Event: "Answered")));
        Assert.Equal(["Clean: MoveTo Merged", "Clean: RemoveLabel claimed,stalled"], Of(WorkKind.Review, new JobOutcome("landed", Event: "Clean")));
        Assert.Equal(["StillOpen: RemoveLabel claimed", "StillOpen: MoveTo Ready"], Of(WorkKind.Review, new JobOutcome("merged", Event: "StillOpen")));
        Assert.Equal(["Findings: MoveTo Ready"], Of(WorkKind.Review, new JobOutcome("findings", Event: "Findings")));
        Assert.Equal(["Ruling: AddLabel ruling", "Ruling: MoveTo Analyze"], Of(WorkKind.Review, new JobOutcome("ruling", Event: "Ruling")));
        // A fourth read stalls inside the job: no Findings event, so nothing sends it back to Ready.
        Assert.Empty(Of(WorkKind.Review, new JobOutcome("fourth read", Failed: true)));
    }

    [Fact]
    public void AWorkerReplacesAnEventWholeAndKeepsTheOthers()
    {
        var o = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Harness:Workers:review:Type"] = "Review",
            ["Harness:Workers:review:Seat"] = "v",
            ["Harness:Workers:review:On:Clean:0:MoveTo"] = "Done",
        }).Build().GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        o.Seats["v"] = new AgentOptions { PromptFile = "p.md" };

        var review = Worker.Compile(o).Single();

        Assert.Equal(["Clean: MoveTo Done"], JobEvents.Actions(review.On, new JobOutcome("landed", Event: "Clean")).Select(a => $"{a.Event}: {a.Action}"));
        Assert.Equal(["Findings: MoveTo Ready"], JobEvents.Actions(review.On, new JobOutcome("findings", Event: "Findings")).Select(a => $"{a.Event}: {a.Action}"));
    }
    [Fact]
    public void AnEmptyListInTheJsonLeavesTheEventWithNoAction()
    {
        var json = """{ "Harness": { "Workers": { "a": { "Type": "Analyze", "Seat": "builder", "On": { "Ready": [] } } } } }""";
        var config = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build();
        var o = config.GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        o.Seats.TryAdd("builder", new AgentOptions { Signature = "Builder", PromptFile = "p.md" });

        var analyze = Worker.Compile(o).Single();

        Assert.Empty(analyze.On["Ready"]);
    }

    [Fact]
    public void AnEndingSettlesOnlyWhereTheTypeMovesAndTheWorkerDoesNot()
    {
        var type = WorkerTypes.All["Analyze"];
        var manual = new Dictionary<string, IReadOnlyList<ActionOptions>>(type.Defaults) { ["Ready"] = [new ActionOptions { RemoveLabel = "stalled" }] };

        Assert.True(JobEvents.Settles(type, manual, new JobOutcome("Ready", Event: "Ready")));
        Assert.False(JobEvents.Settles(type, type.Defaults, new JobOutcome("Ready", Event: "Ready")));
        // The type moves nothing on a ruling: the hold keeps the story from the worker.
        Assert.False(JobEvents.Settles(type, manual, new JobOutcome("ruling", Event: "Ruling")));
        Assert.False(JobEvents.Settles(type, manual, new JobOutcome("quota", QuotaUntil: DateTimeOffset.UtcNow, Event: "Ready")));
    }

    [Fact]
    public void ASettledStoryWaitsForATouchPastTheBoardsSkew()
    {
        var at = DateTimeOffset.Parse("2026-11-16T10:00:00Z");

        Assert.False(HarnessLoop.Touched(at.AddSeconds(30), at));
        Assert.True(HarnessLoop.Touched(at + HarnessLoop.SettleSkew + TimeSpan.FromSeconds(1), at));
        Assert.True(HarnessLoop.Touched(null, at));
    }
}
