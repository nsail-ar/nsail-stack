// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// Every option the Harness binds, its providers' included, is classed in code: Ops' to change with
// its bounds, or the machine's own with why. An option added without a class fails here by name.
public sealed class OptionClassTests
{
    static readonly Type[] Containers = [typeof(HarnessOptions), typeof(WorkerOptions), typeof(WhenOptions)];

    // Built from the bound options each pass, never bound itself.
    static readonly Type[] Derived = [typeof(Planning.PlannerOptions)];

    static readonly Assembly[] Harness =
    [
        typeof(HarnessOptions).Assembly,
        typeof(GitHub.GitHubOptions).Assembly,
        typeof(Claude.ClaudeOptions).Assembly,
        typeof(OpenObserve.OpenObserveOptions).Assembly,
    ];

    [Fact]
    public void Every_bound_property_of_the_classed_options_has_a_class()
    {
        var unclassed = Containers.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite && p.SetMethod!.IsPublic)
                .Select(p => (t, p.Name)))
            .Where(k => !OptionClasses.Ops.ContainsKey(k) && !OptionClasses.Machine.ContainsKey(k) && !OptionClasses.Nested.Contains(k))
            .Select(k => $"{k.Item1.Name}.{k.Name}");
        Assert.Empty(unclassed);
    }

    [Fact]
    public void Every_option_class_the_harness_binds_has_a_class()
    {
        var unclassed = Harness.SelectMany(a => a.GetExportedTypes())
            .Where(t => t.IsClass && (t.Name.EndsWith("Options", StringComparison.Ordinal) || t.Name == nameof(HarnessTexts) || t.Name.EndsWith("Condition", StringComparison.Ordinal)))
            .Where(t => !Containers.Contains(t) && !Derived.Contains(t) && !OptionClasses.Values.Values.Contains(t) && !OptionClasses.MachineTypes.ContainsKey(t.FullName!))
            .Select(t => t.FullName);
        Assert.Empty(unclassed);
    }

    [Fact]
    public void A_class_names_no_property_that_is_gone()
    {
        var gone = OptionClasses.Ops.Keys.Concat(OptionClasses.Machine.Keys).Concat(OptionClasses.Nested)
            .Where(k => k.Owner.GetProperty(k.Name) is null)
            .Select(k => $"{k.Owner.Name}.{k.Name}");
        Assert.Empty(gone);
        Assert.All(OptionClasses.MachineTypes.Keys, n => Assert.Contains(Harness, a => a.GetType(n) is not null));
    }

    [Theory]
    [InlineData(typeof(HarnessOptions), "Ops,MarkerAuthors,TrustedAuthors,People,Control,ProtectedPaths,AllowProtectedPaths,ReviewMarker,Prepare,Bash,PowerShell,RunCodeAs,Variables,Repositories,Registry,Packages,Cloudflare,Mail,PublicUrl,Products,Texts,RedLabels,HarnessLabels,CommitName,CommitEmail,Machine,Mode,WorkRoot,Board,Seats")]
    [InlineData(typeof(WorkerOptions), "Command,Args,Setup,Mcp,Tools,Prompt,PromptFile,Variables,Integration,Suite,Workflow,Image,Publish,Repository,To,Needs,Merge,Filter,On,Keep,Pinned,DryRun,Packages,Seat,Type")]
    [InlineData(typeof(WhenOptions), "Reachable")]
    public void The_machine_s_own_are_never_Ops_to_change(Type owner, string names)
    {
        foreach (var name in names.Split(','))
        {
            Assert.True(OptionClasses.Machine.ContainsKey((owner, name)), $"{owner.Name}.{name}");
            Assert.False(OptionClasses.Ops.ContainsKey((owner, name)), $"{owner.Name}.{name}");
        }
    }

    [Theory]
    [InlineData(typeof(HarnessOptions), "Agents,Builds,Browsers,BuildNodes,Pressure,WipLimit,TakeNew,IdlePollSeconds,BusyFloorSeconds,OrphanGraceMinutes,DoubtHoldHours,LogDays")]
    [InlineData(typeof(WorkerOptions), "Enabled,Priority,DailyCap,Max,Minutes,Every,MaxStories,Rehearse")]
    [InlineData(typeof(WhenOptions), "Use,Schedule,Cpu,Memory,Usage")]
    public void Ops_changes_these(Type owner, string names)
    {
        foreach (var name in names.Split(','))
        {
            Assert.True(OptionClasses.Ops.ContainsKey((owner, name)), $"{owner.Name}.{name}");
        }
    }

    [Fact]
    public void A_value_Ops_sets_whole_is_an_option_class()
    {
        Assert.Equal([typeof(LoadCondition), typeof(PressureOptions), typeof(ScheduleCondition), typeof(UsageCondition)], OptionClasses.Values.Values.OrderBy(t => t.Name));
    }
}
