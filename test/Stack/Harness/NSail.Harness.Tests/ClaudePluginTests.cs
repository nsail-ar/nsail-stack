// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Agents;
using NSail.Harness.Claude;

namespace NSail.Harness.Tests;

// A seat without its doctrine never starts; one that ran ends as its stream and its exit say.
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public class ClaudePluginTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-claude-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    // A stand-in `claude` that records each call and fails the ones whose arguments contain `failing`,
    // saying why on its last line.
    ClaudeAgent Agent(string failing, out string calls)
    {
        Directory.CreateDirectory(_root);
        calls = Path.Combine(_root, "calls.txt");
        var script = Path.Combine(_root, "claude");
        Executable.Write(script, $"#!/bin/sh\necho \"$*\" >> '{calls}'\ncase \"$*\" in *{failing}*) echo 'source path does not exist'; exit 3;; -p*) cat >/dev/null;; esac\nexit 0\n");
        return new ClaudeAgent(new ClaudeOptions { Command = script, Plugins = ["nsail-stack@market", "nsail-crew@market"] }, Path.Combine(_root, "config"));
    }

    AgentRun Run()
    {
        var dir = Path.Combine(_root, "slot");
        Directory.CreateDirectory(dir);
        return new AgentRun("go", dir, "m", AgentAccess.Builder, 1, TimeSpan.FromMinutes(1), new Dictionary<string, string>(), Path.Combine(_root, "log.txt"), Marketplace: "/doctrine");
    }

    [FactOn("linux")]
    public async Task AFailedPluginInstallStopsTheJobBeforeTheAgentAndNamesThePlugin()
    {
        var agent = Agent("nsail-crew", out var calls);

        var broke = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.Run(Run(), CancellationToken.None));

        Assert.Equal("plugin nsail-crew@market did not install (exit 3: source path does not exist); the agent was not started", broke.Message);
        Assert.Contains("nsail-crew@market did not install", File.ReadAllText(Path.Combine(_root, "log.txt")));
        var lines = File.ReadAllLines(calls);
        Assert.DoesNotContain(lines, l => l.StartsWith("-p"));
        Assert.Equal(3, lines.Length);
    }

    [FactOn("linux")]
    public async Task AFailedMarketplaceAddStopsTheJobBeforeAnyInstall()
    {
        var agent = Agent("marketplace", out var calls);

        var broke = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.Run(Run(), CancellationToken.None));

        Assert.Equal("marketplace /doctrine was not added (exit 3: source path does not exist); the agent was not started", broke.Message);
        Assert.Single(File.ReadAllLines(calls));
    }

    // A stand-in `claude` whose run prints this stream and exits so.
    ClaudeAgent Ending(string stream, int exit)
    {
        Directory.CreateDirectory(_root);
        var script = Path.Combine(_root, "claude");
        Executable.Write(script, $"#!/bin/sh\ncat >/dev/null\ncat <<'STREAM'\n{stream}\nSTREAM\nexit {exit}\n");
        return new ClaudeAgent(new ClaudeOptions { Command = script }, Path.Combine(_root, "config"));
    }

    [FactOn("linux")]
    public async Task ASeatKilledBeforeItsResultLineEndsAsItsAgentNeverAnswering()
    {
        var agent = Ending("""{"type":"assistant","message":{"content":[{"type":"text","text":"reading the story"}]}}""", 137);

        var result = await agent.Run(Run(), CancellationToken.None);

        Assert.Equal(137, result.ExitCode);
        Assert.Equal(new AgentApiFailure(null, 137), result.ApiFailure);
    }

    [FactOn("linux")]
    public async Task ASeatThatFailedWithItsResultWrittenIsNoProvidersFailure()
    {
        var agent = Ending("""{"type":"result","is_error":true,"terminal_reason":"max_turns","api_error_status":null}""", 1);

        var result = await agent.Run(Run(), CancellationToken.None);

        Assert.Equal(1, result.ExitCode);
        Assert.Null(result.ApiFailure);
    }

    // A request the API refuses is an answer: the run is the seat's own from the first, never the provider's to send again.
    [FactOn("linux")]
    public async Task ASeatWhoseRequestTheApiRefusedIsNoProvidersFailure()
    {
        foreach (var status in new[] { 400, 413, 422 })
        {
            var agent = Ending($$"""{"type":"result","is_error":true,"terminal_reason":"api_error","api_error_status":{{status}}}""", 1);

            var result = await agent.Run(Run(), CancellationToken.None);

            Assert.Equal(1, result.ExitCode);
            Assert.Null(result.ApiFailure);
        }
    }

    [FactOn("linux")]
    public async Task WhenEveryInstallSucceedsTheAgentStarts()
    {
        var agent = Agent("never-matches", out var calls);

        var result = await agent.Run(Run(), CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(File.ReadAllLines(calls), l => l.StartsWith("-p"));
    }

    [FactOn("linux")]
    public async Task ARunSaysTheSessionItWasAndTheTurnsItTook()
    {
        var agent = Ending("""{"type":"result","subtype":"success","is_error":false,"num_turns":41,"result":"done","session_id":"88ca84f4-6250-4ae2-a3c1-a828f2ce2036"}""", 0);

        var result = await agent.Run(Run(), CancellationToken.None);

        Assert.Equal("88ca84f4-6250-4ae2-a3c1-a828f2ce2036", result.Session);
        Assert.Equal(41, result.Turns);
    }

    [Theory]
    [InlineData("3000000000")]
    [InlineData("41.5")]
    public void ATurnCountThatIsNoWholeNumberIsNotReadAndTheRestOfTheResultIs(string turns)
    {
        var signals = StreamSignals.Read($$"""{"type":"result","subtype":"success","is_error":false,"num_turns":{{turns}},"result":"done","session_id":"88ca84f4"}""");

        Assert.Null(signals.Turns);
        Assert.Equal("88ca84f4", signals.Session);
        Assert.Equal("done", signals.Result);
        Assert.True(signals.Ended);
    }

    [FactOn("linux")]
    public async Task ARunThatContinuesASessionResumesItByItsIdAndAnyOtherNamesNone()
    {
        var agent = Agent("never-matches", out var calls);

        await agent.Run(Run(), CancellationToken.None);
        await agent.Run(Run() with { Continues = "88ca84f4-6250-4ae2-a3c1-a828f2ce2036" }, CancellationToken.None);

        var runs = File.ReadAllLines(calls).Where(l => l.StartsWith("-p")).ToList();
        Assert.Equal(2, runs.Count);
        Assert.DoesNotContain("--resume", runs[0]);
        Assert.EndsWith("--resume 88ca84f4-6250-4ae2-a3c1-a828f2ce2036", runs[1]);
    }
}
