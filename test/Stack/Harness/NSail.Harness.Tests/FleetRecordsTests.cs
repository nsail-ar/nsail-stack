// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// A suite's record is the fleet's: a whole run publishes it on the remote, one ref per suite, and a PR's
// gate on any machine selects by each suite's newest, the fleet's or its own disk's, its worker running
// there or not. A pin's gate still runs by its own machine's records alone.
public sealed class FleetRecordsTests : IDisposable
{
    const string Repo = "acme/app";
    const string Optical = "test/Apps/Optical/NSail.Optical.E2E/NSail.Optical.E2E.csproj";

    readonly string _root = Directory.CreateTempSubdirectory().FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task AWholeRunGreenOrRedLeavesItsRecordOnTheRemote()
    {
        var remote = await Remote();
        var a = await Machine("a", remote);

        await ReleaseJob.Keep(a.Dir, a.Keeping("release-optical"), Optical, Map(a.Dir, ("NSail.Optical.E2E.Pages", 30)), Green, TextWriter.Null, CancellationToken.None);
        var green = Assert.Single((await Fleet(remote)).Records);
        Assert.Equal(Optical, green.Suite);
        Assert.Empty(green.Red);
        Assert.Equal(30, green.Classes["NSail.Optical.E2E.Pages"].Seconds);

        await ReleaseJob.Keep(a.Dir, a.Keeping("release-optical"), Optical, null, new ShellResult(1, "  Failed NSail.Optical.E2E.Pages.Opens [2 s]\n", TimedOut: false), TextWriter.Null, CancellationToken.None);
        var red = Assert.Single((await Fleet(remote)).Records);
        Assert.Equal(["NSail.Optical.E2E.Pages.Opens"], red.Red);
        Assert.True(red.At > green.At);
    }

    // Box A cut Optical; box B, its Optical worker off, gates a PR by A's record. Of two records of one
    // suite the newer wins, whichever machine wrote it. B's pin's gate does not read A's.
    [Fact]
    public async Task APrsGateSelectsByTheNewestRecordOfEachSuiteWhicheverMachineWroteIt()
    {
        var remote = await Remote();
        var a = await Machine("a", remote);
        var b = await Machine("b", remote);
        await ReleaseJob.Keep(a.Dir, a.Keeping("release-optical"), Optical, Map(a.Dir, ("NSail.Optical.E2E.Pages", 30)), Green, TextWriter.Null, CancellationToken.None);
        var options = Options(b.Root, enabled: false);

        var fleet = (await Fleet(remote)).Records;
        var read = Assert.Single(GateJob.Readable(options, SuiteRecords.Load(b.Root, Repo), fleet));
        Assert.Equal(30, read.Classes["NSail.Optical.E2E.Pages"].Seconds);
        Assert.Empty(GateJob.Readable(options, SuiteRecords.Load(b.Root, Repo), null));
        Assert.Equal(["Optical"], PinSuites.Skipped(Options(b.Root, enabled: true), Repo, command: false).Select(s => s.Product));

        var older = Record(DateTimeOffset.UtcNow.AddHours(-7), 10);
        var newer = Record(DateTimeOffset.UtcNow.AddHours(-1), 20);
        Assert.Equal(20, Seconds(GateJob.Readable(options, [older], [newer])));
        Assert.Equal(20, Seconds(GateJob.Readable(options, [newer], [older])));
    }

    [Fact]
    public async Task AFleetThatDoesNotReadLeavesTheDisksRecordAndNeitherNamesTheSuiteUnrecorded()
    {
        var b = await Machine("b", Path.Combine(_root, "nowhere.git"));
        var options = Options(b.Root, enabled: true);

        var (records, failure) = await FleetRecords.Read(b.Dir, Path.Combine(_root, "nowhere.git"), []);

        Assert.NotNull(failure);
        Assert.Empty(records);
        var disk = Record(DateTimeOffset.UtcNow, 15);
        Assert.Equal(15, Seconds(GateJob.Readable(options, [disk], records)));
        Assert.Empty(GateJob.Unrecorded(options, Repo, [disk]));
        Assert.Equal([Optical], GateJob.Unrecorded(options, Repo, GateJob.Readable(options, [], records)));
    }

    [Fact]
    public async Task TwoMachinesPublishingDifferentSuitesAtOnceLeaveBoth()
    {
        var remote = await Remote();
        var a = await Machine("a", remote);
        var b = await Machine("b", remote);

        await Task.WhenAll(
            ReleaseJob.Keep(a.Dir, a.Keeping("release-optical"), Optical, Map(a.Dir, ("NSail.Optical.E2E.Pages", 30)), Green, TextWriter.Null, CancellationToken.None),
            ReleaseJob.Keep(b.Dir, b.Keeping("release-site"), "test/Apps/Site/NSail.Site.E2E/NSail.Site.E2E.csproj", Map(b.Dir, ("NSail.Site.E2E.Home", 12)), Green, TextWriter.Null, CancellationToken.None));

        Assert.Equal(["release-optical", "release-site"], (await Fleet(remote)).Records.Select(r => r.Worker).Order(StringComparer.Ordinal));
    }

    // A run that wrote no map, on a machine with no record of its own, carries the fleet's last map: an
    // empty one would have every machine select nothing of the suite.
    [Fact]
    public async Task ARunWithNoMapCarriesTheFleetsLastMapAndTimes()
    {
        var remote = await Remote();
        var a = await Machine("a", remote);
        var b = await Machine("b", remote);
        await ReleaseJob.Keep(a.Dir, a.Keeping("integration"), null, null, Took, TextWriter.Null, CancellationToken.None);
        await ReleaseJob.Keep(a.Dir, a.Keeping("release-optical"), Optical, Map(a.Dir, ("NSail.Optical.E2E.Pages", 30)), Green, TextWriter.Null, CancellationToken.None);

        var plain = new ShellResult(0, "no summary\n", TimedOut: false);
        var browser = await ReleaseJob.Keep(b.Dir, b.Keeping("release-optical"), Optical, null, plain, TextWriter.Null, CancellationToken.None);
        var integration = await ReleaseJob.Keep(b.Dir, b.Keeping("integration"), null, null, plain, TextWriter.Null, CancellationToken.None);

        Assert.Equal(30, browser!.Classes["NSail.Optical.E2E.Pages"].Seconds);
        Assert.Equal(182, integration!.Projects["NSail.Optical.Web.Tests"]);
        Assert.Equal(30, (await Fleet(remote)).Records.Single(r => r.Worker == "release-optical").Classes["NSail.Optical.E2E.Pages"].Seconds);
    }

    [Fact]
    public async Task ARecordTheRemoteRefusesLeavesTheCutAsItWasAndItsLogSaysSo()
    {
        var a = await Machine("a", Path.Combine(_root, "nowhere.git"));
        var log = new StringWriter();

        var kept = await ReleaseJob.Keep(a.Dir, a.Keeping("release-optical"), Optical, Map(a.Dir, ("NSail.Optical.E2E.Pages", 30)), Green, log, CancellationToken.None);

        Assert.NotNull(kept);
        Assert.Single(SuiteRecords.Load(a.Root, Repo));
        Assert.Contains("release-optical's record was not published (", log.ToString());
    }

    [Fact]
    public async Task ARunThatEndedBeforeItsTestsPublishesNothing()
    {
        var remote = await Remote();
        var a = await Machine("a", remote);

        var kept = await ReleaseJob.Keep(a.Dir, a.Keeping("release-optical"), Optical, null, new ShellResult(1, "error: the build failed\n", TimedOut: false), TextWriter.Null, CancellationToken.None);

        Assert.Null(kept);
        Assert.Empty((await Fleet(remote)).Records);
        Assert.Empty(SuiteRecords.Load(a.Root, Repo));
    }

    // An endpoint the worker names, itself or through a named condition, that does not answer here.
    [Fact]
    public async Task ASuiteWhoseEndpointDoesNotAnswerIsOneThisMachineCannotRun()
    {
        using var open = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        open.Start();
        var answers = $"127.0.0.1:{((System.Net.IPEndPoint)open.LocalEndpoint).Port}";
        var closed = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        closed.Start();
        var silent = $"127.0.0.1:{((System.Net.IPEndPoint)closed.LocalEndpoint).Port}";
        closed.Stop();
        var options = new HarnessOptions { Conditions = { ["postgres"] = new WhenOptions { Reachable = [silent] } } };

        Assert.Null(await GateJob.Unable(options, new WorkerOptions { When = new WhenOptions { Reachable = [answers] } }, new HarnessTexts(), CancellationToken.None));
        Assert.Equal($"{silent} does not answer", await GateJob.Unable(options, new WorkerOptions { When = new WhenOptions { Use = ["postgres"] } }, new HarnessTexts(), CancellationToken.None));
    }

    // The integration projects' machine check follows the configured integration worker, whether a record
    // of its suite was read or not: a machine that never cut them is the one this check is for.
    [Fact]
    public async Task IntegrationProjectsWithNoRecordAreCheckedByTheConfiguredWorkersEndpoints()
    {
        var closed = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        closed.Start();
        var silent = $"127.0.0.1:{((System.Net.IPEndPoint)closed.LocalEndpoint).Port}";
        closed.Stop();
        var options = Options(Path.Combine(_root, "work"), enabled: true);
        options.Conditions["postgres"] = new WhenOptions { Reachable = [silent] };
        options.Workers["integration"].When = new WhenOptions { Use = ["postgres"] };

        Assert.Equal($"{silent} does not answer", await GateJob.IntegrationUnable(options, Repo, null, new HarnessTexts(), CancellationToken.None));
        Assert.Null(await GateJob.IntegrationUnable(options, "acme/other", null, new HarnessTexts(), CancellationToken.None));
        options.Workers["integration"].When = new WhenOptions();
        Assert.Null(await GateJob.IntegrationUnable(options, Repo, null, new HarnessTexts(), CancellationToken.None));
    }

    static readonly ShellResult Green = new(0, "Passed!  - Failed:     0, Passed:     4, Skipped:     0, Total:     4, Duration: 30 s - NSail.Optical.E2E.dll (net11.0)\n", TimedOut: false);

    static readonly ShellResult Took = new(0, "Passed!  - Failed:     0, Passed:    12, Skipped:     0, Total:    12, Duration: 3 m 2 s - NSail.Optical.Web.Tests.dll (net11.0)\n", TimedOut: false);

    static double Seconds(IReadOnlyList<SuiteRecord> records)
    {
        return Assert.Single(records).Classes.Values.Single().Seconds;
    }

    static SuiteRecord Record(DateTimeOffset at, double seconds)
    {
        return new SuiteRecord
        {
            Worker = "release-optical",
            Suite = Optical,
            Sha = "cafe1234",
            At = at,
            Classes = new Dictionary<string, SuiteClass> { ["NSail.Optical.E2E.Pages"] = new() { Seconds = seconds, Projects = ["NSail.Optical.Web"] } },
        };
    }

    static HarnessOptions Options(string workRoot, bool enabled)
    {
        return new HarnessOptions
        {
            WorkRoot = workRoot,
            Repositories = [new RepositoryOptions { Name = Repo }],
            Workers =
            {
                ["integration"] = new WorkerOptions { Type = "Release", Product = "Optical", Integration = true },
                ["release-optical"] = new WorkerOptions { Type = "Release", Product = "Optical", Suite = "test/Apps/{Product}/NSail.{Product}.E2E/NSail.{Product}.E2E.csproj", Enabled = enabled },
            },
        };
    }

    async Task<string> Remote()
    {
        var remote = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(remote);
        await Shell.Git(remote, "init", "-q", "--bare");
        return remote;
    }

    // What a third machine reads of the fleet's records.
    async Task<(IReadOnlyList<SuiteRecord> Records, string? Failure)> Fleet(string remote)
    {
        var reader = Path.Combine(_root, "reader");
        if (!Directory.Exists(reader))
        {
            Directory.CreateDirectory(reader);
            await Shell.Git(reader, "init", "-q");
        }
        return await FleetRecords.Read(reader, remote, []);
    }

    // A machine: its work root, and a checkout at a commit, as a cut's slot is.
    async Task<Box> Machine(string name, string remote)
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        var dir = Directory.CreateDirectory(Path.Combine(root, "slot-1")).FullName;
        await Shell.Git(dir, "init", "-q");
        await File.WriteAllTextAsync(Path.Combine(dir, "README.md"), name);
        await Shell.Git(dir, "add", "-A");
        await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "one");
        return new Box(Path.Combine(root, "work"), dir, remote);
    }

    static string Map(string dir, params (string Name, double Seconds)[] classes)
    {
        var file = Path.Combine(dir, $"suite-map-{Guid.NewGuid():N}.json");
        var entries = string.Join(",", classes.Select(c => $"\"{c.Name}\": {{ \"seconds\": {c.Seconds}, \"projects\": [\"NSail.Optical.Web\"] }}"));
        File.WriteAllText(file, $"{{ \"classes\": {{ {entries} }} }}");
        return file;
    }

    sealed record Box(string Root, string Dir, string Remote)
    {
        public ReleaseJob.Keeping Keeping(string worker)
        {
            return new ReleaseJob.Keeping(worker, Root, Repo, Remote, [], "t", "t@t");
        }
    }
}
