// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A checkout whose preparation failed never gets a seat: the fault is the machine's, and names the command.
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public class PrepareTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-prepare-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    // Prepare commands that each record their run, the one named `failing` failing with a line of output.
    (JobContext Ctx, string Ran, StringWriter Log) Context(params string[] commands)
    {
        Directory.CreateDirectory(_root);
        var ran = Path.Combine(_root, "ran.txt");
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }] };
        foreach (var name in commands)
        {
            var script = Path.Combine(_root, name + ".sh");
            var ends = name == "failing" ? "echo 'fatal: Remote branch v9.9.9 not found'\nexit 1\n" : "exit 0\n";
            Executable.Write(script, $"#!/bin/sh\necho {name} >> '{ran}'\n{ends}");
            options.Prepare.Add(new CommandOptions { Run = script });
        }
        var ctx = new JobContext(new MemoryBoard(), new RepositorySet([(new DevJobRunTests.FileRepository("unused"), options.Repositories[0])]),
            new Dictionary<string, Workspace>(), new NoAgent(), options, [], NullLoggerFactory.Instance, new BuildLeases(1));
        return (ctx, ran, new StringWriter());
    }

    [FactOn("linux")]
    public async Task APrepareCommandThatFailsStopsThereAsAMachineFaultNamingTheCommand()
    {
        var (ctx, ran, log) = Context("first", "failing", "after");

        var fault = await Assert.ThrowsAsync<WorkspaceFault>(() => ctx.Prepare(_root, new Dictionary<string, string>(), log));

        Assert.Equal($"prepare {Path.Combine(_root, "failing.sh")}", fault.Step);
        Assert.Contains("exit 1: fatal: Remote branch v9.9.9 not found", fault.Message);
        Assert.Equal(["first", "failing"], File.ReadAllLines(ran));
        Assert.Contains("failing.sh failed (exit 1: fatal: Remote branch v9.9.9 not found)", log.ToString());
    }

    [FactOn("linux")]
    public async Task PrepareCommandsThatSucceedAllRun()
    {
        var (ctx, ran, log) = Context("first", "second");

        await ctx.Prepare(_root, new Dictionary<string, string>(), log);

        Assert.Equal(["first", "second"], File.ReadAllLines(ran));
    }
}
