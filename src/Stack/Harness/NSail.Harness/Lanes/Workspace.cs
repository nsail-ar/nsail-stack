// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text;
using System.Text.Json;

namespace NSail.Harness.Lanes;

// One bare clone per machine and a fixed set of worktree slots on it. A slot is reused
// job after job and only reset, never wiped: what git ignores (bin, obj) stays warm for the
// next build, the way a runner's `clean: false` checkout did. Warm only pays where the next build is
// near the last one, so a slot is kept for what it last built (a story's work, main's own): a job
// takes the slot kept for it when that slot is free, and the kept slots are remembered across runs.
public sealed class Workspace
{
    readonly string _root;
    readonly string _repoUrl;
    readonly string? _credential;
    readonly string _name;
    readonly string _email;
    readonly string _branch;
    readonly SemaphoreSlim _git = new(1);
    // Free slots, the one given back longest ago first.
    readonly List<int> _free;
    readonly HashSet<int> _held = [];
    // What each slot is kept for, by the key its last keeper gave (`slots.json` beside the slots).
    readonly Dictionary<int, string> _kept = [];

    // The clone reaches its remote through this credential helper (none: the remote is open), and the
    // commits the harness makes in it carry this identity.
    public Workspace(string root, string cloneUrl, string? credentialHelper, int slots, string commitName, string commitEmail, string defaultBranch = "main")
    {
        _root = Path.GetFullPath(root);
        _repoUrl = cloneUrl;
        _credential = credentialHelper;
        _name = commitName;
        _email = commitEmail;
        _branch = defaultBranch;
        _free = [.. Enumerable.Range(1, slots)];
        Count = slots;
        Directory.CreateDirectory(_root);
        ReadKept(slots);
    }

    string Bare => Path.Combine(_root, "repo.git");

    // Where a seat's dossier and its ending lie in a slot, hidden from git by the clone's exclude list.
    public const string SeatFolder = ".voyage";

    // The account the seats write the slots as (HarnessOptions.RunCodeAs): what they left there is removed through it.
    public string? RunsAs { get; init; }

    // How many slots there are: numbered from 1.
    public int Count { get; private set; }

    // More slots, free at once; never fewer: one past what the lanes need stays free and costs nothing.
    public void Grow(int slots)
    {
        lock (_free)
        {
            for (; Count < slots; Count++) _free.Add(Count + 1);
        }
    }

    // The remote default branch every slot starts from.
    public string Tip => $"origin/{_branch}";

    // The remote by its address, never by the name `origin` the shared config resolves: the harness's
    // network git goes where it was configured to, whatever a seat wrote in the common git directory.
    public string Url => _repoUrl;

    // A branch's head (the default one's when null) as the remote holds it, fetched into this checkout by
    // address: no remote-tracking ref a seat can move is read.
    public async Task<string> RemoteTip(string dir, string? branch = null)
    {
        await Shell.Git(dir, [.. Guard, "fetch", "-q", "--no-tags", _repoUrl, $"refs/heads/{branch ?? _branch}"]);
        return (await Shell.GitOut(dir, "rev-parse", "FETCH_HEAD^{commit}")).Trim();
    }

    // Refs fetched from the remote into the store every slot shares, forced, in the mirror's turn: two
    // jobs writing the same tag at once race for its lock, and git refuses the one that finds it taken.
    public async Task Fetch(string dir, bool prune, params string[] refspecs)
    {
        using var turn = await Turn();
        await Shell.Git(dir, [.. Guard, "fetch", "-q", "--force", .. (prune ? (string[])["--prune"] : []), _repoUrl, .. refspecs]);
    }

    // The shared mirror with the remote's branches and tags fetched, for git that reads history and
    // checks nothing out.
    public async Task<string> Tags()
    {
        using var turn = await Turn();
        await Mirror(_ => { });
        await Shell.Git(Bare, [.. Guard, "fetch", "-q", "--force", _repoUrl, "+refs/tags/*:refs/tags/*"]);
        return Bare;
    }

    // The mirror's turn, held until disposed.
    internal async Task<IDisposable> Turn()
    {
        await _git.WaitAsync();
        return new Held(_git);
    }

    sealed class Held(SemaphoreSlim held) : IDisposable
    {
        public void Dispose()
        {
            held.Release();
        }
    }

    // Prefix of a git that reaches the remote: the helper list is the harness's own alone.
    public string[] Guard => ["-c", "credential.helper=", .. Helper()];

    string[] Helper()
    {
        return _credential is null ? [] : ["-c", $"credential.helper={_credential}"];
    }

    public string SlotPath(int slot)
    {
        return Path.Combine(_root, $"slot-{slot}");
    }

    // A free slot for a job. warm names what the job would find built, best first (its story's slot,
    // main's): the first free slot kept for one of them is taken. With none, keep says whether the job
    // makes a slot its own: it takes one under the first warm key no slot holds yet. A job that keeps
    // nothing is a guest of the slot it gets, and leaves it to whoever it was kept for. A slot usable
    // refuses is not taken.
    public int? Take(IReadOnlyList<string>? warm = null, bool keep = false, Func<int, bool>? usable = null)
    {
        lock (_free)
        {
            if (Pick(usable is null ? _free : _free.Where(usable).ToList(), _kept, warm ?? [], keep) is not var (slot, key)) return null;
            _free.Remove(slot);
            if (key is not null && _kept.GetValueOrDefault(slot) != key)
            {
                _kept[slot] = key;
                WriteKept();
            }
            return slot;
        }
    }

    // The slot to take and the key it becomes kept for (null: as it was). Free slots come oldest first.
    internal static (int Slot, string? Key)? Pick(IReadOnlyList<int> free, IReadOnlyDictionary<int, string> kept, IReadOnlyList<string> warm, bool keep)
    {
        if (free.Count == 0) return null;
        foreach (var key in warm)
        {
            foreach (var slot in free)
            {
                if (kept.GetValueOrDefault(slot) == key) return (slot, null);
            }
        }
        var mine = keep ? warm.FirstOrDefault(k => !kept.Values.Contains(k)) : null;
        // A slot nobody keeps goes first; then the kept one left alone the longest.
        foreach (var slot in free)
        {
            if (!kept.ContainsKey(slot)) return (slot, mine);
        }
        return (free[0], mine);
    }

    // The free slots, oldest given back first, and what each slot is kept for: what Take would choose from now.
    public (IReadOnlyList<int> Free, IReadOnlyDictionary<int, string> Kept) Free()
    {
        lock (_free)
        {
            return ([.. _free], new Dictionary<int, string>(_kept));
        }
    }

    // The slot stays out of `_free` for the life of this host: a seat still runs in it.
    public void Hold(int slot)
    {
        lock (_free)
        {
            _held.Add(slot);
        }
    }

    public void Give(int slot)
    {
        lock (_free)
        {
            if (!_held.Contains(slot)) _free.Add(slot);
        }
    }

    string KeptPath => Path.Combine(_root, "slots.json");

    void ReadKept(int slots)
    {
        try
        {
            if (!File.Exists(KeptPath)) return;
            foreach (var (slot, key) in JsonSerializer.Deserialize<Dictionary<int, string>>(File.ReadAllText(KeptPath)) ?? [])
            {
                if (slot >= 1 && slot <= slots) _kept[slot] = key;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // A torn or unreadable file only costs warmth: every slot starts kept for nothing.
            _kept.Clear();
        }
    }

    // Under _free.
    void WriteKept()
    {
        try
        {
            File.WriteAllText(KeptPath, JsonSerializer.Serialize(_kept));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Remembered in memory for this run.
        }
    }

    // A slot at the default branch's tip, clean of everything git tracks or does not ignore. With a
    // commit, the slot goes straight to it instead: a slot that already holds that work is not taken to
    // the tip and back, which would touch every file the two differ in and build them again.
    public Task<string> Prepare(int slot, string? commit = null)
    {
        return PrepareAt(SlotPath(slot), commit);
    }

    // The doctrine a reviewer judges against: the default branch's tree beside the PR head it reads.
    public Task<string> PrepareDoctrine(int slot)
    {
        return PrepareAt(Path.Combine(_root, $"doctrine-{slot}"));
    }

    // The clone's configuration and hooks are the harness's alone: a seat shares the common git
    // directory, so whatever it planted there is gone before the harness runs git in it again.
    public async Task Restore()
    {
        if (!Directory.Exists(Bare)) return;
        await _git.WaitAsync();
        try
        {
            await WriteConfig();
        }
        finally
        {
            _git.Release();
        }
    }

    // What the platform decides about its filesystem, measured once on a throwaway clone: the
    // shared config is the seat's to write, so nothing is read back from it.
    string[]? _platform;

    async Task<string[]> Platform()
    {
        if (_platform is not null) return _platform;
        var probe = Path.Combine(_root, "probe.git");
        if (Directory.Exists(probe)) Directory.Delete(probe, recursive: true);
        await Shell.Git(_root, "init", "-q", "--bare", probe);
        var lines = new List<string>();
        foreach (var key in new[] { "core.filemode", "core.symlinks", "core.ignorecase", "core.precomposeunicode" })
        {
            var r = await Shell.Run("git", ["config", "--file", Path.Combine(probe, "config"), "--get", key], _root);
            if (r.ExitCode == 0) lines.Add($"\t{key["core.".Length..]} = {r.Output.Trim()}");
        }
        Directory.Delete(probe, recursive: true);
        return _platform = [.. lines];
    }

    static string Quote(string value)
    {
        return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    // Caller holds _git. The file is written whole, never edited.
    async Task WriteConfig()
    {
        var config = Path.Combine(Bare, "config");
        var text = new StringBuilder();
        text.Append("[core]\n\trepositoryformatversion = 0\n\tbare = true\n");
        foreach (var line in await Platform()) text.Append(line).Append('\n');
        // A slot checks files out as the repository holds them (LF), as on Linux: a CRLF checkout
        // makes a test reading a file or a template see bytes CI never sees.
        text.Append("\tautocrlf = false\n\teol = lf\n");
        text.Append($"[remote \"origin\"]\n\turl = {Quote(_repoUrl)}\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n");
        // The empty helper first resets the list: a machine-wide helper (Git Credential Manager
        // under WSL) would wait on a window.
        text.Append("[credential]\n\thelper = \"\"\n");
        if (_credential is not null) text.Append($"\thelper = {Quote(_credential)}\n");
        // Commits attribute by email, whoever's token pushes.
        text.Append($"[user]\n\tname = {Quote(_name)}\n\temail = {Quote(_email)}\n");

        var fresh = config + ".harness";
        File.WriteAllText(fresh, text.ToString());
        File.Move(fresh, config, overwrite: true);

        var hooks = Path.Combine(Bare, "hooks");
        if (Directory.Exists(hooks)) Directory.Delete(hooks, recursive: true);
        // Attributes outrank the tree's own .gitattributes: a filter or an eol named there would
        // change what a checkout writes. info/exclude stays, it only hides files from git.
        var attributes = Path.Combine(Bare, "info", "attributes");
        if (File.Exists(attributes)) File.Delete(attributes);
        var worktrees = Path.Combine(Bare, "worktrees");
        var dirs = Directory.Exists(worktrees) ? Directory.GetDirectories(worktrees).Prepend(Bare) : [Bare];
        foreach (var d in dirs) File.Delete(Path.Combine(d, "config.worktree"));
    }

    // A step that throws here is the machine's, not the job's: it says which, as a WorkspaceFault.
    async Task<string> PrepareAt(string path, string? commit = null)
    {
        var step = "clone";
        try
        {
            await _git.WaitAsync();
            try
            {
                await Mirror(s => step = s);
                // A local story branch left by an earlier job would shadow the remote one a
                // later round must continue; every branch not checked out in a slot goes, unless it holds commits no remote has.
                step = "branch sweep";
                var heads = await Shell.Git(Bare, "for-each-ref", "--format=%(refname:short)", "refs/heads");
                foreach (var head in heads.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (head == _branch) continue;
                    // A branch with commits no remote ref holds is unpushed work: it stays.
                    var unpushed = await Shell.Run("git", ["rev-list", "--count", $"refs/heads/{head}", "--not", "--remotes"], Bare);
                    if (unpushed.ExitCode == 0 && int.TryParse(unpushed.Output.Trim(), out var n) && n > 0) continue;
                    await Shell.Run("git", ["branch", "-D", head], Bare);
                }

                if (!Directory.Exists(Path.Combine(path, ".git")) && !File.Exists(Path.Combine(path, ".git")))
                {
                    step = "worktree add";
                    await Shell.Git(Bare, "worktree", "prune");
                    await Shell.Git(Bare, "worktree", "add", "-f", "--detach", path, Tip);
                }
            }
            finally
            {
                _git.Release();
            }

            var dir = path;
            step = "checkout";
            await Shell.Run("git", ["merge", "--abort"], dir);
            await Shell.Run("git", ["rebase", "--abort"], dir);
            var at = commit ?? Tip;
            await Shell.Git(dir, "checkout", "-q", "--detach", "-f", at);
            step = "reset";
            await Shell.Git(dir, "reset", "--hard", "-q", at);
            step = "clean";
            await Shell.Git(dir, "clean", "-ffd", "-q");
            // Git ignores the seat's folder, so the clean keeps it: the last job's dossier and ending are not the
            // next one's to read, whatever kind either is.
            step = $"reset {SeatFolder}";
            await Shell.Remove(Path.Combine(dir, SeatFolder), RunsAs);
            return dir;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The mirror is every job's: its failure pauses the harness (HarnessLoop.Sail), the rest is this machine's.
            if (step is "clone" or "config" or "fetch") throw new SharedStepException($"the mirror {step}", e.Message, Probe, e);
            throw new WorkspaceFault(step, e);
        }
    }

    // The shared mirror, cloned once and fetched before every job. Caller holds _git.
    async Task Mirror(Action<string> at)
    {
        at("clone");
        if (!Directory.Exists(Bare))
        {
            // The clone carries its own helpers: the repository's config does not exist yet, and a
            // machine-wide helper (Git Credential Manager under WSL) would wait on a window.
            try
            {
                await Shell.Git(_root, ["-c", "credential.helper=", .. Helper(), "clone", "--bare", _repoUrl, Bare]);
            }
            catch
            {
                if (Directory.Exists(Bare)) Directory.Delete(Bare, recursive: true);
                throw;
            }
        }
        at("config");
        await WriteConfig();
        at("fetch");
        await Shell.Git(Bare, [.. Guard, "fetch", "--prune", "-q", _repoUrl, "+refs/heads/*:refs/remotes/origin/*"]);
    }

    // The mirror's step again, alone: the pass that finds it passing lifts the pause it caused.
    async Task Probe()
    {
        await _git.WaitAsync();
        try
        {
            await Mirror(_ => { });
        }
        finally
        {
            _git.Release();
        }
    }
}
