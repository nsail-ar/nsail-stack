// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Agents;
using NSail.Harness.Claude;

namespace NSail.Harness.Tests;

// A seat without its doctrine never starts.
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

    [FactOn("linux")]
    public async Task WhenEveryInstallSucceedsTheAgentStarts()
    {
        var agent = Agent("never-matches", out var calls);

        var result = await agent.Run(Run(), CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(File.ReadAllLines(calls), l => l.StartsWith("-p"));
    }
}
