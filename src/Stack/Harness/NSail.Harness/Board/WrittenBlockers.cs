// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using NSail.Harness.Repositories;

namespace NSail.Harness.Board;

// The blockers of a story. An analysis says them in a file, `waits.txt`, a `#<n>` a line: its prose links
// nothing, since it also names what the story does not wait for (Unfiled finds one it forgot to file).
// Words are read where there is no file: a story no analysis shaped, a builder's wall or hand-off, and the
// `Blocked by #<n>` of a split's part (Declared). Only a link the board keeps holds a story, so one written in
// prose — `blocked by #<n>`, `waits on #<n>`, `waits for #<n>`, `depends on #<n>`, or a `Waits:` line —
// would let it be built before what it needs has landed. A `Waits` line is the analyst's heading
// (`Waits:`, `Waits —`): a line that waits on or for something is the phrase's, read to its clause's
// end, so a story it only mentions further on blocks nothing. A `Waits` line that answers nothing
// (`nothing`, `none`, `nada`, `ninguna`, `ninguno`) names no blocker, whatever else it mentions. A
// reference to another repository (`<repo>#<n>`) is not this board's to link.
public static partial class WrittenBlockers
{
    // The rest of the clause after the phrase holds its references.
    [GeneratedRegex(@"\b(?:blocked\s+by|waits?\s+(?:on|for)|depends\s+on)\b(?<refs>[^.\n;]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Phrase();

    [GeneratedRegex(@"^\W*waits\b(?!\s+(?:on|for)\b)(?<refs>.*)$",RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex WaitsLine();

    [GeneratedRegex(@"^\W*waits\W*(?:nothing|none|nada|ninguna|ninguno)\b.*$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NothingLine();

    [GeneratedRegex(@"(?<![\w/#])(?<key>[\w.-]*)#(?<n>\d+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Reference();

    // The stories the text names as blockers, once each, in order: those with no key or this board's.
    public static IReadOnlyList<int> Named(string text, string key)
    {
        var nothing = NothingLine().Matches(text).ToList();
        bool OffANothingLine(Match m)
        {
            return !nothing.Any(n => m.Index >= n.Index && m.Index < n.Index + n.Length);
        }
        var refs = Phrase().Matches(text).Where(OffANothingLine).Select(m => m.Groups["refs"].Value)
            .Concat(WaitsLine().Matches(text).Where(OffANothingLine).Select(m => m.Groups["refs"].Value));
        return refs.SelectMany(r => Reference().Matches(r))
            .Where(m => m.Groups["key"].Value.Length == 0 || string.Equals(m.Groups["key"].Value, key, StringComparison.OrdinalIgnoreCase))
            .Select(m => int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .Where(n => n > 0)
            .Distinct()
            .ToList();
    }

    // The rest of a phrase that opens with its references and holds nothing else.
    [GeneratedRegex(@"(?<!\bnot\s+)\bblocked\s+by\s+(?<refs>[\w.-]*#\d+(?:(?:\s*,\s*(?:and\s+)?|\s+and\s+)[\w.-]*#\d+)*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();

    // The blockers the text declares: `Blocked by #<n>`, one or a list of them right after the words.
    public static IReadOnlyList<int> Declared(string text, string key)
    {
        return Named(string.Join('\n', Declaration().Matches(text).Select(m => $"blocked by {m.Groups["refs"].Value}")), key);
    }

    // The blockers an analysis names in words and files nowhere: none once it left a `waits.txt` (`written`), an
    // empty one included.
    public static IReadOnlyList<int> Unfiled(string text, string? written, string key)
    {
        return written is null ? Named(text, key) : [];
    }

    // Links every blocker the text names.
    public static Task<IReadOnlyList<int>> Link(IBoard board, int story, string text, string key, CancellationToken ct = default, RepositorySet? repos = null)
    {
        return Link(board, story, Named(text, key), ct, repos);
    }

    // Links every one of these blockers that the board does not link yet, and holds the story
    // (`blocked`) while any named blocker has not landed — for one merged in a pinned repository,
    // while no release of it holds the merge (`repos`). Answers the blockers still open.
    public static async Task<IReadOnlyList<int>> Link(IBoard board, int story, IReadOnlyList<int> blockers, CancellationToken ct = default, RepositorySet? repos = null)
    {
        return (await Tie(board, story, blockers, ct, repos)).Open;
    }

    // Link, answering too the blockers the board links to the story, landed ones included.
    public static async Task<(IReadOnlyList<int> Linked, IReadOnlyList<int> Open)> Tie(IBoard board, int story, IReadOnlyList<int> blockers, CancellationToken ct = default, RepositorySet? repos = null)
    {
        var named = blockers.Where(n => n != story).Distinct().ToList();
        if (named.Count == 0) return ([], []);
        var linked = (await board.BlockedBy(story, ct)).ToHashSet();
        var open = new List<int>();
        foreach (var n in named)
        {
            string? stage;
            try
            {
                if (!linked.Contains(n)) await board.Block(story, n, ct);
                linked.Add(n);
                stage = await OpenStage(board, n, ct);
            }
            // A number that names no story (a PR, a typo) blocks nothing, nor does one the provider failed to read.
            catch (ProviderException)
            {
                continue;
            }
            // Outside the catch: a release the provider failed to read is not one that holds the merge.
            if (!await LandedAt(stage, n, repos, ct)) open.Add(n);
        }
        if (open.Count > 0) await board.AddLabels(story, Labels.Blocked);
        return ([.. named.Where(linked.Contains)], open);
    }

    // Whether a story another waits on has landed, as `blocked` is lifted: closed, or out of the stages that
    // build — one merged in a pinned repository once a release of it holds the merge (`repos`). A number the
    // provider answers names no story (a 404, a pull request) has nothing to land; a read the provider failed
    // (a limit, a 5xx, a lost call: HarnessLoop.ProviderWait) says nothing of the story and throws.
    public static async Task<bool> Landed(IBoard board, int n, CancellationToken ct = default, RepositorySet? repos = null)
    {
        string? stage;
        try
        {
            stage = await OpenStage(board, n, ct);
        }
        catch (ProviderException e) when (HarnessLoop.ProviderWait(e) is null)
        {
            return true;
        }
        return await LandedAt(stage, n, repos, ct);
    }

    // The stage of an open story; null for a closed one.
    static async Task<string?> OpenStage(IBoard board, int n, CancellationToken ct)
    {
        return (await board.Story(n, ct)).Open ? await board.StageOf(n, ct) : null;
    }

    static async Task<bool> LandedAt(string? stage, int n, RepositorySet? repos, CancellationToken ct)
    {
        if (stage is null) return true;
        if (!Stages.Landed.Contains(stage)) return false;
        return stage != Stages.Merged || repos is null || !await repos.AwaitsRelease(n, ct);
    }
}
