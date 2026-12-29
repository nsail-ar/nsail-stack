// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

public class ShellTests
{
    [FactOn("unix")]
    public async Task AChildThatNeverReadsStdinIsKilledByTheTimeout()
    {
        var big = new string('x', 4 * 1024 * 1024);

        var started = DateTime.UtcNow;
        var result = await Shell.Run("sleep", ["60"], Path.GetTempPath(), timeout: TimeSpan.FromSeconds(1), stdin: big);

        Assert.True(result.TimedOut);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(30));
    }

    [FactOn("unix")]
    public async Task ATokenCancelsAStdinWriteTheChildNeverReads()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Shell.Run("sleep", ["60"], Path.GetTempPath(), stdin: new string('x', 4 * 1024 * 1024), ct: cts.Token));
    }

    [Fact]
    public async Task AParsedReadGetsStdoutAloneAndTheWarningStaysInError()
    {
        var (file, args) = OperatingSystem.IsWindows()
            ? ("cmd", new[] { "/c", "echo warning: x 1>&2 & echo 7" })
            : ("sh", ["-c", "echo 'warning: x' >&2; echo 7"]);
        var log = new StringWriter();

        var result = await Shell.Run(file, args, Path.GetTempPath(), log: log, stdoutOnly: true);

        Assert.Equal(7, int.Parse(result.Output.Trim(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("warning: x", result.Error, StringComparison.Ordinal);
        Assert.Contains("warning: x", log.ToString(), StringComparison.Ordinal);
    }

    [FactOn("unix")]
    public async Task OnlyABoundedTailOfALongOutputComesBack()
    {
        var log = new StringWriter();

        var result = await Shell.Run("seq", ["1", "20000"], Path.GetTempPath(), log: log, tailChars: 1000);

        Assert.True(result.Output.Length < 1200);
        Assert.EndsWith("20000" + Environment.NewLine, result.Output);
        Assert.Contains("1" + Environment.NewLine, log.ToString());
        Assert.Contains("19999", log.ToString());
    }

    [FactOn("unix")]
    public async Task LinesTheCallerKeepSurviveTheCutOfTheHead()
    {
        var result = await Shell.Run("seq", ["1", "20000"], Path.GetTempPath(), tailChars: 1000, keep: l => l == "7" || l == "19999");

        var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("7", lines[0]);
        Assert.Contains("19999", lines);
        Assert.Equal("20000", lines[^1]);
    }

    [Fact]
    public async Task AProgramOnNoPathEntryStillFailsToStart()
    {
        const string missing = "nsail-no-such-program";

        if (OperatingSystem.IsLinux())
        {
            // On Linux the start is setsid's, which reports the missing program in its exit.
            var result = await Shell.Run(missing, [], Path.GetTempPath());

            Assert.Equal(127, result.ExitCode);
            Assert.Contains(missing, result.Output, StringComparison.Ordinal);
        }
        else
        {
            await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => Shell.Run(missing, [], Path.GetTempPath()));
        }
    }

    [Fact]
    public void StreamSignalsAreRecognisedWhole()
    {
        Assert.True(NSail.Harness.Claude.StreamSignals.IsSignal("{\"type\":\"rate_limit_event\"}"));
        Assert.False(NSail.Harness.Claude.StreamSignals.IsSignal("plain hit your weekly limit"));
    }

    [Fact]
    public void GateFailureLinesAreKept()
    {
        Assert.True(Jobs.GateJob.IsFailureLine("  Failed Foo.Bar [2 ms]"));
        Assert.False(Jobs.GateJob.IsFailureLine("  Passed Foo.Bar [2 ms]"));
    }

    [FactOn("unix")]
    public async Task AShortOutputComesBackWhole()
    {
        var result = await Shell.Run("sh", ["-c", "echo a; echo b >&2"], Path.GetTempPath());

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("a", result.Output);
        Assert.Contains("b", result.Output);
    }

    [Fact]
    public async Task ALogThatCannotBeWrittenCostsTheLogNeverTheRun()
    {
        var (file, args) = OperatingSystem.IsWindows()
            ? ("cmd", new[] { "/c", "echo a & echo b 1>&2" })
            : ("sh", ["-c", "echo a; echo b >&2"]);

        var disk = new FullDisk();

        var result = await Shell.Run(file, args, Path.GetTempPath(), log: disk);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("a", result.Output, StringComparison.Ordinal);
        Assert.Contains("b", result.Output, StringComparison.Ordinal);
        Assert.Contains("No space left on device", result.LogFault, StringComparison.Ordinal);
        Assert.Equal(1, disk.Writes);
    }

    sealed class FullDisk : TextWriter
    {
        int _writes;

        // How many times the run tried to write or flush it.
        public int Writes => _writes;

        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

        public override void Write(char value)
        {
            Interlocked.Increment(ref _writes);
            throw new IOException("No space left on device");
        }

        public override void Flush()
        {
            Interlocked.Increment(ref _writes);
            throw new IOException("No space left on device");
        }
    }

    [FactOn("unix")]
    public async Task AStdinTheChildReadsIsDelivered()
    {
        var result = await Shell.Run("cat", [], Path.GetTempPath(), stdin: "hello");

        Assert.Contains("hello", result.Output);
    }
}

// The process's current directory is the whole process's: nothing else runs while one is removed.
[CollectionDefinition(nameof(CurrentDirectory), DisableParallelization = true)]
public sealed class CurrentDirectory;

[Collection(nameof(CurrentDirectory))]
public class ShellWithoutCurrentDirectoryTests
{
    [FactOn("unix")]
    public async Task AChildStartsInItsWorkDirWhenTheProcessCurrentDirectoryIsGone()
    {
        var repo = Directory.CreateTempSubdirectory("nsail-shell-repo-").FullName;
        var gone = Directory.CreateTempSubdirectory("nsail-shell-cwd-").FullName;
        var before = Directory.GetCurrentDirectory();
        try
        {
            await Shell.Git(repo, "init", "-q");
            var expected = (await Shell.Run("pwd", [], repo)).Output.Trim();
            Directory.SetCurrentDirectory(gone);
            Directory.Delete(gone);

            var inside = await Shell.Run("git", ["rev-parse", "--is-inside-work-tree"], repo);
            var pwd = await Shell.Run("pwd", [], repo);

            Assert.Equal(0, inside.ExitCode);
            Assert.Equal("true", inside.Output.Trim());
            Assert.Equal(expected, pwd.Output.Trim());
        }
        finally
        {
            Directory.SetCurrentDirectory(before);
            Directory.Delete(repo, recursive: true);
        }
    }
}
