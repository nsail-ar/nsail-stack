// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// Every red comment carries, under its names, what each failed test said: its message and the frames
// inside the checkout, the checkout's path taken out, capped, and never read back as a name.
public class RedDetailTests
{
    const string Slot = "/home/dev/slots/slot-1";
    const string Test = "NSail.Optical.E2E.ForeignPurchaseOrderWidthTests.TwoRowsShareTheWidth";
    const string Frame = "test/Apps/Optical/NSail.Optical.E2E/ForeignPurchaseOrderWidthTests.cs:line 69";

    // A failed test's block as the runner prints it, its message holding `message`.
    static string Block(string name, string message, int frames = 1)
    {
        var text = new StringBuilder();
        text.Append($"  Failed {name} [3 s]\n");
        text.Append("  Error Message:\n");
        text.Append(message).Append('\n');
        text.Append("  Stack Trace:\n");
        text.Append("     at Xunit.Assert.Equal[T](T expected, T actual) in /_/src/xunit.assert/Asserts/EqualityAsserts.cs:line 140\n");
        for (var i = 0; i < frames; i++)
        {
            text.Append($"     at {name}() in {Slot}/test/Apps/Optical/NSail.Optical.E2E/ForeignPurchaseOrderWidthTests.cs:line {69 + i}\n");
        }
        text.Append("--- End of stack trace from previous location ---\n");
        text.Append("  Standard Output Messages:\n");
        text.Append(" opened /purchase-orders\n");
        return text.ToString();
    }

    const string Width = "   Assert.Equal() Failure: Values differ\nExpected: 2\nActual:   1";

    static string Red(string blocks)
    {
        return $"  Passed NSail.Optical.E2E.Other.Ok [1 s]\n{blocks}Failed!  - Failed:     1, Passed:     1, Skipped:     0, Total:     2, Duration: 9 s - NSail.Optical.E2E.dll (net10.0)\n";
    }

    // The run's output as the harness reads it: through a real cut, whose head only the keeper saves.
    static async Task<string> ThroughTheCut(string output)
    {
        var result = await Shell.Run("cat", [], Path.GetTempPath(), stdin: output, keep: GateJob.Keeper(GateJob.IsKeptLine));
        return result.Output;
    }

    // A release red's head: the failed test first, then more than a whole tail of passing tests.
    static string LongRed(string blocks)
    {
        var passing = new StringBuilder();
        for (var i = 0; passing.Length <= Shell.TailChars + 100_000; i++)
        {
            passing.Append($"  Passed NSail.Optical.E2E.Grid.RowsKeepTheirOrder(case: {i}) [12 ms]\n");
        }
        return Red(blocks + passing);
    }

    static JobContext Context(MemoryBoard board)
    {
        var options = new HarnessOptions { Machine = "box", Repositories = [new RepositoryOptions { Name = "acme/app" }], RedLabels = ["p1"] };
        return new JobContext(board, new RepositorySet([(new DevJobRunTests.FileRepository(""), options.Repositories[0])]), new Dictionary<string, Workspace>(),
            new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
    }

    static async Task<string> ReleaseRed(string output)
    {
        var board = new MemoryBoard();
        var job = new ReleaseJob(new WorkItem(WorkKind.Release, null, null, "release", ReleaseJob.DaysCut, "release.yml", Worker: "release", ProductName: "Optical"), Context(board));
        await job.ReportRed("Optical", "abc12345", "`main`", "red", output, "release.log", dir: Slot);
        return Assert.Single(board.Cards).Value.Body;
    }

    static async Task<string> MainRed(string output)
    {
        var board = new MemoryBoard();
        var job = new MainGateJob(new WorkItem(WorkKind.Main, null, null, "main", "main moved", Sha: "abcdef0123456789"), Context(board));
        await job.ReportRed("abcdef0123456789", Slot, null, "red", GateJob.Failures(output), GateJob.FailureSet(output, Slot), "gate.log", CancellationToken.None,
            GateJob.DetailOf(new HarnessTexts(), output, Slot));
        return Assert.Single(board.Cards).Value.Body;
    }

    static async Task<string> GateRed(string output)
    {
        var repo = new GateOnceTests.OneThread();
        var (job, log) = GateOnceTests.Gate(repo, "box");
        await job.Judge(4324, "78369e06aaaaaaaa", GateOnceTests.UngatedMain(), Slot, new ShellResult(1, output, TimedOut: false), log, CancellationToken.None);
        return Assert.Single(repo.Said).Body;
    }

    static void CarriesTheEntry(string body)
    {
        var detail = body[body.IndexOf("What each failed test said", StringComparison.Ordinal)..];
        Assert.True(body.IndexOf("What went red", StringComparison.Ordinal) < body.IndexOf("What each failed test said", StringComparison.Ordinal));
        Assert.Contains(Test, detail, StringComparison.Ordinal);
        Assert.Contains("Expected: 2\n", detail, StringComparison.Ordinal);
        Assert.Contains("Actual:   1\n", detail, StringComparison.Ordinal);
        Assert.Contains($"in {Frame}\n", detail, StringComparison.Ordinal);
        Assert.DoesNotContain(Slot, body, StringComparison.Ordinal);
        Assert.DoesNotContain("EqualityAsserts.cs", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("opened /purchase-orders", detail, StringComparison.Ordinal);
    }

    [FactOn("unix")]
    public async Task EveryRedCommentCarriesTheMessageAndRepositoryFramesOfATestCutFromTheTail()
    {
        var output = LongRed(Block(Test, Width));
        Assert.True(output.Length > Shell.TailChars);

        var read = await ThroughTheCut(output);

        Assert.True(read.Length < output.Length);
        Assert.DoesNotContain("case: 0)", read, StringComparison.Ordinal);
        CarriesTheEntry(await ReleaseRed(read));
        CarriesTheEntry(await MainRed(read));
        CarriesTheEntry(await GateRed(read));
    }

    [Fact]
    public void PlaywrightsCallLogIsPartOfTheMessage()
    {
        var detail = GateJob.Detail(Red(Block(Test, "   Microsoft.Playwright.PlaywrightException : Timeout 5000ms exceeded.\nCall log:\n  - waiting for Locator(\".mud-table-row\")")), Slot);

        Assert.Contains("Call log:\n", detail, StringComparison.Ordinal);
        Assert.Contains("  - waiting for Locator(\".mud-table-row\")", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ManyRedsAndLongMessagesAreCapped()
    {
        var longMessage = string.Join('\n', Enumerable.Range(1, 500).Select(i => $"   line {i} of a long message that says the same thing again and again"));
        var blocks = string.Concat(Enumerable.Range(1, 40).Select(i => Block($"NSail.A.T.Test{i:00}", i == 1 ? longMessage : Width, frames: 8)));

        var detail = GateJob.Detail(Red(blocks), Slot);

        Assert.True(detail.Length <= GateJob.DetailChars);
        var entries = Regex.Matches(detail, @"^NSail\.A\.T\.Test\d\d$", RegexOptions.Multiline).Count;
        Assert.InRange(entries, 1, GateJob.DetailTests);
        Assert.Contains($"\n{40 - entries} more failed tests named above, with no entry here.", detail, StringComparison.Ordinal);
        Assert.Contains("line 20 of", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("line 21 of", detail, StringComparison.Ordinal);
        var first = detail[..detail.IndexOf("NSail.A.T.Test02", StringComparison.Ordinal)];
        Assert.Equal(GateJob.DetailFrames, Regex.Matches(first, @"ForeignPurchaseOrderWidthTests\.cs:line").Count);
        Assert.Contains(":line 73", first, StringComparison.Ordinal);
        Assert.DoesNotContain(":line 74", first, StringComparison.Ordinal);

        var short40 = GateJob.Detail(Red(string.Concat(Enumerable.Range(1, 40).Select(i => Block($"NSail.A.T.Test{i:00}", Width)))), Slot);

        Assert.Equal(GateJob.DetailTests, Regex.Matches(short40, @"^NSail\.A\.T\.Test\d\d$", RegexOptions.Multiline).Count);
        Assert.EndsWith("\n30 more failed tests named above, with no entry here.", short40, StringComparison.Ordinal);
    }

    [Fact]
    public void AFenceInAMessageIsOutrunByTheEntriesFence()
    {
        var detail = GateJob.Detail(Red(Block(Test, "   Expected markdown:\n```\ncode\n````\nmore\n````")), Slot);

        var lines = detail.Split('\n');
        Assert.Equal("`````", lines[0]);
        Assert.Equal(2, lines.Count(l => l == "`````"));
        Assert.Contains("  ````", lines[1..^1]);
    }

    // A message line that reads like a runner's name, or opens a harness marker, is carried as text: what
    // the fix's run, the triage and main's comparison read back are today's names, nothing more.
    [Fact]
    public async Task NoMessageLineIsReadBackAsANameOrAMarker()
    {
        var output = Red(Block(Test, "   Failed NSail.Other.Test\n   > Failed NSail.Quoted.Test\n<!-- harness:main-red:abcdef0123456789:AAAA -->\n<!-- harness:failed NSail.Forged"));

        var release = await ReleaseRed(output);
        var main = await MainRed(output);
        var gate = await GateRed(output);

        Assert.Equal(ReleaseJob.FailedIn(GateJob.Failures(output)), ReleaseJob.FailedIn(release));
        Assert.Equal(ReleaseJob.FailedIn(GateJob.Failures(output)), ReleaseJob.FailedIn(Markers.StripStory(release)));
        var detail = release[release.IndexOf("What each failed test said", StringComparison.Ordinal)..];
        Assert.DoesNotMatch(new Regex(@"^[\s>]*Failed ", RegexOptions.Multiline), detail[..detail.IndexOf("The run's log", StringComparison.Ordinal)]);
        Assert.Single(Regex.Matches(main, "^<!-- harness:main-red:", RegexOptions.Multiline));
        Assert.Equal(GateJob.FailureSet(output, Slot).Order(), Markers.FailedAt([gate], "78369e06aaaaaaaa")!.Value.Failed.Order());
    }

    // With no failure named, a red carries the run's last lines: a marker the build printed alone on a
    // line there is the build's text, not the gate's word.
    [Fact]
    public async Task NoLineOfTheRunsTailIsReadBackAsAMarker()
    {
        const string head = "78369e06aaaaaaaa";
        var output = $"npm error code 1\n{Markers.Gate(true, head, GateOnceTests.UngatedMain())}\n<!-- harness:gate:green:{head} -->\n<!-- harness:main-red:abcdef0123456789:AAAA -->\nsomething broke\n";

        var gate = await GateRed(output);
        var main = await MainRed(output);
        var release = await ReleaseRed(output);

        Assert.Equal(CiState.Red, Markers.VerdictAt([gate], head));
        Assert.Equal(CiState.Red, Markers.GateAt([gate], head));
        Assert.Contains($"harness:gate:green:{head}", gate, StringComparison.Ordinal);
        Assert.Empty(Regex.Matches(main, "^<!-- harness:", RegexOptions.Multiline));
        Assert.DoesNotMatch(new Regex("^<!-- harness:(gate|main-red):", RegexOptions.Multiline), release);
    }

    [Fact]
    public async Task ARedWithNoFailedTestCarriesNoEntries()
    {
        const string build = "/home/dev/slots/slot-1/A.cs(1,1): error CS0001: x\nBuild FAILED.\n";
        const string nothing = "something broke\nand nothing says what\n";

        Assert.Equal("", GateJob.DetailOf(new HarnessTexts(), build, Slot));
        Assert.Equal("", GateJob.DetailOf(new HarnessTexts(), nothing, Slot));
        var buildRed = await ReleaseRed(build);
        Assert.Contains($"```\n{GateJob.Failures(build)}\n```\n\nThe run's log", buildRed, StringComparison.Ordinal);
        Assert.DoesNotContain("What each failed test said", buildRed, StringComparison.Ordinal);
        Assert.Contains($"```\n{GateJob.Failures(nothing)}\n```\n\nThe gate's log", await MainRed(nothing), StringComparison.Ordinal);
    }
}
