// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Agents;
using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A gate's green is of the main it merged: a head whose main has since changed what it changes or
// builds on is gated again before it merges, and one whose main moved elsewhere lands as it is.
public sealed class GateLapseTests : IDisposable
{
    const string Solution = "S.slnx";
    const string Kit = "src/Kit/Kit.csproj";
    const string Other = "src/Other/Other.csproj";
    const string App = "src/App/App.csproj";
    const string Branch = "story/app-1";

    readonly string _root = Directory.CreateTempSubdirectory("lapse").FullName;

    static BuildOptions Build => new() { Solution = Solution, Roots = ["src", "test"] };

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    [Fact]
    public void ALapseTakesTheGreenAndANewVerdictStandsAfterIt()
    {
        string[] green = [Markers.Gate(true, "abc", "111")];
        string[] lapsed = [.. green, Markers.GateLapsed("abc", "222")];

        Assert.Equal(CiState.Green, Markers.GateAt(green, "abc"));
        Assert.Equal("111", Markers.GatedOn(green, "abc"));
        Assert.Null(Markers.GateAt(lapsed, "abc"));
        Assert.Null(Markers.VerdictAt(lapsed, "abc"));
        Assert.Null(Markers.GatedOn(lapsed, "abc"));
        Assert.Equal(CiState.Green, Markers.GateAt([.. lapsed, Markers.Gate(true, "abc", "222")], "abc"));
        Assert.Equal("222", Markers.GatedOn([.. lapsed, Markers.Gate(true, "abc", "222")], "abc"));
        Assert.Equal(CiState.Red, Markers.VerdictAt([.. lapsed, Markers.Gate(false, "abc")], "abc"));
        Assert.Equal(CiState.Green, Markers.GateAt([.. green, Markers.Gate(false, "abc")], "abc"));
    }

    [Fact]
    public void AGreenThatNamesNoMainNeverLapses()
    {
        Assert.Equal(CiState.Green, Markers.GateAt([Markers.Gate(true, "abc")], "abc"));
        Assert.Null(Markers.GatedOn([Markers.Gate(true, "abc")], "abc"));
    }

    [Theory]
    [InlineData("src/Kit/Thing.cs", "src/Kit/More.cs", true)]
    [InlineData("src/App/Page.cs", "src/Kit/Thing.cs", true)]
    [InlineData("src/Kit/Thing.cs", "src/App/Page.cs", true)]
    [InlineData("src/Kit/Thing.cs", "src/Other/Else.cs", false)]
    [InlineData("src/Kit/Thing.cs", "docs/guide.md", false)]
    [InlineData("src/Kit/Thing.cs", "Directory.Build.props", null)]
    public async Task AHeadAndMainMeetWhereOneChangedWhatTheOtherChangedOrBuildsOn(string own, string mains, bool? meets)
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, own);
        var main = await Move(origin, mains);
        await Shell.Git(origin, "checkout", "-q", "--detach", sha);
        await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "merge", "--no-edit", "-q", main);

        Assert.Equal(meets, await new DotNetBuilder(Build, 4).Meets(origin, gated, main));
    }

    [Fact]
    public async Task ACleanReadWhoseMainMovedUnderItsGateIsApprovedAndGatedAgain()
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        var main = await Move(origin, "src/Kit/More.cs");
        var (job, repo, board, workspace) = Arrange(origin, sha, gated);

        var ending = await Decide(job, workspace, sha);

        Assert.Equal("Approved", ending.Event);
        Assert.Empty(repo.Merges);
        Assert.Contains(repo.Said, s => s.Body.Contains(Markers.GateLapsed(sha, main), StringComparison.Ordinal));
        Assert.Contains(repo.Said, s => s.Body.Contains($"harness:review:approved:{sha}", StringComparison.Ordinal));
        Assert.Contains((sha, Markers.GateContext, "pending"), repo.Statuses);
        Assert.Null(Markers.GateAt(repo.Said.Select(s => s.Body), sha));
        Assert.Contains(board.Cards[1].Comments, c => c.Body.Contains("gated again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACleanReadWhoseMainMovedElsewhereLands()
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        await Move(origin, "src/Other/Else.cs");
        var (job, repo, _, workspace) = Arrange(origin, sha, gated);

        var ending = await Decide(job, workspace, sha);

        Assert.Equal("Clean", ending.Event);
        Assert.Equal([7], repo.Merges);
        Assert.DoesNotContain(repo.Said, s => s.Body.Contains("harness:gate:lapsed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnApprovedHeadLandsWithNoSecondReadOnceItsNewGreenStands()
    {
        var origin = await Origin();
        var gated = await Head(origin);
        var sha = await Work(origin, "src/Kit/Thing.cs");
        var main = await Move(origin, "src/Kit/More.cs");
        var (job, repo, _, _) = Arrange(origin, sha, gated);
        repo.Before.Add(Note($"read\n\n<!-- harness:review:approved:{sha} -->"));

        var lapsed = await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.True(lapsed.Idle);
        Assert.Empty(repo.Merges);
        Assert.Contains(repo.Said, s => s.Body.Contains(Markers.GateLapsed(sha, main), StringComparison.Ordinal));

        repo.Said.Add((7, Markers.Gate(true, sha, main)));
        await job.Run(1, Path.Combine(_root, "log.txt"), CancellationToken.None);

        Assert.Equal([7], repo.Merges);
    }

    sealed class Repo(string remote, string sha) : DevJobRunTests.FileRepository(remote)
    {
        public List<PrNote> Before { get; } = [];

        public List<int> Merges { get; } = [];

        public List<(string Sha, string Context, string State)> Statuses { get; } = [];

        public override Task<string> Login(CancellationToken ct = default)
        {
            return Task.FromResult("bot");
        }

        public override Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<PrNote>>([.. Before, .. Said.Select(s => new PrNote(DateTimeOffset.UtcNow, s.Body, "bot"))]);
        }

        public override Task<PullRequest> Pr(int number, CancellationToken ct = default)
        {
            return Task.FromResult(new PullRequest(number, "a story", true, Branch, sha, false));
        }

        public override Task Merge(int pr, string sha, CancellationToken ct = default)
        {
            Merges.Add(pr);
            return Task.CompletedTask;
        }

        public override Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
        {
            Statuses.Add((sha, context, state));
            return Task.CompletedTask;
        }
    }

    static PrNote Note(string body)
    {
        return new PrNote(DateTimeOffset.UtcNow, body, "bot");
    }

    // A reviewer that merges, a gate that judges, and a head green on the main it was gated on.
    (ReviewJob Job, Repo Repo, MemoryBoard Board, Workspace Workspace) Arrange(string origin, string sha, string gated)
    {
        var options = new HarnessOptions
        {
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app", Build = Build }],
            Seats = { ["vigia"] = new AgentOptions { Signature = "— Vigía", Model = "m", Prompt = "review" } },
            Workers =
            {
                ["review"] = new WorkerOptions { Type = "Review", Seat = "vigia" },
                ["verify-pr"] = new WorkerOptions { Type = "Verify" },
            },
        };
        var repo = new Repo(origin, sha);
        repo.Before.Add(Note(Markers.Gate(true, sha, gated)));
        var board = new MemoryBoard();
        board.Add(1, title: "a story", stage: Stages.InProgress, labels: [Labels.Review, Labels.Claimed]);
        var workspace = new Workspace(Path.Combine(_root, "ws"), repo.CloneUrl, null, 1, "Gru", "gru@example.com");
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            new DevJobRunTests.NoSeat(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
        var job = new ReviewJob(new WorkItem(WorkKind.Review, 1, 7, "rest", "rest", Worker: "review"), ctx, new JobHistory(Path.Combine(_root, "history")));
        return (job, repo, board, workspace);
    }

    // The clean verdict, read in the slot the reviewer read the head in.
    static async Task<Ending> Decide(ReviewJob job, Workspace workspace, string sha)
    {
        var dir = await workspace.Prepare(1, sha);
        var file = Path.Combine(dir, ".review.md");
        await File.WriteAllTextAsync(file, "VERDICT: clean\nAll good.");
        return await job.Decide(7, 1, sha, Branch, file, new AgentResult(0, false, null, false, null), new DevJobRunTests.Lines().CreateLogger("t"), CancellationToken.None);
    }

    // Two kits and an app over both, on main.
    async Task<string> Origin()
    {
        var dir = Path.Combine(_root, "origin");
        Write(dir, Solution, $"<Solution>{string.Concat(new[] { Kit, Other, App }.Select(p => $"<Project Path=\"{p}\" />"))}</Solution>");
        Write(dir, Kit, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        Write(dir, "src/Kit/Thing.cs", "class Thing {}");
        Write(dir, Other, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        Write(dir, "src/Other/Else.cs", "class Else {}");
        Write(dir, App, "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"..\\Kit\\Kit.csproj\" /><ProjectReference Include=\"..\\Other\\Other.csproj\" /></ItemGroup></Project>");
        Write(dir, "src/App/Page.cs", "class Page {}");
        Write(dir, "docs/guide.md", "# Guide");
        await Shell.Git(dir, "init", "-q", "-b", "main");
        await Commit(dir, "base");
        return dir;
    }

    // The story's branch with one file changed, and the origin back on main.
    static async Task<string> Work(string origin, string file)
    {
        await Shell.Git(origin, "checkout", "-q", "-b", Branch);
        Write(origin, file, "// the story's");
        await Commit(origin, "the story");
        var sha = await Head(origin);
        await Shell.Git(origin, "checkout", "-q", "main");
        return sha;
    }

    // Main moved by one file.
    static async Task<string> Move(string origin, string file)
    {
        Write(origin, file, "// main's");
        await Commit(origin, "main moves");
        return await Head(origin);
    }

    static async Task<string> Head(string dir)
    {
        return (await Shell.Git(dir, "rev-parse", "HEAD")).Trim();
    }

    static async Task Commit(string dir, string message)
    {
        await Shell.Git(dir, "add", ".");
        await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message);
    }

    static void Write(string dir, string path, string text)
    {
        var full = Path.Combine(dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }
}
