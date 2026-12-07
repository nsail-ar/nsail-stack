// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json.Nodes;
using NSail.Harness.Agents;
using NSail.Harness.Claude;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// A seat runs under its repository's settings: its own config marks the workspace trusted.
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public class ClaudeTrustTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-trust-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    string Config => Path.Combine(_root, "config", "slot-1");

    // A slot as the lanes lay it down: a worktree of the bare clone `repo.git`.
    async Task<string> Slot()
    {
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        await Shell.Git(seed, "init", "-q", "-b", "main");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "seed");
        var bare = Path.Combine(_root, "repo.git");
        await Shell.Git(_root, "clone", "-q", "--bare", seed, bare);
        var slot = Path.Combine(_root, "slot-1");
        await Shell.Git(bare, "worktree", "add", "-q", "--detach", slot, "main");
        return slot;
    }

    async Task Run(string slot)
    {
        var script = Path.Combine(_root, "claude");
        Executable.Write(script, $"#!/bin/sh\ncat >/dev/null\ntouch '{Path.Combine(_root, "ran")}'\nexit 0\n");
        var agent = new ClaudeAgent(new ClaudeOptions { Command = script }, Path.Combine(_root, "config"));
        await agent.Run(new AgentRun("go", slot, "m", AgentAccess.Builder, 1, TimeSpan.FromMinutes(1), new Dictionary<string, string>(), Path.Combine(_root, "log.txt")), CancellationToken.None);
    }

    JsonObject State()
    {
        return JsonNode.Parse(File.ReadAllText(Path.Combine(Config, ".claude.json")))!.AsObject();
    }

    [FactOn("linux")]
    public async Task ASeatsRunTrustsItsWorkspaceUnderTheBareClonesPath()
    {
        var slot = await Slot();

        await Run(slot);

        var key = Path.Combine(_root, "repo.git");
        Assert.True(State()["projects"]![key]!["hasTrustDialogAccepted"]!.GetValue<bool>());
    }

    [FactOn("linux")]
    public async Task ACheckoutIsKeyedByItsOwnRoot()
    {
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        await Shell.Git(seed, "init", "-q");

        Assert.Equal((seed, null), await ClaudeAgent.ProjectKey(seed));
    }

    [FactOn("linux")]
    public async Task AFolderOutsideGitIsTrustedAsItselfAndTheLogSaysWhy()
    {
        var slot = Path.Combine(_root, "slot-1");
        Directory.CreateDirectory(slot);

        await Run(slot);

        Assert.True(State()["projects"]![slot]!["hasTrustDialogAccepted"]!.GetValue<bool>());
        Assert.Contains($"trusted {slot}, the folder itself: git named no repository (", File.ReadAllText(Path.Combine(_root, "log.txt")));
    }

    [FactOn("linux")]
    public async Task AConfigTheTrustCannotWriteStopsTheRunBeforeTheAgent()
    {
        var slot = await Slot();
        Directory.CreateDirectory(Path.Combine(Config, ".claude.json"));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(slot));

        Assert.Contains("the workspace was not trusted", refused.Message);
        Assert.Contains("the agent was not started", refused.Message);
        Assert.False(File.Exists(Path.Combine(_root, "ran")));
    }

    [FactOn("linux")]
    public async Task AWorkersScriptConfigTrustsTheWorkspaceItRunsIn()
    {
        var slot = await Slot();
        var agent = new ClaudeAgent(new ClaudeOptions { Command = "claude" }, Path.Combine(_root, "config"));

        var env = await agent.ScriptEnvironment("qa-1", slot, CancellationToken.None);

        var file = Path.Combine(env["CLAUDE_CONFIG_DIR"], ".claude.json");
        var key = Path.Combine(_root, "repo.git");
        Assert.True(JsonNode.Parse(File.ReadAllText(file))!["projects"]![key]!["hasTrustDialogAccepted"]!.GetValue<bool>());
    }

    [FactOn("linux")]
    public async Task TheTrustKeepsEverythingElseTheConfigHolds()
    {
        var slot = await Slot();
        var key = Path.Combine(_root, "repo.git");
        Directory.CreateDirectory(Config);
        File.WriteAllText(Path.Combine(Config, ".claude.json"), $$"""
            {
              "hasCompletedOnboarding": true,
              "userID": "abc",
              "projects": {
                "/elsewhere": { "hasTrustDialogAccepted": false, "allowedTools": ["Bash"] },
                "{{key}}": { "lastCost": 1.5, "hasTrustDialogAccepted": false }
              }
            }
            """);

        await Run(slot);

        var state = State();
        Assert.True(state["hasCompletedOnboarding"]!.GetValue<bool>());
        Assert.Equal("abc", state["userID"]!.GetValue<string>());
        Assert.False(state["projects"]!["/elsewhere"]!["hasTrustDialogAccepted"]!.GetValue<bool>());
        Assert.Equal("Bash", state["projects"]!["/elsewhere"]!["allowedTools"]![0]!.GetValue<string>());
        Assert.Equal(1.5, state["projects"]![key]!["lastCost"]!.GetValue<double>());
        Assert.True(state["projects"]![key]!["hasTrustDialogAccepted"]!.GetValue<bool>());
        Assert.False(File.Exists(Path.Combine(Config, ".claude.json.harness")));
    }
}
