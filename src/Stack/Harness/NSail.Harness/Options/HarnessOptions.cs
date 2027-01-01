// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// Everything a project sets about itself lives here, bound from the `Harness` section: the defaults
// are neutral, and a project's board, repositories, workers, seats, variables and texts come from its configuration.
public sealed class HarnessOptions
{
    public const string Section = "Harness";

    [MachineOwn("where it stands on its machine")]
    public HarnessMode Mode { get; set; } = HarnessMode.Debug;
    [MachineOwn("where it stands on its machine")]
    public string Machine { get; set; } = Environment.MachineName.ToLowerInvariant();

    // Where the stories live: one board per harness. Two boards are two harnesses.
    [MachineOwn("where its stories live")]
    public BoardOptions Board { get; set; } = new();

    // Where the code lives. The one without a Label is the default: a story is built there unless its
    // only area label routes it elsewhere, and its main is what the gate judges and a release cuts.
    [MachineOwn("where it reads, writes, publishes or sends")]
    public List<RepositoryOptions> Repositories { get; set; } = [];

    // The workers, by name (WorkerOptions): what the harness takes, in their Priority. A machine's
    // Local changes or disables one by its name.
    public Dictionary<string, WorkerOptions> Workers { get; set; } = [];

    // The seats an agent worker names: how it signs, its model, its prompt.
    [MachineOwn("what it runs, and how")]
    public Dictionary<string, AgentOptions> Seats { get; set; } = [];

    // Conditions a worker's When brings by name (`"Use": ["cpu-free"]`).
    public Dictionary<string, WhenOptions> Conditions { get; set; } = [];

    // Variables every lane sees beside the harness's own; a worker adds its own (WorkerOptions.Variables).
    // A value is literal or a reference: `${vars:NAME}` (the default repository's variable),
    // `${env:NAME}` (this process's environment), `${file:PATH}` (a file's text).
    [MachineOwn("what it runs, and how")]
    public Dictionary<string, string> Variables { get; set; } = [];

    // Where a Release worker with an Image pushes it (RegistryOptions).
    [MachineOwn("where it reads, writes, publishes or sends")]
    public RegistryOptions Registry { get; set; } = new();

    // The token a Packages worker prunes with (ContainerPackagesOptions).
    [MachineOwn("where it reads, writes, publishes or sends")]
    public ContainerPackagesOptions Packages { get; set; } = new();

    // The read-only Cloudflare token the read door's `cloudflare` calls go out with (CloudflareOptions).
    [MachineOwn("where it reads, writes, publishes or sends")]
    public CloudflareOptions Cloudflare { get; set; } = new();

    // The relay the harness sends its own mail through: a Standup worker's (MailOptions).
    [MachineOwn("where it reads, writes, publishes or sends")]
    public MailOptions Mail { get; set; } = new();

    // A person by their login on the board, as the harness's own mail names them (a Standup's holds).
    [MachineOwn("who or what it trusts or answers to")]
    public Dictionary<string, string> People { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Run in a fresh checkout before a seat starts there (a doctrine checkout, a tool restore).
    [MachineOwn("what it runs, and how")]
    public List<CommandOptions> Prepare { get; set; } = [];

    // What this machine runs at once, per resource; a worker's Max caps its own jobs below them, and
    // its memory may hold fewer builds than Builds (PressureOptions.Turns).
    [FromOps(0, FromOpsAttribute.Count)]
    public int Agents { get; set; } = 5;
    [FromOps(1, FromOpsAttribute.Count)]
    public int Builds { get; set; } = 3;
    [FromOps(0, FromOpsAttribute.Count)]
    public int Browsers { get; set; } = 1;

    // The building stories this machine runs for each build turn it grants: past them no new story starts, or its
    // builders would wait in line for a turn until their shells cut them. Every developer job counts.
    [FromOps(1, FromOpsAttribute.Count)]
    public int StoriesPerTurn { get; set; } = 2;

    // The slots a workspace keeps: every lane that may run at once.
    public int MostLanes => Agents + Builds;

    // The MSBuild nodes (and test hosts at once) one build may start: the turns bound how many
    // builds run, this how wide each one runs, or what the machine's memory holds of it
    // (PressureOptions.Width).
    [FromOps(1, FromOpsAttribute.Count)]
    public int BuildNodes { get; set; } = 4;

    // The kernel's pressure (/proc/pressure) and the memory available (/proc/meminfo) at which the
    // machine is saturated: no new job starts, and a gate that runs out its clock then is the
    // machine's fault, and with a test red only the first at a head. Its memory also bounds the build
    // turns and a build's width.
    public Lanes.PressureOptions Pressure { get; set; } = new();

    // With every lane idle and nothing to take, the board is read again this often;
    // with lanes busy, a finished lane is what wakes the next read, and this is the floor.
    [FromOps(1, FromOpsAttribute.YearOfSeconds)]
    public int IdlePollSeconds { get; set; } = 30;
    [FromOps(1, FromOpsAttribute.YearOfSeconds)]
    public int BusyFloorSeconds { get; set; } = 300;

    // Whether new stories leave the queue (p1, epic, rest); false only finishes what is started.
    [FromOps]
    public bool TakeNew { get; set; } = true;

    // Stories under way at once before a new one starts (Planner's WipLimit). None unless set: the
    // count is the whole board's, every machine's stories in it, so a number sized for one machine
    // holds all the others.
    [FromOps(0, FromOpsAttribute.Count)]
    public int WipLimit { get; set; }

    // A story In-Progress a keeper with no open PR (`Pr: none`) would move must have been quiet this
    // long (Planner's OrphanGrace): a job's ending and its PR's opening land inside it.
    [FromOps(0, FromOpsAttribute.YearOfMinutes)]
    public int OrphanGraceMinutes { get; set; } = 10;

    // The longest a QA doubt holds its story for the horizon its report names (QaJob.Doubted): a
    // provider's review of up to a day, said a while after it was sent, fits.
    [FromOps(0, FromOpsAttribute.YearOfHours)]
    public int DoubtHoldHours { get; set; } = 30;

    // Drivers a story's label may ask for (`{driver}` or `{driver}:{model}`) that this machine cannot run: they hold it.
    [MachineOwn("what it runs, and how")]
    public List<string> UnrunnableDrivers { get; set; } = [];

    // Slots, logs and state live here; a fast disk, excluded from antivirus scanning.
    [MachineOwn("where it stands on its machine")]
    public string WorkRoot { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "harness");

    // Days a log under WorkRoot is kept, a job's or the harness's own.
    [FromOps(1, FromOpsAttribute.YearOfDays)]
    public int LogDays { get; set; } = 14;

    // The interpreters a command's file runs under, by its extension (.sh, .ps1).
    [MachineOwn("what it runs, and how")]
    public string Bash { get; set; } = OperatingSystem.IsWindows() ? @"C:\Program Files\Git\bin\bash.exe" : "bash";
    [MachineOwn("what it runs, and how")]
    public string PowerShell { get; set; } = "pwsh";

    // The identity of the commits the harness itself makes (the gate's merge with main).
    [MachineOwn("what it writes on the board and in commits")]
    public string CommitName { get; set; } = "Harness";
    [MachineOwn("what it writes on the board and in commits")]
    public string CommitEmail { get; set; } = "harness@localhost";

    // A Linux account a step that runs a PR's or a branch's code (a Gate, main Gate or Release step)
    // starts as, through `sudo -n -H -u`, so that code reads none of the harness user's files or
    // environment; unset, it runs as the harness user. The Harness README says what the account needs.
    [MachineOwn("what it runs, and how")]
    public string? RunCodeAs { get; set; }

    // Where a lane reaches this harness (its build-turn door); its own listen address by default.
    [MachineOwn("where it reads, writes, publishes or sends")]
    public string PublicUrl { get; set; } = "http://127.0.0.1:6190";

    // The products a QA walk is walked on (ProductOptions).
    [MachineOwn("what it writes on the board and in commits")]
    public Dictionary<string, ProductOptions> Products { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Whether some product's releases are walked on rings of their own.
    internal bool HasRings => Products.Values.Any(p => p.Ring is { Mode: RingMode.Own });

    // Whether some product's releases are walked before their version, on rings of their own or on its test tenant.
    internal bool WalksReleases => Products.Values.Any(p => p.Ring is not null);

    // How the product's releases are walked (ProductOptions.Ring), by its name; null where they publish at their cut.
    internal RingOptions? RingOf(string product)
    {
        return ProductOf(product)?.Ring;
    }

    internal ProductOptions? ProductOf(string product)
    {
        return Products.FirstOrDefault(p => string.Equals(string.IsNullOrWhiteSpace(p.Value.Name) ? p.Key : p.Value.Name, product, StringComparison.OrdinalIgnoreCase)).Value;
    }

    // The labels a story the harness files for a red main or a red suite is born with (the planner
    // already puts it first by its title); a red suite's also wears the area of the Products entry of
    // its name. Lists start empty: configuration appends to a default.
    [MachineOwn("what it writes on the board and in commits")]
    public List<string> RedLabels { get; set; } = [];

    // The labels a story the harness files about itself is born with: the analyst's verb taken a second
    // time by the same cause within a week (Jobs.Verbs).
    [MachineOwn("what it writes on the board and in commits")]
    public List<string> HarnessLabels { get; set; } = [];

    // Prefixes under which an analysis may set a label the board knows (`size:`), beside the areas, the
    // repositories' labels, its driver's, `no-walk` and, with rings, `walk-on-test` (AnalyzeJob.KnownLabels). None unless set.
    [MachineOwn("what it writes on the board and in commits")]
    public List<string> AnalysisLabelPrefixes { get; set; } = [];

    // Paths a builder's commits may not touch: CI runs them with the repository's secrets before any
    // review. Globs (`*` within a folder, `**` across); AllowProtectedPaths lifts the screen, the
    // Labels.AllowProtected label lifts it for one story and releases the hold the screen set on it.
    [MachineOwn("who or what it trusts or answers to")]
    public List<string> ProtectedPaths { get; set; } = [".github/workflows/**"];
    [MachineOwn("who or what it trusts or answers to")]
    public bool AllowProtectedPaths { get; set; }

    // The marker a reviewer's verdict carries on a PR (`<marker>:<clean|findings>:<sha>`). Another
    // repository's own reviewer writes the same one.
    [MachineOwn("who or what it trusts or answers to")]
    public string ReviewMarker { get; set; } = "harness:review";

    // Who may drive this harness (ControlOptions).
    [MachineOwn("who or what it trusts or answers to")]
    public ControlOptions Control { get; set; } = new();

    // The logins whose gate and review markers on a PR count beside this harness's own: every
    // harness of the fleet, so one reads another's verdicts. The same list on every harness.
    [MachineOwn("who or what it trusts or answers to")]
    public List<string> MarkerAuthors { get; set; } = [];

    // The logins whose comments reach a seat as the crew's words, beside this harness's own and the
    // MarkerAuthors: the owners and the crew. Anyone else's text on a story or a PR is laid in the
    // dossier fenced and labelled untrusted.
    [MachineOwn("who or what it trusts or answers to")]
    public List<string> TrustedAuthors { get; set; } = [];

    // The Ops this Harness reports to (OpsOptions).
    [MachineOwn("who or what it trusts or answers to")]
    public OpsOptions Ops { get; set; } = new();

    [MachineOwn("what it writes on the board and in commits")]
    public HarnessTexts Texts { get; set; } = new();

    // The longest load window a worker may ask about, enabled or not.
    internal TimeSpan LoadWindow => TimeSpan.FromMinutes(Workers.Values.Select(w => w.When).Concat(Conditions.Values)
        .SelectMany(c => new[] { c.Cpu?.Minutes ?? 0, c.Memory?.Minutes ?? 0 }).Append(15).Max());

    public RepositoryOptions DefaultRepository => Repositories.Count(r => r.Label is null) == 1 ? Repositories.Single(r => r.Label is null)
        : throw new InvalidOperationException("Harness:Repositories needs exactly one repository without a Label (the default)");

    // Whether a story PR is judged by the harness's own build instead of its code host's CI: the
    // settings name a Verify worker over PRs, enabled on this machine or not, since the verdict may be
    // another machine's. A Verify over main alone judges no PR, and one that waited for it would wait forever.
    public bool Gate => Verifies.Any(w => !string.Equals(w.Target, "main", StringComparison.OrdinalIgnoreCase));

    // Whether this machine runs any of the gates, a PR's or main's.
    public bool RunsGate => Gate && Verifies.Any(w => w.Enabled);

    IEnumerable<WorkerOptions> Verifies => Workers.Values.Where(w => string.Equals(w.Type, "Verify", StringComparison.OrdinalIgnoreCase));

    // The release workers, one per product.
    public IEnumerable<WorkerOptions> Releases => Workers.Values.Where(w => w.Enabled && string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase));

    // How a story is named outside its board; the default repository's name unless the board names one.
    public string Key => string.IsNullOrWhiteSpace(Board.Key) ? DefaultRepository.Name.Split('/').Last() : Board.Key;

    public StoryNames Names()
    {
        return new StoryNames(Key, Repositories.Select(r => r.BranchPrefix).Distinct().ToList());
    }

    // What Ops set TakeNew to, null when the value is the machine's: a hand's flip yields to a later one
    // (HarnessLoop.TakeNew).
    internal bool? TakeNewFromOps { get; set; }

    // When Ops set it, or returned it to the machine's; null when Ops did not say.
    internal DateTimeOffset? TakeNewSetAt { get; set; }

    // The same settings with everything Ops may change its own to write: the containers on the way to a
    // FromOps are copied, the rest is shared.
    internal HarnessOptions Copy()
    {
        var copy = (HarnessOptions)MemberwiseClone();
        copy.Pressure = Pressure.Copy();
        copy.Workers = Workers.ToDictionary(w => w.Key, w => w.Value.Copy(), Workers.Comparer);
        copy.Conditions = Conditions.ToDictionary(c => c.Key, c => c.Value.Copy(), Conditions.Comparer);
        return copy;
    }

    // A configuration that cannot run fails the start, not the first job.
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Board.Provider)) throw new InvalidOperationException("Harness:Board needs a Provider");
        _ = DefaultRepository;
        foreach (var r in Repositories.Where(r => string.IsNullOrWhiteSpace(r.Name)))
        {
            throw new InvalidOperationException("Harness:Repositories has an entry without a Name");
        }
        foreach (var r in Repositories.Where(r => r.Label is not null && r.Gated && r.Build is null))
        {
            throw new InvalidOperationException($"Harness:Repositories: {r.Name} is Gated and names no Build: the gate would have nothing to build it with");
        }
        foreach (var r in Repositories) _ = NSail.Harness.Builds.Builders.For(r.Build, () => BuildNodes);
        if (Workers.Count == 0) throw new InvalidOperationException("Harness:Workers names no worker: the harness would take nothing");
        if (Control.ResolveToken() is { } control && control == Control.ResolveLeaseToken())
        {
            throw new InvalidOperationException("Harness:Control:Token and LeaseToken are the same: a seat holds the lease token, so it would hold the control one");
        }
        if (!string.IsNullOrWhiteSpace(Ops.Rings.Url) && string.IsNullOrWhiteSpace(Ops.Rings.Token) && string.IsNullOrWhiteSpace(Ops.Rings.TokenFile))
        {
            throw new InvalidOperationException("Harness:Ops:Rings names a Url and neither a Token nor a TokenFile: the token of Harness:Ops is that Ops', and is sent to no other");
        }
        foreach (var (key, p) in Products)
        {
            var name = string.IsNullOrWhiteSpace(p.Name) ? key : p.Name;
            if (p.Ring is { } ring)
            {
                if (Workers.Values.Any(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase) && string.Equals(w.Product, name, StringComparison.OrdinalIgnoreCase) && (w.Packages is not null || w.Repository is not null)))
                {
                    throw new InvalidOperationException($"Harness:Products: {name} declares a Ring and its Release worker cuts packages, or another repository: a ring runs a build of the default repository");
                }
                if (Jobs.ReleaseJob.TagPrefixOf(this, name) is { Length: > 0 } prefix && !prefix.EndsWith('/'))
                {
                    throw new InvalidOperationException($"Harness:Products: {name} declares a Ring and its tags start with `{prefix}`: a build's tag reads as a pre-release only where the prefix is empty or ends in a slash");
                }
                if (ring.Mode == RingMode.None && !(Uri.TryCreate(p.Tenant, UriKind.Absolute, out var tenant) && tenant.Scheme is "https" or "http"))
                {
                    throw new InvalidOperationException($"Harness:Products: {name}'s Ring.Mode is None and it names no Tenant: its releases would be walked nowhere");
                }
                if (ring.Mode == RingMode.None && p.Live.TagOnly)
                {
                    throw new InvalidOperationException($"Harness:Products: {name}'s Ring.Mode is None and it declares Live.TagOnly: a tenant that does not say which build it runs is read at the newest version, which holds no build before it, and its releases would wait for their walk for good");
                }
                if (ring.Needs is { } needs && (Repositories.All(r => r.Name != needs.Repository || r.Pin is null) || Jobs.ReleaseVersion.Read(needs.Version) is null))
                {
                    throw new InvalidOperationException($"Harness:Products: {name}'s Ring.Needs names a version (x.y.z) of a repository with a Pin: {needs.Repository} {needs.Version} is none");
                }
                if (ring.Url is null && Ops.RingsUrl is null)
                {
                    throw new InvalidOperationException($"Harness:Products: {name} declares a Ring and neither Harness:Ops:Rings nor Harness:Ops names a Url: its releases' builds would be put nowhere");
                }
                if (string.IsNullOrWhiteSpace(Board.ReleaseLabel))
                {
                    throw new InvalidOperationException($"Harness:Products: {name} declares a Ring and Harness:Board names no ReleaseLabel: a ring is a release issue's, and nothing would read an issue as one");
                }
                if (ring.Url is not null && ring.Mode == RingMode.None)
                {
                    throw new InvalidOperationException($"Harness:Products: {name} names a Ring.Url and its Ring.Mode is None: its releases are walked on its tenant");
                }
                if (ring.Url is not null && !(Uri.TryCreate(ring.Url, UriKind.Absolute, out var at) && at.Scheme == "https" && ring.Url.All(char.IsAscii)))
                {
                    throw new InvalidOperationException($"Harness:Products: {name}'s Ring.Url is no https address: {ring.Url}");
                }
                if (ring is { Mode: RingMode.Own, Url: null } && ring.Under() is null)
                {
                    throw new InvalidOperationException($"Harness:Products: {name}'s releases have rings of their own and its Ring names neither a Url nor the Domain they answer under (shop.example.com): the walker's user and password would go wherever an issue says");
                }
            }
            if ((p.Live.Header is null) == p.Live.TagOnly) continue;
            throw new InvalidOperationException(p.Live.TagOnly
                ? $"Harness:Products: {name} names a Live.Header and declares Live.TagOnly: it is read from its header or at its newest tag, not both"
                : $"Harness:Products: {name} names no Live.Header and does not declare Live.TagOnly: the harness would not know which build its tenant serves");
        }
        _ = Harness.Workers.Worker.Compile(this);
    }
}
