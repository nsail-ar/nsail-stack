// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using NSail.Harness.Api;

namespace NSail.Harness.Lanes;

// Whether Playwright's Chromium launches in a slot the way a seat's suite would launch it: as the seat's
// account, with the seat's environment, through the Playwright library a suite of the slot built (the
// newest `Microsoft.Playwright.dll` under a `bin`), whose own CLI launches the browser headless and
// captures a blank page. A failed slot gets no build round (HarnessLoop.Place) until a check passes there
// again; a slot with no library built yet is unchecked and holds nothing, and a check that launches nothing
// keeps the last verdict one that launched gave. A launch that fails has the same library's CLI bring the
// Chromium revision it wants, as the seat, as a suite does on its first run, and launches once more: a
// Playwright bump leaves the seat's cache a revision behind, and a held slot never runs that suite. It
// never installs system libraries: those need root, a hand's step. Each launch carries the node Playwright
// drives through, the machine's (PlaywrightNode), as a suite's does: lent again to a launch whose kept
// environment has none, so a version read that failed at start does not hold the check on the bundled node.
public sealed class BrowserCheck(Func<int, IReadOnlyList<string>> slotDirs, Func<CancellationToken, Task<IDictionary<string, string>>> seatEnv, Func<string?> runAs, ILogger log)
{
    // How a check runs a command: the file, its arguments, its folder, its environment, account and time limit.
    public delegate Task<ShellResult> Runner(string file, IReadOnlyList<string> args, string dir, IDictionary<string, string> env, string? runAs, TimeSpan timeout, CancellationToken ct);

    // A headless launch of a blank page.
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    // Bringing a revision is a real download (Chromium and its headless shell, a few hundred MB) that
    // restarts from nothing on the next check if it is cut: this budget keeps a slow link at a fifth of
    // a megabyte a second.
    public static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(20);

    // The launch's last lines a failure keeps.
    const int ErrorLines = 8;

    const string Library = "Microsoft.Playwright.dll";

    static readonly string[] Skipped = ["node_modules", "obj"];

    readonly ConcurrentDictionary<int, SlotBrowser> _slots = new();

    // The reason a check last launched nothing, warned once.
    readonly ConcurrentDictionary<int, string> _why = new();

    // The seat's environment, kept once built: it does not change between checks, and a pass and a forced
    // round may check at once.
    IDictionary<string, string>? _env;
    readonly SemaphoreSlim _envGate = new(1, 1);

    public Runner Run { get; init; } = (file, args, dir, env, account, timeout, ct) => Shell.Run(file, args, dir, env, timeout, ct: ct, runAs: account);

    // Lends a launch's environment the machine's node when it carries none.
    public Func<IDictionary<string, string>, CancellationToken, Task> LendNode { get; init; } = (env, ct) => PlaywrightNode.Lend(env, log, ct);

    public IReadOnlyList<SlotBrowser> Slots => [.. _slots.Values.OrderBy(s => s.Slot)];

    // The machine-wide failure last logged, so each one is logged once.
    string? _machineLogged;
    readonly Lock _machineGate = new();

    // The check's own failure when every slot it knows failed: one line for the machine, naming the slots and
    // their shared error, so a check broken for every slot is read at once rather than slot by slot. A slot
    // that passed or holds nothing (no library built) keeps it null. The hold on each slot is unchanged.
    public string? MachineFailure
    {
        get
        {
            var slots = Slots;
            if (slots.Count == 0 || slots.Any(s => s.State != SlotBrowser.Failed)) return null;
            var errors = slots.Select(s => s.Error ?? "").Distinct().ToList();
            var error = errors.Count == 1 ? errors[0] : $"{errors[0]} (and {errors.Count - 1} other errors)";
            return $"browser check fails on every slot ({Range(slots.Select(s => s.Slot))}): {error}";
        }
    }

    // Logs the machine-wide failure once when it appears, and once more when a slot passes again.
    public void ReportMachine()
    {
        var failure = MachineFailure;
        lock (_machineGate)
        {
            if (failure == _machineLogged) return;
            if (failure is not null) log.LogError("{Failure} — no build round starts on this machine until a launch passes", failure);
            else log.LogInformation("the browser check no longer fails on every slot: build rounds go where it passes");
            _machineLogged = failure;
        }
    }

    static string Range(IEnumerable<int> slots)
    {
        var all = slots.Order().ToList();
        return all.Count > 1 && all[^1] - all[0] == all.Count - 1 ? $"{all[0]}–{all[^1]}" : string.Join(", ", all);
    }

    public bool Failed(int slot)
    {
        return _slots.TryGetValue(slot, out var s) && s.State == SlotBrowser.Failed;
    }

    // Whether a build round may go on this slot: one checked ok stays so; any other is checked now.
    public async Task<bool> Usable(int slot, CancellationToken ct = default)
    {
        if (_slots.TryGetValue(slot, out var s) && s.State == SlotBrowser.Ok) return true;
        return (await Check(slot, ct)).State != SlotBrowser.Failed;
    }

    // A slot's check, kept for the status. A slot that turns failed is logged once, with its error; one
    // that passes again is logged as fixed. One that launched nothing (no library built, no seat's
    // environment, no process) proves nothing, so a failed slot stays failed: its browser lives in the
    // seat's home, not in what the slot last built.
    public async Task<SlotBrowser> Check(int slot, CancellationToken ct = default)
    {
        var result = await Launch(slot, ct);
        var was = _slots.GetValueOrDefault(slot);
        if (result is { State: SlotBrowser.Unchecked, Error: { } why } && _why.GetValueOrDefault(slot) != why)
        {
            _why[slot] = why;
            log.LogWarning("slot {Slot}: the browser check could not launch anything, so it proves nothing: {Error}", slot, why);
        }
        if (result.State == SlotBrowser.Unchecked && was?.State == SlotBrowser.Failed) return was;
        _slots[slot] = result;
        if (result.State == SlotBrowser.Failed && was?.State != SlotBrowser.Failed)
        {
            log.LogError("slot {Slot}: Playwright's Chromium does not launch, and bringing its revision did not fix it — no build round starts there until it does: {Error}", slot, result.Error);
        }
        else if (result.State == SlotBrowser.Ok && was?.State == SlotBrowser.Failed)
        {
            log.LogInformation("slot {Slot}: the browser check passes again — build rounds go there", slot);
        }
        return result;
    }

    async Task<SlotBrowser> Launch(int slot, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var dirs = slotDirs(slot).Where(Directory.Exists).ToList();
        // The newest library that sits beside a suite's own runtime files.
        var found = dirs.SelectMany(Libraries).OrderByDescending(File.GetLastWriteTimeUtc)
            .Select(library => (Library: library, Suite: SuiteAt(Path.GetDirectoryName(library)!))).FirstOrDefault(f => f.Suite is not null);
        if (found is not (var library, { } suite)) return new SlotBrowser { Slot = slot, State = SlotBrowser.Unchecked, At = now };
        var at = Path.GetDirectoryName(library)!;

        Dictionary<string, string> env;
        try
        {
            env = new Dictionary<string, string>(await SeatEnv(ct)) { ["PLAYWRIGHT_DRIVER_SEARCH_PATH"] = at };
            await LendNode(env, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Nothing was launched: the browser is neither proven nor refused.
            return new SlotBrowser { Slot = slot, State = SlotBrowser.Unchecked, Error = $"the seat's environment: {e.Message}", At = now };
        }
        ShellResult r;
        try
        {
            r = await Screenshot(slot, at, suite, library, dirs[0], env, ct);
            if (ErrorOf(r) is not { } launch) return new SlotBrowser { Slot = slot, State = SlotBrowser.Ok, At = now };
            // With the revision already in the cache it downloads nothing, and the verdict is the launch's.
            var install = await Run("dotnet", [.. Exec(at, suite, library), "install", "chromium"], dirs[0], env, runAs(), InstallTimeout, ct);
            ct.ThrowIfCancellationRequested();
            // The launch's lines stay: a browser that does not start for a system library fails here too when the download does.
            if (ErrorOf(install) is { } failed) return new SlotBrowser { Slot = slot, State = SlotBrowser.Failed, Error = $"{launch} — install chromium: {failed}", At = now };
            r = await Screenshot(slot, at, suite, library, dirs[0], env, ct);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            return new SlotBrowser { Slot = slot, State = SlotBrowser.Unchecked, Error = $"dotnet did not start: {e.Message}", At = now };
        }
        if (ErrorOf(r) is not { } error) return new SlotBrowser { Slot = slot, State = SlotBrowser.Ok, At = now };
        return new SlotBrowser { Slot = slot, State = SlotBrowser.Failed, Error = error, At = now };
    }

    async Task<ShellResult> Screenshot(int slot, string at, string suite, string library, string dir, IDictionary<string, string> env, CancellationToken ct)
    {
        // The capture is thrown away: only the launch is the check. Playwright picks the image type from
        // the path's extension and refuses one without it, so not /dev/null.
        var capture = CapturePath(slot);
        try
        {
            var r = await Run("dotnet", [.. Exec(at, suite, library), "screenshot", "--browser", "chromium", "about:blank", capture], dir, env, runAs(), Timeout, ct);
            // A host's stop signals the whole unit at once: the launch can die of it (exit 143) before
            // the token is cancelled, and that is the stop's, not a failed slot.
            ct.ThrowIfCancellationRequested();
            return r;
        }
        finally
        {
            Discard(capture);
        }
    }

    // The library's CLI, loaded with the runtime files of the suite beside it.
    static string[] Exec(string at, string suite, string library)
    {
        return ["exec", "--runtimeconfig", Path.Combine(at, $"{suite}.runtimeconfig.json"), "--depsfile", Path.Combine(at, $"{suite}.deps.json"), library];
    }

    // Resolved by the Harness and written by the seat: Shell hands TMP, TEMP and TMPDIR down to the seat's
    // process, so both read the same temp folder, and on Linux any account may write there.
    internal static string CapturePath(int slot)
    {
        return Path.Combine(Path.GetTempPath(), $"browser-check-{slot}.png");
    }

    // The seat may be another account than the Harness's, and a capture it left behind is overwritten
    // by its next check anyway.
    static void Discard(string capture)
    {
        try
        {
            File.Delete(capture);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    async Task<IDictionary<string, string>> SeatEnv(CancellationToken ct)
    {
        await _envGate.WaitAsync(ct);
        try
        {
            return _env ??= await seatEnv(ct);
        }
        finally
        {
            _envGate.Release();
        }
    }

    // The suite whose runtime files sit in a library's folder, which `dotnet exec` loads it with.
    internal static string? SuiteAt(string at)
    {
        return Directory.EnumerateFiles(at, "*.deps.json").Select(f => Path.GetFileName(f)[..^".deps.json".Length])
            .FirstOrDefault(n => File.Exists(Path.Combine(at, $"{n}.runtimeconfig.json")) && File.Exists(Path.Combine(at, $"{n}.dll")));
    }

    // The launch's last lines, without the banner Playwright draws around its advice; null when it launched.
    internal static string? ErrorOf(ShellResult r)
    {
        return r.Failure(ErrorLines, l => !l.Any(c => c is >= '─' and <= '╿'));
    }

    // Every Playwright library a build left in a slot: under a `bin`, down to `bin/{configuration}/{framework}/{runtime}`,
    // never in what git or npm keep.
    static IEnumerable<string> Libraries(string root)
    {
        var pending = new Stack<(string Dir, int Depth, int InBin)>([(root, 0, -1)]);
        while (pending.Count > 0)
        {
            var (dir, depth, inBin) = pending.Pop();
            if (inBin >= 0 && File.Exists(Path.Combine(dir, Library))) yield return Path.Combine(dir, Library);
            if (depth >= 12 || inBin >= 3) continue;
            List<string> subs;
            try
            {
                subs = Directory.EnumerateDirectories(dir).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var sub in subs)
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') || Skipped.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                pending.Push((sub, depth + 1, inBin >= 0 ? inBin + 1 : string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase) ? 0 : -1));
            }
        }
    }
}
