// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;
using System.Text.Json;
using NSail.Harness.Claude;
using NSail.Harness.GitHub;
using NSail.Harness.OpenObserve;

namespace NSail.Harness.Tests;

// Every option the Harness binds says in code whether Ops may change it (FromOps) or why only the
// machine does (MachineOwn).
public sealed class OptionClassTests
{
    // The unclassed options under a type: neither marked nor options of ours to look into.
    static IEnumerable<string> Unclassed(Type type, string path)
    {
        if (type.IsDefined(typeof(MachineOwnAttribute))) yield break;
        foreach (var property in OpsCatalog.Bound(type))
        {
            var at = $"{path}.{property.Name}";
            var marks = property.GetCustomAttributes().Count(a => a is FromOpsAttribute or MachineOwnAttribute);
            var inner = OpsCatalog.EntriesOf(property.PropertyType) ?? (OpsCatalog.IsOptions(property.PropertyType) ? property.PropertyType : null);
            if (marks > 1 || (marks == 0 && inner is null)) yield return at;
            // A setting of Ops' is read whole: its fields are bounded too.
            var whole = property.IsDefined(typeof(FromOpsAttribute)) ? inner : null;
            foreach (var under in marks == 0 && inner is not null ? Unclassed(inner, at) : whole is not null ? Unclassed(whole, at) : []) yield return under;
        }
    }

    [Fact]
    public void EveryBoundOptionIsClassed()
    {
        // A provider's every options class, so a new section of one is met here too.
        var providers = new[] { typeof(ClaudeOptions), typeof(GitHubOptions), typeof(OpenObserveOptions) }
            .SelectMany(t => t.Assembly.GetTypes()).Where(t => t is { IsClass: true, IsAbstract: false } && t.Name.EndsWith("Options", StringComparison.Ordinal)).ToList();
        Assert.Contains(typeof(GitHubBoardOptions), providers);

        var unclassed = providers.Prepend(typeof(HarnessOptions)).SelectMany(t => Unclassed(t, t.Name)).ToList();

        Assert.True(unclassed.Count == 0, $"give each a FromOps or a MachineOwn: {string.Join(", ", unclassed)}");
    }

    sealed class Forgotten
    {
        [MachineOwn("a secret")]
        public string? Token { get; set; }
        public int Retries { get; set; }
    }

    [Fact]
    public void AnOptionWithNoClassIsNamed()
    {
        Assert.Equal(["Forgotten.Retries"], Unclassed(typeof(Forgotten), nameof(Forgotten)));
    }

    static HarnessOptions Machine()
    {
        return new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }], Workers = { ["w"] = new WorkerOptions() }, Conditions = { ["c"] = new WhenOptions() } };
    }

    [Theory]
    [InlineData("Ops.Url", "Ops.Token", "Ops.TokenFile", "Ops.Signers", "Ops.TakeSettings", "Ops.Minutes", "Ops.MaxBytes", "MarkerAuthors", "TrustedAuthors", "People", "Control", "Control.Token", "ProtectedPaths", "AllowProtectedPaths", "ReviewMarker")]
    [InlineData("Prepare", "Bash", "PowerShell", "RunCodeAs", "Variables", "Seats", "Seats.gru.Command", "Workers.w.Command", "Workers.w.Args", "Workers.w.Setup", "Workers.w.Mcp", "Workers.w.Tools", "Workers.w.Prompt", "Workers.w.PromptFile", "Workers.w.Variables", "Workers.w.Integration", "Workers.w.Suite")]
    [InlineData("Repositories", "Registry", "Packages", "Cloudflare", "Mail", "PublicUrl", "Workers.w.Workflow", "Workers.w.Image", "Workers.w.Image.Name", "Workers.w.Publish", "Workers.w.Repository", "Workers.w.To")]
    [InlineData("Products", "Texts", "RedLabels", "HarnessLabels", "AnalysisLabelPrefixes", "CommitName", "CommitEmail", "Workers.w.Needs", "Workers.w.When.Reachable", "Conditions.c.Reachable", "Machine", "Mode", "WorkRoot")]
    [InlineData("Board", "Workers.w.Merge", "Workers.w.Filter", "Workers.w.On", "Workers.w.Keep", "Workers.w.Pinned", "Workers.w.DryRun", "Workers.w.Type")]
    public void WhatDecidesWhatTheHarnessTrustsRunsOrPublishesIsTheMachinesOwn(params string[] paths)
    {
        Assert.All(paths, path => Assert.StartsWith("the machine's own: ", Assert.Throws<SettingRefused>(() => OpsCatalog.Find(Machine(), path)).Message));
    }

    [Fact]
    public void TheSectionsOutsideHarnessAreTheMachinesOwn()
    {
        Assert.All([typeof(ClaudeOptions), typeof(GitHubOptions), typeof(GitHubBoardOptions), typeof(OpenObserveOptions)], t => Assert.True(t.IsDefined(typeof(MachineOwnAttribute))));
        Assert.All(["GitHub.Token", "Claude", "OpenObserve.Url"], path => Assert.Throws<SettingRefused>(() => OpsCatalog.Find(Machine(), path)));
    }

    // Each with its floor and its ceiling where it is a number.
    [Theory]
    [InlineData("Agents", 0, 1000)]
    [InlineData("Builds", 1, 1000)]
    [InlineData("Browsers", 0, 1000)]
    [InlineData("BuildNodes", 1, 1000)]
    [InlineData("StoriesPerTurn", 1, 1000)]
    [InlineData("WipLimit", 0, 1000)]
    [InlineData("IdlePollSeconds", 1, 31536000)]
    [InlineData("BusyFloorSeconds", 1, 31536000)]
    [InlineData("OrphanGraceMinutes", 0, 525600)]
    [InlineData("DoubtHoldHours", 0, 8760)]
    [InlineData("LogDays", 1, 365)]
    [InlineData("Pressure.MemoryFull", 0, 100)]
    [InlineData("Pressure.CpuSome", 0, 100)]
    [InlineData("Pressure.MemoryFloorMb", 0, 1048576)]
    [InlineData("Pressure.NodeMb", 1, 1048576)]
    [InlineData("Workers.w.Priority", 0, int.MaxValue)]
    [InlineData("Workers.w.DailyCap", 1, 1000)]
    [InlineData("Workers.w.Max", 0, 1000)]
    [InlineData("Workers.w.Minutes", 1, 525600)]
    [InlineData("Workers.w.Every", 1, 525600)]
    [InlineData("Workers.w.MaxStories", 1, 1000)]
    [InlineData("Workers.w.Lookback", 1, 8760)]
    [InlineData("Workers.w.IngestLag", 0, 525600)]
    public void ANumberOpsMayChangeTakesItsBoundsAndNothingPastThem(string path, int floor, int ceiling)
    {
        var column = OpsCatalog.Find(Machine(), path).Column;

        Assert.Equal((floor, ceiling), ((int)column.Bounds.Floor, (int)column.Bounds.Ceiling));
        Assert.All([(long)floor, ceiling], edge => Assert.Equal((double)edge, Convert.ToDouble(OpsCatalog.Parse(column, JsonSerializer.SerializeToElement(edge)))));
        Assert.All([floor - 1L, ceiling + 1L], past => Assert.Throws<SettingRefused>(() => OpsCatalog.Parse(column, JsonSerializer.SerializeToElement(past))));
    }

    [Theory]
    [InlineData("TakeNew")]
    [InlineData("Workers.w.Enabled")]
    [InlineData("Workers.w.Rehearse")]
    [InlineData("Workers.w.When.Use")]
    [InlineData("Workers.w.When.Schedule")]
    [InlineData("Workers.w.When.Cpu")]
    [InlineData("Workers.w.When.Memory")]
    [InlineData("Workers.w.When.Usage")]
    [InlineData("Conditions.c.Schedule")]
    [InlineData("Conditions.c.Cpu")]
    [InlineData("Conditions.c.Memory")]
    [InlineData("Conditions.c.Usage")]
    public void OpsMayChange(string path)
    {
        Assert.Equal(path[(path.LastIndexOf('.') + 1)..], OpsCatalog.Find(Machine(), path).Column.Steps[^1].Name);
    }

    [Fact]
    public void EveryNumberOpsMayChangeIsBounded()
    {
        var numbers = OpsCatalog.Tables.SelectMany(t => t.Columns).SelectMany(c => (OpsCatalog.Wire(c).Fields ?? []).Prepend(OpsCatalog.Wire(c)))
            .Where(c => c.Type is Api.SettingType.Int or Api.SettingType.Number).ToList();

        Assert.NotEmpty(numbers);
        Assert.All(numbers, c => Assert.True(c.Floor >= 0 && c.Ceiling < double.MaxValue, c.Name));
    }

    // Written into a copy, no setting reaches the machine's own values it came from.
    [Fact]
    public void ACopyOwnsEverySettingOpsMayChange()
    {
        var machine = Machine();
        var before = JsonSerializer.Serialize(machine);
        var copy = machine.Copy();

        foreach (var table in OpsCatalog.Tables)
        {
            foreach (var (_, row) in table.RowsOf(copy))
            {
                foreach (var column in table.Columns)
                {
                    column.Set(row, column.Type == typeof(bool) ? !(bool)column.Get(row)! : column.Type == typeof(int) ? 77 : column.Type == typeof(double) ? 77d : Activator.CreateInstance(column.Type));
                }
            }
        }

        Assert.Equal(before, JsonSerializer.Serialize(machine));
        Assert.NotEqual(before, JsonSerializer.Serialize(copy));
    }
}
