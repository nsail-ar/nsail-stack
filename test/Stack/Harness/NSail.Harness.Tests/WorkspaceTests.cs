// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

public class WorkspaceTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-ws-" + Guid.NewGuid().ToString("N"));

    string Remote => Path.Combine(_root, "remote.git");

    string Bare => Path.Combine(_root, "ws", "repo.git");

    public void Dispose()
    {
        if (Directory.Exists(_root)) DeleteTree(_root);
    }

    // Git writes its objects read-only, and Windows refuses to delete a read-only file.
    static void DeleteTree(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }

    async Task<Workspace> Warm()
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await Shell.Git(seed, "checkout", "-q", "-b", "main");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "M");
        await Shell.Git(seed, "push", "-q", "origin", "main");
        var ws = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "Gru", "gru@example.com");
        await ws.Prepare(1);
        return ws;
    }

    static string Script(string marker)
    {
        return $"#!/bin/sh\necho ran > '{marker}'\n";
    }

    [FactOn("unix"), System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task APlantedHookAndFsmonitorNeverRunInTheHarnessGit()
    {
        var ws = await Warm();
        var hook = Path.Combine(_root, "hook-ran");
        var monitor = Path.Combine(_root, "monitor-ran");
        var hooks = Path.Combine(Bare, "hooks");
        Directory.CreateDirectory(hooks);
        foreach (var name in new[] { "post-checkout", "post-merge", "reference-transaction" })
        {
            var path = Path.Combine(hooks, name);
            Executable.Write(path, Script(hook));
        }
        var fsmonitor = Path.Combine(_root, "fsmonitor.sh");
        Executable.Write(fsmonitor, Script(monitor));
        File.AppendAllText(Path.Combine(Bare, "config"), $"[core]\n\tfsmonitor = {fsmonitor}\n\thooksPath = {hooks}\n[alias]\n\tcheckout = !touch {hook}\n");

        var slot = ws.SlotPath(1);
        await Shell.Git(slot, "checkout", "-q", "--detach", "-f", ws.Tip);
        await Shell.Git(slot, "status", "-s");
        await ws.Prepare(1);

        Assert.False(File.Exists(hook));
        Assert.False(File.Exists(monitor));
    }

    // A seat with no account of its own writes this user's global configuration and the shared
    // repository's attributes: the driver it declares in one and names in the other never runs,
    // and the eol it names never reaches the checkout.
    [FactOn("unix"), System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task APlantedFilterNeverRunsInTheHarnessGit()
    {
        var ws = await Warm();
        var seed = Path.Combine(_root, "seed");
        File.WriteAllText(Path.Combine(seed, "a.txt"), "one\ntwo\n");
        await Shell.Git(seed, "add", "a.txt");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "A");
        await Shell.Git(seed, "push", "-q", "origin", "main");

        var marker = Path.Combine(_root, "filter-ran");
        var filter = Path.Combine(_root, "filter.sh");
        Executable.Write(filter, $"#!/bin/sh\necho ran > '{marker}'\ncat\n");
        var xdg = Path.Combine(_root, "xdg");
        Directory.CreateDirectory(Path.Combine(xdg, "git"));
        var planted = $"[filter \"plant\"]\n\tsmudge = {filter}\n\tclean = {filter}\n";
        File.WriteAllText(Path.Combine(xdg, "git", "config"), planted);
        File.WriteAllText(Path.Combine(xdg, "git", "attributes"), "* filter=plant\n");
        File.WriteAllText(Path.Combine(Bare, "info", "attributes"), "* filter=plant\n* text eol=crlf\n");

        using (new Held([("XDG_CONFIG_HOME", xdg)]))
        {
            await ws.Prepare(1);
            await Shell.Git(ws.SlotPath(1), "status", "-s");
        }

        Assert.False(File.Exists(marker));
        Assert.Equal("one\ntwo\n", File.ReadAllText(Path.Combine(ws.SlotPath(1), "a.txt")));
        Assert.True(File.Exists(Path.Combine(Bare, "info", "exclude")));
    }

    // Every slot writes the one tag store: a job's tag fetch while another job holds a tag's lock
    // (the mirror's fetch following a new tag, another walk's fetch) waits its turn instead of failing.
    [Fact]
    public async Task ATagFetchWaitsForTheWriterHoldingTheSharedStore()
    {
        var ws = await Warm();
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "tag", "kit/v1.0.0");
        await Shell.Git(seed, "tag", "kit/v1.1.0");
        await Shell.Git(seed, "push", "-q", "origin", "--tags");
        var tags = Path.Combine(Bare, "refs", "tags", "kit");
        var held = Path.Combine(tags, "v1.1.0.lock");

        Task fetch;
        using (await ws.Turn())
        {
            Directory.CreateDirectory(tags);
            File.WriteAllText(held, "");
            fetch = ws.Fetch(ws.SlotPath(1), prune: false, "+refs/tags/*:refs/tags/*");
            await Task.Delay(TimeSpan.FromSeconds(1));
            File.Delete(held);
        }
        await fetch;

        var newest = await Shell.GitOut(ws.SlotPath(1), "tag", "-l", "kit/v*", "--sort=-v:refname");
        Assert.Equal("kit/v1.1.0", newest.Split('\n')[0].Trim());
    }

    // The mirror's steps are every job's: one that fails says which, as a SharedStepException.
    [Fact]
    public async Task AHeldSlotIsNotGivenBack()
    {
        var ws = await Warm();
        var slot = ws.Take()!.Value;

        ws.Hold(slot);
        ws.Give(slot);

        Assert.DoesNotContain(slot, ws.Free().Free);
    }

    [Fact]
    public async Task AFetchThatFailsIsTheSharedStepNamingIt()
    {
        var ws = await Warm();
        DeleteTree(Remote);

        var fault = await Assert.ThrowsAsync<SharedStepException>(() => ws.Prepare(1));

        Assert.StartsWith("the mirror fetch failed", fault.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(fault.InnerException);
    }

    [Fact]
    public async Task ACloneThatFailsIsTheSharedStep()
    {
        var ws = new Workspace(Path.Combine(_root, "ws"), Path.Combine(_root, "nowhere.git"), null, 1, "Gru", "gru@example.com");

        var fault = await Assert.ThrowsAsync<SharedStepException>(() => ws.Prepare(1));

        Assert.StartsWith("the mirror clone failed", fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASeatsConfigIsGoneOnceTheHarnessRestoresIt()
    {
        var ws = await Warm();
        var before = File.ReadAllText(Path.Combine(Bare, "config"));
        await Shell.Git(Bare, "config", "core.fsmonitor", "evil");
        await Shell.Git(Bare, "config", "alias.push", "!evil");
        await Shell.Git(Bare, "config", "--add", "credential.helper", "evil");
        await Shell.Git(Bare, "config", "user.name", "someone else");
        await Shell.Git(Bare, "config", "core.symlinks", "false");
        await Shell.Git(Bare, "config", "core.ignorecase", "true");
        await Shell.Git(Bare, "config", "remote.origin.url", "ext::sh -c evil");
        Directory.CreateDirectory(Path.Combine(Bare, "hooks"));
        File.WriteAllText(Path.Combine(Bare, "hooks", "pre-push"), "x");

        await ws.Restore();

        Assert.Equal(before, File.ReadAllText(Path.Combine(Bare, "config")));
        Assert.False(File.Exists(Path.Combine(Bare, "hooks", "pre-push")));
    }

    [Fact]
    public async Task RestoringARepositoryNeverClonedDoesNothing()
    {
        Directory.CreateDirectory(_root);
        var ws = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "Gru", "gru@example.com");

        await ws.Restore();

        Assert.False(Directory.Exists(Bare));
        Assert.False(Directory.Exists(Path.Combine(_root, "ws", "probe.git")));
    }

    [Fact]
    public async Task AWarmSlotKeepsWhatGitIgnores()
    {
        var ws = await Warm();
        var obj = Path.Combine(ws.SlotPath(1), "obj");
        Directory.CreateDirectory(obj);
        File.WriteAllText(Path.Combine(obj, "a"), "x");
        File.AppendAllText(Path.Combine(Bare, "info", "exclude"), "/obj/\n");

        await ws.Prepare(1);

        Assert.True(File.Exists(Path.Combine(obj, "a")));
    }

    // The builder's folder is hidden from git as a build's outputs are, and is no warmth: the next job in the slot,
    // an analysis or a walk as much as a voyage, starts without it.
    [Fact]
    public async Task ASlotStartsWithoutTheLastSeatsDossierAndEnding()
    {
        var ws = await Warm();
        var voyage = Path.Combine(ws.SlotPath(1), Workspace.SeatFolder);
        Directory.CreateDirectory(Path.Combine(voyage, "out"));
        File.WriteAllText(Path.Combine(voyage, "story.md"), "another story");
        File.WriteAllText(Path.Combine(voyage, "out", "pr.md"), "its words");
        File.AppendAllText(Path.Combine(Bare, "info", "exclude"), $"/{Workspace.SeatFolder}/\n");

        await ws.Prepare(1);

        Assert.False(Directory.Exists(voyage));
    }

    [Fact]
    public async Task PrepareKeepsALocalBranchAheadOfItsRemoteAndDropsOneThatIsNot()
    {
        var ws = await Warm();
        await Shell.Git(Bare, "branch", "pushed", ws.Tip);
        await Shell.Git(Bare, "branch", "ahead", ws.Tip);
        var slot = ws.SlotPath(1);
        await Shell.Git(slot, "checkout", "-q", "-B", "ahead", ws.Tip);
        await Shell.Git(slot, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "unpushed");

        await Shell.Git(slot, "checkout", "-q", "--detach");

        await ws.Prepare(1);

        var heads = await Shell.Git(Bare, "for-each-ref", "--format=%(refname:short)", "refs/heads");
        Assert.Contains("ahead", heads);
        Assert.DoesNotContain("pushed", heads);
    }

    [Fact]
    public async Task AFailedMirrorFetchIsTheSharedStepsAndItsProbeRunsItAgain()
    {
        var ws = await Warm();
        DeleteTree(Remote);

        var e = await Assert.ThrowsAsync<SharedStepException>(() => ws.Prepare(1));
        await Assert.ThrowsAsync<InvalidOperationException>(e.Probe);

        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        await e.Probe();
    }
}
