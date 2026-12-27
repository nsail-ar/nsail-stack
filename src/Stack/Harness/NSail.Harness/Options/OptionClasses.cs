// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Api;
using NSail.Harness.Lanes;

namespace NSail.Harness;

// Which options Ops may change (OpsSettings) and which are the machine's own, and why. HarnessOptions,
// WorkerOptions and WhenOptions are classed property by property; every other option class is the
// value of a changeable setting (Values) or the machine's own whole (MachineTypes, by full name so a
// provider's own counts). A bound option nobody classed fails OptionClassTests.
public static class OptionClasses
{
    const long Counts = 1000;
    const long Seconds = 31_536_000;
    const long Minutes = 525_600;
    const long Hours = 8_760;
    const long Days = 365;

    // Whatever decides what the Harness trusts, runs, publishes or holds as a secret.
    const string Credential = "is or points to a credential";
    const string Trust = "decides who or what the Harness trusts or answers to";
    const string Runs = "decides what the Harness executes";
    const string Sends = "decides where the Harness reads, writes, publishes or sends";
    const string Writes = "decides what the Harness writes on the board and in its commits";
    const string Stands = "decides where the Harness stands on its machine";

    public static readonly IReadOnlyDictionary<(Type Owner, string Name), SettingKind> Ops = new Dictionary<(Type, string), SettingKind>
    {
        [(typeof(HarnessOptions), nameof(HarnessOptions.Agents))] = new("int", 0, Counts),
        [(typeof(HarnessOptions), nameof(HarnessOptions.Builds))] = new("int", 1, Counts),
        [(typeof(HarnessOptions), nameof(HarnessOptions.Browsers))] = new("int", 0, Counts),
        [(typeof(HarnessOptions), nameof(HarnessOptions.BuildNodes))] = new("int", 1, Counts),
        [(typeof(HarnessOptions), nameof(HarnessOptions.Pressure))] = new("pressure"),
        [(typeof(HarnessOptions), nameof(HarnessOptions.WipLimit))] = new("int", 0, Counts),
        [(typeof(HarnessOptions), nameof(HarnessOptions.TakeNew))] = new("bool"),
        [(typeof(HarnessOptions), nameof(HarnessOptions.IdlePollSeconds))] = new("int", 1, Seconds),
        [(typeof(HarnessOptions), nameof(HarnessOptions.BusyFloorSeconds))] = new("int", 1, Seconds),
        [(typeof(HarnessOptions), nameof(HarnessOptions.OrphanGraceMinutes))] = new("int", 0, Minutes),
        [(typeof(HarnessOptions), nameof(HarnessOptions.DoubtHoldHours))] = new("int", 0, Hours),
        [(typeof(HarnessOptions), nameof(HarnessOptions.LogDays))] = new("int", 1, Days),
        [(typeof(WorkerOptions), nameof(WorkerOptions.Enabled))] = new("bool"),
        [(typeof(WorkerOptions), nameof(WorkerOptions.Priority))] = new("int", 0),
        [(typeof(WorkerOptions), nameof(WorkerOptions.DailyCap))] = new("int?", 1, Counts),
        [(typeof(WorkerOptions), nameof(WorkerOptions.Max))] = new("int?", 0, Counts),
        [(typeof(WorkerOptions), nameof(WorkerOptions.Minutes))] = new("int?", 1, Minutes),
        [(typeof(WorkerOptions), nameof(WorkerOptions.Every))] = new("int?", 1, Minutes),
        [(typeof(WorkerOptions), nameof(WorkerOptions.MaxStories))] = new("int?", 1, Counts),
        [(typeof(WorkerOptions), nameof(WorkerOptions.Lookback))] = new("int?", 0, Hours),
        [(typeof(WorkerOptions), nameof(WorkerOptions.IngestLag))] = new("int?", 0, Minutes),
        [(typeof(WorkerOptions), nameof(WorkerOptions.Rehearse))] = new("schedule?"),
        [(typeof(WhenOptions), nameof(WhenOptions.Use))] = new("string[]"),
        [(typeof(WhenOptions), nameof(WhenOptions.Schedule))] = new("schedule?"),
        [(typeof(WhenOptions), nameof(WhenOptions.Cpu))] = new("load?"),
        [(typeof(WhenOptions), nameof(WhenOptions.Memory))] = new("load?"),
        [(typeof(WhenOptions), nameof(WhenOptions.Usage))] = new("usage?"),
    };

    public static readonly IReadOnlyDictionary<(Type Owner, string Name), string> Machine = new Dictionary<(Type, string), string>
    {
        [(typeof(HarnessOptions), nameof(HarnessOptions.Mode))] = Stands,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Machine))] = Stands,
        [(typeof(HarnessOptions), nameof(HarnessOptions.WorkRoot))] = Stands,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Board))] = Sends,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Repositories))] = Sends,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Seats))] = Runs,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Variables))] = Runs,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Registry))] = Sends,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Packages))] = Credential,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Cloudflare))] = Credential,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Mail))] = Sends,
        [(typeof(HarnessOptions), nameof(HarnessOptions.People))] = Trust,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Prepare))] = Runs,
        [(typeof(HarnessOptions), nameof(HarnessOptions.UnrunnableDrivers))] = Runs,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Bash))] = Runs,
        [(typeof(HarnessOptions), nameof(HarnessOptions.PowerShell))] = Runs,
        [(typeof(HarnessOptions), nameof(HarnessOptions.CommitName))] = Writes,
        [(typeof(HarnessOptions), nameof(HarnessOptions.CommitEmail))] = Writes,
        [(typeof(HarnessOptions), nameof(HarnessOptions.RunCodeAs))] = Runs,
        [(typeof(HarnessOptions), nameof(HarnessOptions.PublicUrl))] = Sends,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Products))] = Writes,
        [(typeof(HarnessOptions), nameof(HarnessOptions.RedLabels))] = Writes,
        [(typeof(HarnessOptions), nameof(HarnessOptions.HarnessLabels))] = Writes,
        [(typeof(HarnessOptions), nameof(HarnessOptions.ProtectedPaths))] = Trust,
        [(typeof(HarnessOptions), nameof(HarnessOptions.AllowProtectedPaths))] = Trust,
        [(typeof(HarnessOptions), nameof(HarnessOptions.ReviewMarker))] = Trust,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Control))] = Trust,
        [(typeof(HarnessOptions), nameof(HarnessOptions.MarkerAuthors))] = Trust,
        [(typeof(HarnessOptions), nameof(HarnessOptions.TrustedAuthors))] = Trust,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Ops))] = Trust,
        [(typeof(HarnessOptions), nameof(HarnessOptions.Texts))] = Writes,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Type))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Seat))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Prompt))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.PromptFile))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Target))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Command))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Args))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Product))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Workflow))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Paths))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Suite))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Integration))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Needs))] = "decides what a cut stands on",
        [(typeof(WorkerOptions), nameof(WorkerOptions.Image))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Packages))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Repository))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.TagPrefix))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Publish))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Mcp))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Tools))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Setup))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Merge))] = Writes,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Source))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Areas))] = Writes,
        [(typeof(WorkerOptions), nameof(WorkerOptions.NotProd))] = Writes,
        [(typeof(WorkerOptions), nameof(WorkerOptions.To))] = Sends,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Keep))] = "decides what packages are deleted",
        [(typeof(WorkerOptions), nameof(WorkerOptions.Pinned))] = "decides what packages are deleted",
        [(typeof(WorkerOptions), nameof(WorkerOptions.DryRun))] = "decides what packages are deleted",
        [(typeof(WorkerOptions), nameof(WorkerOptions.Variables))] = Runs,
        [(typeof(WorkerOptions), nameof(WorkerOptions.Filter))] = Writes,
        [(typeof(WorkerOptions), nameof(WorkerOptions.On))] = Writes,
        [(typeof(WhenOptions), nameof(WhenOptions.Reachable))] = "decides what must answer on the network",
    };

    // The properties that hold more classed options: a worker or a condition by its name, a worker's When.
    public static readonly IReadOnlySet<(Type Owner, string Name)> Nested = new HashSet<(Type, string)>
    {
        (typeof(HarnessOptions), nameof(HarnessOptions.Workers)),
        (typeof(HarnessOptions), nameof(HarnessOptions.Conditions)),
        (typeof(WorkerOptions), nameof(WorkerOptions.When)),
    };

    // The option classes a changeable setting holds whole.
    public static readonly IReadOnlyDictionary<string, Type> Values = new Dictionary<string, Type>
    {
        ["schedule"] = typeof(ScheduleCondition),
        ["load"] = typeof(LoadCondition),
        ["usage"] = typeof(UsageCondition),
        ["pressure"] = typeof(PressureOptions),
    };

    public static readonly IReadOnlyDictionary<string, string> MachineTypes = new Dictionary<string, string>
    {
        ["NSail.Harness.BoardOptions"] = Sends,
        ["NSail.Harness.RepositoryOptions"] = Sends,
        ["NSail.Harness.PinOptions"] = Sends,
        ["NSail.Harness.BuildOptions"] = Runs,
        ["NSail.Harness.AgentOptions"] = Runs,
        ["NSail.Harness.CommandOptions"] = Runs,
        ["NSail.Harness.RegistryOptions"] = Credential,
        ["NSail.Harness.ContainerPackagesOptions"] = Credential,
        ["NSail.Harness.CloudflareOptions"] = Credential,
        ["NSail.Harness.MailOptions"] = Credential,
        ["NSail.Harness.ControlOptions"] = Trust,
        ["NSail.Harness.OpsOptions"] = Trust,
        ["NSail.Harness.HarnessTexts"] = Writes,
        ["NSail.Harness.ProductOptions"] = Writes,
        ["NSail.Harness.LiveOptions"] = Writes,
        ["NSail.Harness.LiveSignInOptions"] = Credential,
        ["NSail.Harness.ImageBuildOptions"] = Sends,
        ["NSail.Harness.ImageOptions"] = Sends,
        ["NSail.Harness.PackagesOptions"] = Sends,
        ["NSail.Harness.PublishOptions"] = Sends,
        ["NSail.Harness.FilterOptions"] = Writes,
        ["NSail.Harness.ActionOptions"] = Writes,
        ["NSail.Harness.Claude.ClaudeOptions"] = "a section outside Harness",
        ["NSail.Harness.GitHub.GitHubOptions"] = "a section outside Harness",
        ["NSail.Harness.GitHub.GitHubBoardOptions"] = Sends,
        ["NSail.Harness.OpenObserve.OpenObserveOptions"] = "a section outside Harness",
    };

    // Why a property is not Ops' to change: the machine's own, or no such option.
    public static string? MachineReason(Type owner, string name)
    {
        var key = Machine.Keys.FirstOrDefault(k => k.Owner == owner && string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase));
        return key.Owner is null ? null : Machine[key];
    }
}
