// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using NSail.Harness.Repositories;

namespace NSail.Harness;

// The harness's own protocol on a PR's thread, in HTML comments people do not see: the gate's verdict
// at a head (`harness:gate:<green|red>:<sha>`, or `harness:gate:waits:<sha>:<main>`; `harness:gate:saturated:<sha>`, `harness:gate:late:<sha>`, `harness:gate:failed:<sha>:<main>:<set>`, `harness:gate:lapsed:<sha>`, `harness:gate:whole:<sha>`, `harness:gate:by:<sha>:<machine>:<version>` and the stack beside a verdict are no verdict) and the reviewer's (`<review marker>:<clean|findings>:<sha>`; `<review marker>:answered:<sha>` is a builder's words answering findings at an unchanged head), and `harness:unlinked-pr` on a PR that names no story.
// A marker counts only as a whole HTML comment on its own line, written by the harness's own login or
// by one of the fleet's (`authors`).
public sealed class Markers(string review, IReadOnlyCollection<string>? authors = null)
{
    readonly IReadOnlyCollection<string> _authors = authors ?? [];

    // The commit statuses the harness keeps its verdicts in: the gate (on a PR head and on main), a
    // product's suite and its day's cut tried (on main's head), the last QA drain (on main's head).
    public const string GateContext = "harness/gate";
    public const string QaContext = "harness/qa";

    // A clean read by a reviewer that does not merge (a Review worker with Merge off), on the PR head.
    public const string ReviewContext = "harness/review";

    public static string SuiteContext(string product)
    {
        return $"harness/suite/{product}";
    }

    public static string CutContext(string product)
    {
        return $"harness/cut/{product}";
    }

    // A release asks for a check's suite at this commit (ReleaseIssues.Asked): the check is due until
    // its verdict stands on that commit or a newer one.
    public static string AskedContext(string product)
    {
        return $"harness/suite/{product}/asked";
    }

    // A rehearsal tried (run or skipped), on main's head: a firing is not rehearsed twice, whichever harness tried it.
    public static string RehearsedContext(string product)
    {
        return $"harness/rehearsal/{product}";
    }

    // A cut at work: failure (a state the marks read), renewed every beat while a harness runs it; success once it let go.
    // A story's or a cut's lock is renewed on the same beat (HarnessLoop.KeepLocks).
    public static readonly TimeSpan ClaimBeat = TimeSpan.FromMinutes(10);

    // A claim or a lock not renewed for this long belongs to a harness that died: any harness may take it.
    public static readonly TimeSpan ClaimLapse = ClaimBeat * 3;

    public static string HeldContext(string product)
    {
        return $"harness/cut/{product}/held";
    }

    // A scheduled worker's run done (a Standup's mail, a Packages' prune), on main's head: a firing is not
    // run twice, whichever harness ran it.
    public static string ScheduledContext(Planning.WorkKind kind, string worker)
    {
        return $"harness/{kind.ToString().ToLowerInvariant()}/{worker}";
    }

    // What a dead voyage's comment on the story carries, so the next one can count them.
    public const string Voyage = "<!-- harness:voyage -->";

    // Beside the voyage marker on the comment that stalls a story for its dead voyages: the voyages
    // before it are spent, whichever harness reads them and however late its read of the lift is.
    public const string DeadStalled = "<!-- harness:dead-stalled -->";

    // Beside the voyage marker: when the voyage started, so a push before it forgives nothing (DevJob.Count).
    public static string VoyageFrom(DateTimeOffset at)
    {
        return $"<!-- harness:voyage-from:{at.ToUnixTimeSeconds()} -->";
    }

    // On the one comment a voyage that ended on its own leaves on the story, however it ended: how many
    // voyages a story used (StoryCounts). Never the voyage marker, which only a dead one carries.
    public const string Sailed = "<!-- harness:sailed -->";

    // Beside it, on the comment a voyage leaves only to say it ended: it is no word between two others (InARow),
    // as a voyage that said nothing on the story never was.
    public const string SailedOnly = "<!-- harness:sailed-only -->";

    // When the voyage whose comment this is started; null on a comment that does not say, or one not the harness's.
    public DateTimeOffset? VoyageFromOf(Board.StoryComment comment, string login)
    {
        var mine = Mine(comment.Author, login);
        if (!mine) return null;
        var found = Regex.Matches(comment.Body, @"^<!-- harness:voyage-from:(\d+) -->[ \t]*\r?$", RegexOptions.Multiline).LastOrDefault();
        return found is null ? null : DateTimeOffset.FromUnixTimeSeconds(long.Parse(found.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    // On every comment and PR description that carries a builder's words: when its turn started, so the
    // next turn's dossier lays in full what came since (StoryDossier.WriteTurn).
    public static string TurnFrom(DateTimeOffset at)
    {
        return $"<!-- harness:turn-from:{at.ToUnixTimeSeconds()} -->";
    }

    // When the turn whose words these are started; null on a text that does not say, or one not the harness's.
    public DateTimeOffset? TurnFromOf(string author, string body, string login)
    {
        if (!Mine(author, login)) return null;
        var found = Regex.Matches(body, @"^<!-- harness:turn-from:(\d+) -->[ \t]*\r?$", RegexOptions.Multiline).LastOrDefault();
        return found is null ? null : DateTimeOffset.FromUnixTimeSeconds(long.Parse(found.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    // On a builder's question left for a ruling.
    public const string Asked = "<!-- harness:asked -->";

    // An analysis that ended without a verdict, and a job that broke: counted the same way.
    public const string AnalysisDied = "<!-- harness:analysis-died -->";

    // On the comment that says a job ended on the provider, with what ended it: a push that did not reach the
    // remote, a seat whose process left no result, its agent's API. The story's next such ending reads it
    // (JobContext.ProviderEnded).
    public const string UndeliveredPush = "push";
    public const string SilentSeat = "seat";
    public const string FailedApi = "api";

    public static string ProviderEnded(string kind)
    {
        return $"<!-- harness:provider-ended:{kind} -->";
    }

    // Added to the comment that said the agent's API failed the story's seat, once a seat of the story got past it:
    // until then that comment speaks for every try (JobContext.ProviderEnded).
    public const string ProviderBack = "<!-- harness:provider-back -->";

    // On the comment of an ending that is not the story's (the machine's, the provider's, a stop, nothing to do):
    // it is no word between two others (InARow), so what the story counts neither grows nor starts over by it.
    public const string Uncounted = "<!-- harness:uncounted -->";

    // On the comment that names the parts a story sent to other repositories: one story sends them once.
    public const string Elsewhere = "<!-- harness:elsewhere -->";
    // Beside it: the parts it filed, so a later `elsewhere` waits until each has landed.
    public static string ElsewhereParts(IEnumerable<int> parts)
    {
        return $"<!-- harness:elsewhere-parts:{string.Join(',', parts)} -->";
    }

    // The parts an elsewhere comment filed: those its parts marker names, else (a comment said before
    // the marker existed) every reference in it.
    public static IReadOnlyList<int> ElsewherePartsOf(string body)
    {
        var line = ElsewherePartsLine.Match(body);
        var refs = line.Success ? line.Groups[1].Value.Split(',') : Regex.Matches(body, @"#(\d+)\b").Select(m => m.Groups[1].Value);
        return [.. refs.Select(r => int.Parse(r, System.Globalization.CultureInfo.InvariantCulture)).Distinct()];
    }

    static readonly Regex ElsewherePartsLine = new(@"^<!-- harness:elsewhere-parts:(\d+(?:,\d+)*) -->[ \t]*\r?$", RegexOptions.Multiline);

    // On the comment that names the story the harness opened for the root cause of this one's failure (an
    // analysis's `root/`): one story opens its root once.
    public static string Root(int story)
    {
        return $"<!-- harness:root:{story} -->";
    }

    // The root the story's thread names, said by this harness or one of the fleet; null with none.
    public int? RootOf(IEnumerable<Board.StoryComment> comments, string login)
    {
        return comments.Where(c => Mine(c.Author, login)).OrderBy(c => c.At).SelectMany(c => RootLine.Matches(c.Body))
            .Select(m => (int?)int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).LastOrDefault();
    }

    static readonly Regex RootLine = new(@"^<!-- harness:root:(\d{1,9}) -->[ \t]*\r?$", RegexOptions.Multiline);

    // On what a builder's `elsewhere`, `done` or red's question says on a story with a PR open, which marks it
    // `stalled` only so the analysis reads it: no death. On a product's red's `elsewhere`, PR or none: until the
    // analysis answers, its two hours revert nothing.
    public const string ElsewhereAsked = "<!-- harness:elsewhere-asked -->";

    // On the comment that holds a `stalled` story for a hand (the analyst's or the builder's `hand`, a wall that
    // names no story, a stall nothing moved since the one before, a PR red again past its fourth red): no analysis
    // takes it until a hand lifts `stalled`.
    public const string HandHeld = "<!-- harness:hand-held -->";

    // On the comment that stalls a story for its PR's fourth own red with no green between: the PR's next own red
    // with no green and no hand's lift since holds it for a hand (GateJob).
    public static string RedsStalled(int pr)
    {
        return $"<!-- harness:reds-stalled:{pr} -->";
    }

    // On the comment that says the harness is about to take this hold off by its own rules (Lifts): the
    // removal it announces is no hand's.
    public static string Lifting(string label)
    {
        return $"<!-- harness:lifting:{label} -->";
    }

    // The announced lift did not happen and the label is still on: the next one is a hand's.
    public static string LiftWithdrawn(string label)
    {
        return $"<!-- harness:lift-withdrawn:{label} -->";
    }

    // Beside either, on a comment that says nothing else: it is no word between two others (InARow).
    public const string LiftOnly = "<!-- harness:lift-only -->";

    // On a stall round's `ready`: when that stall was labeled, and the story's blockers landed by then, which the
    // next stall is weighed against.
    public static string StallRead(DateTimeOffset stalled, IEnumerable<int> landed)
    {
        return $"<!-- harness:stall-read:{stalled.ToUnixTimeSeconds()}:{string.Join(',', landed)} -->";
    }

    // The newest stall read said since `since`; null with none.
    public (DateTimeOffset Stalled, IReadOnlySet<int> Landed)? StallReadOf(IEnumerable<Board.StoryComment> comments, string login, DateTimeOffset? since)
    {
        var found = comments.Where(c => (since is null || c.At > since) && Mine(c.Author, login)).OrderBy(c => c.At)
            .Select(c => StallReadLine.Matches(c.Body).LastOrDefault()).LastOrDefault(m => m is not null);
        if (found is null) return null;
        var at = DateTimeOffset.FromUnixTimeSeconds(long.Parse(found.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        var landed = found.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => int.Parse(r, System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
        return (at, landed);
    }

    static readonly Regex StallReadLine = new(@"^<!-- harness:stall-read:(\d+):((?:\d+(?:,\d+)*)?) -->[ \t]*\r?$", RegexOptions.Multiline);
    // On the comment that says a Merged story has no PR the harness can link: said once, not on every release.
    public const string Unlinked = "<!-- harness:unlinked -->";

    // On the comment that says an open PR of the crew names no story: said once in the PR's life,
    // whichever harness of the fleet says it.
    public const string UnlinkedPr = "<!-- harness:unlinked-pr -->";

    public static bool UnlinkedPrSaid(IEnumerable<string> bodies)
    {
        return bodies.Any(b => Regex.IsMatch(b, $@"^{Regex.Escape(UnlinkedPr)}[ \t]*\r?$", RegexOptions.Multiline));
    }

    public const string Broke = "<!-- harness:broke -->";

    // Beside it on the break that put `stalled` on the story: that stall is the machine's, not the story's.
    public const string BrokeStalled = "<!-- harness:broke-stalled -->";

    // On the comment that says a lit andon stands still with nothing of the release to start.
    public const string AndonStill = "<!-- harness:andon-still -->";

    // On the comment that opened a complex red's revert (CulpritRevert): the head the harness pushed,
    // which lands on green with no read while it is the PR's head.
    public static string Revert(string sha)
    {
        return $"<!-- harness:revert:{sha} -->";
    }

    // On the comment that opened the carry of a fix from its line's branch (DevJob): the head the harness
    // pushed, picked with no hand in it, which lands on green with no read while it is the PR's head. And on the
    // ones that say a merge into a line does not apply on the default branch, or touches files a carry is always
    // read for: each said once per merge.
    public static string Carry(string sha)
    {
        return $"<!-- harness:carry:{sha} -->";
    }

    public static string CarryConflict(string sha)
    {
        return $"<!-- harness:carry-conflict:{sha} -->";
    }

    public static string CarryRead(string sha)
    {
        return $"<!-- harness:carry-read:{sha} -->";
    }

    // A merge into a line's branch settled for the default branch, by its PR's number (Carries): in the description of
    // the carry that brings it there, and on the story where the harness says the default branch takes no carry of it.
    // One line per merge.
    public static string Carried(IEnumerable<int> prs)
    {
        return string.Join("\n", prs.Select(pr => $"<!-- harness:carried:{pr.ToString(CultureInfo.InvariantCulture)} -->"));
    }

    public static IReadOnlyList<int> CarriedIn(string text)
    {
        return [.. CarriedLine.Matches(text).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
    }

    static readonly Regex CarriedLine = new(@"^<!-- harness:carried:([0-9]{1,9}) -->[ \t]*\r?$", RegexOptions.Multiline);

    // On the story, the carry's PR as the harness opened it (DevJob), and that one a hand closed with no merge was
    // said: a carry closed so is not opened again until a hand lifts the hold, and is said once.
    public static string CarryPr(int pr)
    {
        return $"<!-- harness:carry-pr:{pr.ToString(CultureInfo.InvariantCulture)} -->";
    }

    public static int? CarryPrIn(string text)
    {
        return CarryPrLine.Matches(text) is { Count: > 0 } found ? int.Parse(found[^1].Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    // On the story, the PR that merged into its line's branch, as the review that merged it said so: a list of merged
    // PRs that does not show it yet is behind the merge.
    public static string LineMerged(int pr)
    {
        return $"<!-- harness:line-merged:{pr.ToString(CultureInfo.InvariantCulture)} -->";
    }

    public static IReadOnlyList<int> LineMergedIn(string text)
    {
        return [.. LineMergedLine.Matches(text).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
    }

    static readonly Regex LineMergedLine = new(@"^<!-- harness:line-merged:([0-9]{1,9}) -->[ \t]*\r?$", RegexOptions.Multiline);

    static readonly Regex CarryPrLine = new(@"^<!-- harness:carry-pr:([0-9]{1,9}) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static string CarryShut(int pr)
    {
        return $"<!-- harness:carry-shut:{pr.ToString(CultureInfo.InvariantCulture)} -->";
    }

    // On a red: the commit it was found at (ReleaseJob.ReportRed), which a fix still red on main keeps.
    public static string RedAt(string sha)
    {
        return $"<!-- harness:red-at:{sha} -->";
    }

    static readonly Regex RedAtLine = new(@"^<!-- harness:red-at:([0-9a-f]{7,40}) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static string? RedAtOf(string body)
    {
        return RedAtLine.Match(body) is { Success: true } m ? m.Groups[1].Value : null;
    }

    // On the comment of the analysis that rewrote a first red's body: the failed tests that body named. It
    // dates no red, as the failed marker does (ReleaseJob.LitAt).
    public static string RedTests(IEnumerable<string> tests)
    {
        return $"<!-- harness:red-tests {string.Join('|', tests)} -->";
    }

    static readonly Regex RedTestsLine = new(@"^<!-- harness:red-tests ([\w.|]*) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static IReadOnlyList<string> RedTestsOf(string body)
    {
        return RedTestsLine.Match(body) is { Success: true } m ? m.Groups[1].Value.Split('|', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    // On a red: its failed tests that are one case of a theory, by display name, escaped so none ends the marker.
    public static string RedCases(IEnumerable<string> cases)
    {
        return $"<!-- harness:red-cases {string.Join('|', cases.Select(Uri.EscapeDataString))} -->";
    }

    static readonly Regex RedCasesLine = new(@"^<!-- harness:red-cases ([^>\s]*) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static IReadOnlyList<string> RedCasesOf(string body)
    {
        return RedCasesLine.Match(body) is { Success: true } m
            ? m.Groups[1].Value.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList() : [];
    }

    // On the gate verdict of a red's fix at whose head a test the red names is gone by that name: the fix
    // is read, whatever its triage said (ReviewJob.Unread).
    public static string NamedGone(string sha)
    {
        return $"<!-- harness:named-gone:{sha} -->";
    }

    public const string PinCulpritPrefix = "<!-- harness:pin-culprit:";

    // On the comment that names a commit moving a pin as the red's culprit: never reverted, its fix is the
    // pinned repository's.
    public static string PinCulprit(string sha)
    {
        return $"{PinCulpritPrefix}{sha} -->";
    }

    // On the comment that refuses a PR as an obvious fix (ReviewJob.Unread): said once per PR.
    public static string ObviousRefused(int pr)
    {
        return $"<!-- harness:obvious-refused:{pr} -->";
    }

    // On the comment that says the andon's two hours ran out (ReleaseJob.PastCap): the harness acts on
    // them once.
    public const string Capped = "<!-- harness:capped -->";

    // On the comment that holds a red for a hand because a PR of it merged into another branch than the
    // default one (ReleaseJob.Astray): said once per PR.
    public static string RedAstray(int pr)
    {
        return $"<!-- harness:red-astray:{pr} -->";
    }

    // On the comment that holds a red for a hand because its release job still ended idle long after its
    // fix merged (ReleaseJob.Waited): said once per reason, escaped so none ends the marker.
    public static string RedIdle(string why)
    {
        return $"<!-- harness:red-idle:{Uri.EscapeDataString(why)} -->";
    }

    // On a release issue (ReleaseIssues), what its release job said once: the cut it started at a commit,
    // the red it found, the hold it took from that red, why it refused the cut (escaped so none ends the
    // marker), and that it published — an issue that says so is never cut again.
    public static string ReleaseStarted(string sha)
    {
        return $"<!-- harness:release-started:{sha} -->";
    }

    static readonly Regex ReleaseStartedLine = new(@"^<!-- harness:release-started:([0-9a-f]{7,40}) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static string? ReleaseStartedOf(string body)
    {
        return ReleaseStartedLine.Match(body) is { Success: true } m ? m.Groups[1].Value : null;
    }

    public static string ReleaseRed(int red)
    {
        return $"<!-- harness:release-red:{red} -->";
    }

    // On a story built on a line: its branch, at that head, was born on the default branch and is not continued.
    public static string BornOffItsLine(string head)
    {
        return $"<!-- harness:born-off-line:{head} -->";
    }

    // On a release issue: its tag stands with nothing said, and no machine that publishes its product's cut took it.
    public static string ReleaseStands(string tag)
    {
        return $"<!-- harness:release-stands:{tag} -->";
    }

    // On a release issue that opens a line: nothing was published from its cut, for the story whose fix entered an
    // earlier line since the cut began. Said once per merge: a story merged into the line again is said again.
    public static string ReleaseOvertaken(string sha)
    {
        return $"<!-- harness:release-overtaken:{sha} -->";
    }

    // On a release issue that opens a line: the closed story whose fix main lacks, said once per story.
    public static string ReleaseLacks(int story)
    {
        return $"<!-- harness:release-lacks:{story} -->";
    }

    // On a published release issue: a story that wears its milestone is worked again, said once per story.
    public static string ReleaseReturned(int story)
    {
        return $"<!-- harness:release-returned:{story} -->";
    }

    public static string ReleaseHeld(int red, string hold)
    {
        return $"<!-- harness:release-held:{red}:{hold} -->";
    }

    public static string ReleaseRefused(string why)
    {
        return $"<!-- harness:release-refused:{Uri.EscapeDataString(why)} -->";
    }

    public const string ReleasePublished = "<!-- harness:release-published -->";

    // On a release issue whose cut a workflow makes, said before the press: the commit, the version asked
    // of the workflow (none where the workflow numbers the cut) and the release the product stood at. The
    // issue publishes once the code host shows the version (ReleaseDispatch).
    public static string ReleaseDispatched(string sha, string? version, string? before)
    {
        return $"<!-- harness:release-dispatched:{sha}:{version}:{before} -->";
    }

    static readonly Regex ReleaseDispatchedLine = new(@"^<!-- harness:release-dispatched:([0-9a-f]{7,40}):([^\s:>]*):([^\s:>]*) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static (string Sha, string? Version, string? Before)? ReleaseDispatchedOf(string body)
    {
        if (ReleaseDispatchedLine.Match(body) is not { Success: true } m) return null;
        return (m.Groups[1].Value, m.Groups[2].Length == 0 ? null : m.Groups[2].Value, m.Groups[3].Length == 0 ? null : m.Groups[3].Value);
    }

    // On that issue, once per press: nothing came of the press at this commit, and the issue took `hand`.
    public static string ReleaseOverdue(string sha)
    {
        return $"<!-- harness:release-overdue:{sha} -->";
    }

    // On a release issue, what the walk of its published tag said once: the stories that shipped wear its
    // milestone (ShipJob). The milestone stays open until the issue closes, so this is what says the tag
    // was walked.
    public const string ReleaseStamped = "<!-- harness:release-stamped -->";

    // Beside the word that a release issue published: the commit its cut was made at. A preview's version
    // is numbered by its cut, so the walk of a tag finds the preview it is the cut of by the commit it holds.
    public static string ReleaseCut(string sha)
    {
        return $"<!-- harness:release-cut:{sha} -->";
    }

    static readonly Regex ReleaseCutLine = new(@"^<!-- harness:release-cut:([0-9a-f]{7,40}) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static string? ReleaseCutOf(string body)
    {
        return ReleaseCutLine.Match(body) is { Success: true } m ? m.Groups[1].Value : null;
    }

    // Beside the word of a press and the word that a release published: the milestone the issue wore, by
    // its number. From its cut on the release goes by it, whatever the issue wears and however the
    // milestone is titled since; beside the walk's word, the milestone the walk stamped.
    public static string ReleaseMilestone(int number)
    {
        return $"<!-- harness:release-milestone:{number} -->";
    }

    static readonly Regex ReleaseMilestoneLine = new(@"^<!-- harness:release-milestone:(\d{1,9}) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static int? ReleaseMilestoneOf(string body)
    {
        return ReleaseMilestoneLine.Match(body) is { Success: true } m ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    // Beside the word that a release published, and the word that the walk stamped one: the tag it was cut
    // as — a preview's is numbered by its cut, and the stories that shipped in it wear the milestone titled so.
    public static string ReleaseTag(string tag)
    {
        return $"<!-- harness:release-tag:{tag} -->";
    }

    static readonly Regex ReleaseTagLine = new(@"^<!-- harness:release-tag:([^\s>]+) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static string? ReleaseTagOf(string body)
    {
        return ReleaseTagLine.Match(body) is { Success: true } m ? m.Groups[1].Value : null;
    }

    // On a release issue whose product's releases have rings: the address its ring answers at and the build it was
    // given. The newest stands, and the release's stories are walked there (ReleaseRing). The walker's credentials go
    // where it points: a harness reads the word of its own login alone (ReleaseRun), and says it again where another
    // login of the fleet did.
    public static string ReleaseRing(string url, string tag)
    {
        return $"<!-- harness:ring {url} {tag} -->";
    }

    // The release issue said that its walked builds lack this story's fix of an earlier line.
    public static string ReleaseWithout(int story)
    {
        return $"<!-- harness:release-without {story} -->";
    }

    // The release issue said that this build is of what it asked for before its milestone was changed.
    public static string ReleaseOther(string tag)
    {
        return $"<!-- harness:release-other {tag} -->";
    }

    // On a release issue whose product's releases have rings: a build published before its version, and the commit it
    // is of. The newest of what the issue asks for is what its ring takes and, once walked, the commit its version is published at.
    public static string ReleaseBuilt(string tag, string sha)
    {
        return $"<!-- harness:release-built {tag} {sha} -->";
    }

    static readonly Regex ReleaseBuiltLine = new(@"^<!-- harness:release-built ([^\s>]+) ([0-9a-f]{7,40}) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static (string Tag, string Sha)? ReleaseBuiltOf(string body)
    {
        return ReleaseBuiltLine.Match(body) is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    // The ship of a build is done: the stories it moved to Released or gave the release's milestone, whose walk is
    // due since. With no such word the build is still to be shipped on the board, and nothing is said walked.
    public static string BuildShipped(string tag, IEnumerable<int> stories)
    {
        return $"<!-- harness:build-shipped {tag} {string.Join(',', stories)} -->";
    }

    // A release said that it cannot be told whether this build carries these stories; 0 for what it carries at all.
    public static string BuildUnsure(string tag, IEnumerable<int> stories)
    {
        return $"<!-- harness:build-unsure {tag} {string.Join(',', stories)} -->";
    }

    // A release said that these PRs are in a build of it and of no story.
    public static string BuildStrays(IEnumerable<int> prs)
    {
        return $"<!-- harness:build-strays {string.Join(',', prs)} -->";
    }

    static readonly Regex BuildStraysLine = new(@"^<!-- harness:build-strays ([0-9,]+) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static IReadOnlyList<int> BuildStraysOf(string body)
    {
        return BuildStraysLine.Match(body) is { Success: true } m ? [.. m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(n => int.Parse(n, System.Globalization.CultureInfo.InvariantCulture))] : [];
    }

    // A release said that it waits for a story its build carries and no worker takes.
    public static string BuildWaits(int story)
    {
        return $"<!-- harness:build-waits {story} -->";
    }

    static readonly Regex BuildShippedLine = new(@"^<!-- harness:build-shipped ([^\s>]+) ([0-9,]*) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static (string Tag, IReadOnlyList<int> Stories)? BuildShippedOf(string body)
    {
        if (BuildShippedLine.Match(body) is not { Success: true } m) return null;
        return (m.Groups[1].Value, [.. m.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(n => int.Parse(n, System.Globalization.CultureInfo.InvariantCulture))]);
    }

    // The release's ring was asked for at this build: how long it is waited for is counted from here.
    public static string RingAsked(string tag)
    {
        return $"<!-- harness:ring-asked {tag} -->";
    }

    static readonly Regex RingAskedLine = new(@"^<!-- harness:ring-asked ([^\s>]+) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static string? RingAskedOf(string body)
    {
        return RingAskedLine.Match(body) is { Success: true } m ? m.Groups[1].Value : null;
    }

    // The ring failed at this build, and is asked for once more.
    public static string RingFailed(string tag)
    {
        return $"<!-- harness:ring-failed {tag} -->";
    }

    static readonly Regex RingFailedLine = new(@"^<!-- harness:ring-failed ([^\s>]+) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static string? RingFailedOf(string body)
    {
        return RingFailedLine.Match(body) is { Success: true } m ? m.Groups[1].Value : null;
    }

    // The ring waits for a hand, and is asked for again once `hand` is lifted.
    public const string RingHeld = "<!-- harness:ring-held -->";

    // The issue said what its ring waits for, which ends by itself: said again only once the ring was up in between.
    public const string RingWaits = "<!-- harness:ring-waits -->";

    // The ring the issue said gone is still not removed: said once.
    public const string RingStays = "<!-- harness:ring-stays -->";

    // The release's ring is removed to be made anew: how long its removal is waited for is counted from here.
    public const string RingAnew = "<!-- harness:ring-anew -->";

    // The release has no ring any more.
    public const string RingGone = "<!-- harness:ring-gone -->";

    static readonly Regex ReleaseRingLine = new(@"^<!-- harness:ring (https?://[^\s>]+) ([^\s>]+) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static (string Url, string Tag)? ReleaseRingOf(string body)
    {
        return ReleaseRingLine.Match(body) is { Success: true } m && Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out _) ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    // Beside a release's analysis: what the issue asked for as the seat read it (ReleaseBrief.Asks). A cut
    // whose issue asks for something else by then is not made.
    public static string ReleaseAnalyzed(string asks)
    {
        return $"<!-- harness:release-analyzed:{asks} -->";
    }

    static readonly Regex ReleaseAnalyzedLine = new(@"^<!-- harness:release-analyzed:([^\s>]+) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static string? ReleaseAnalyzedOf(string body)
    {
        return ReleaseAnalyzedLine.Match(body) is { Success: true } m ? m.Groups[1].Value : null;
    }

    // Beside a release's analysis: the stories of its scope as the seat read them (ReleaseIssues.InScope),
    // with the ones its own `scope.txt` gave the milestone. A story the scope holds later and this lacks
    // joined after the analysis (ReleaseIssues.Joined).
    public static string ReleaseScope(IEnumerable<int> stories)
    {
        return $"<!-- harness:release-scope:{string.Join(',', stories.Distinct().Order())} -->";
    }

    static readonly Regex ReleaseScopeLine = new(@"^<!-- harness:release-scope:([0-9,]*) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static IReadOnlySet<int>? ReleaseScopeOf(string body)
    {
        return ReleaseScopeLine.Match(body) is { Success: true } m ? m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet() : null;
    }

    // On a release issue, once per set: these stories joined its scope after its analysis read it, so it is
    // analyzed again.
    public static string ReleaseJoined(IEnumerable<int> stories)
    {
        return $"<!-- harness:release-joined:{string.Join(',', stories.Distinct().Order())} -->";
    }

    static readonly Regex ReleaseJoinedLine = new(@"^<!-- harness:release-joined:([0-9,]*) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static IEnumerable<int> ReleaseJoinedOf(string body)
    {
        return ReleaseJoinedLine.Match(body) is { Success: true } m ? m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse) : [];
    }

    // On a release issue, once: its analysis read one thing and the issue asks for another, so it is
    // analyzed again.
    public static string ReleaseChanged(string read, string asks)
    {
        return $"<!-- harness:release-changed:{read}:{asks} -->";
    }

    // On a release issue with no scope: the commit it asked the check its cut needs at — a green from there
    // on is its — and that it closed with nothing published, after which it asks anew.
    public static string ReleaseAsked(string sha)
    {
        return $"<!-- harness:release-asked:{sha} -->";
    }

    static readonly Regex ReleaseAskedLine = new(@"^<!-- harness:release-asked:([0-9a-f]{7,40}) -->[ \t]*\r?$", RegexOptions.Multiline);

    public static string? ReleaseAskedOf(string body)
    {
        return ReleaseAskedLine.Match(body) is { Success: true } m ? m.Groups[1].Value : null;
    }

    public const string ReleaseNothingNew = "<!-- harness:release-nothing-new -->";

    // On the comment that says a story of a fix release has no line's branch to be built on: said once.
    public const string LineMissing = "<!-- harness:line-missing -->";

    // A published release that opens its line said the line's branch could not be pushed at its tag.
    public const string LineNotOpened = "<!-- harness:line-not-opened -->";

    // On the comment that stalls a story for the analyst where a hand was woken: the cause the analyst's
    // verbs are counted by (Jobs.Verbs).
    public static string Wake(string cause)
    {
        return $"<!-- harness:wake:{cause} -->";
    }

    // The cause of the newest wake said since `since`; null with none.
    public string? WakeOf(IEnumerable<Board.StoryComment> comments, string login, DateTimeOffset? since = null)
    {
        return comments.Where(c => (since is null || c.At >= since) && Mine(c.Author, login)).OrderBy(c => c.At)
            .Select(c => WakeLine.Matches(c.Body).LastOrDefault()?.Groups[1].Value).LastOrDefault(w => w is not null);
    }

    static readonly Regex WakeLine = new(@"^<!-- harness:wake:([a-z0-9-]+) -->[ \t]*\r?$", RegexOptions.Multiline);

    // On the comment that says the harness ran an analyst's verb (`regate`, `rerun-gate`, `cut-web`) for a cause.
    public static string Verb(string verb, string cause)
    {
        return $"<!-- harness:verb:{verb}:{cause} -->";
    }

    // On the story the harness files when a cause takes the same verb a second time.
    public static string VerbFiled(string verb, string cause)
    {
        return $"<!-- harness:verb-filed:{verb}:{cause} -->";
    }

    // When each verb ran for each cause, and when a repeat was filed: the comments that carry the markers.
    public IReadOnlyList<(string Kind, string Verb, string Cause, DateTimeOffset At)> VerbsOf(IEnumerable<Board.StoryComment> comments, string login)
    {
        return [.. comments.Where(c => Mine(c.Author, login))
            .SelectMany(c => VerbLine.Matches(c.Body).Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, c.At)))];
    }

    static readonly Regex VerbLine = new(@"^<!-- harness:(verb|verb-filed):([a-z0-9-]+):([a-z0-9-]+) -->[ \t]*\r?$", RegexOptions.Multiline);

    // Whether the login is this harness's (`login`) or one of the fleet's.
    internal bool Mine(string author, string login)
    {
        return string.Equals(author, login, StringComparison.OrdinalIgnoreCase) || _authors.Contains(author, StringComparer.OrdinalIgnoreCase);
    }

    // A red main's story closed as fixed: a close that broke after its comment does not say it twice.
    public const string RedFixed = "<!-- harness:red-fixed -->";

    // On the comment of an analysis that found a story's work already on the default branch: the
    // commits that hold it, as whole shas.
    const string FixOpens = "<!-- harness:fix";

    static readonly Regex FixLine = new(@"^<!-- harness:fix ([0-9a-f]{40}(?:\|[0-9a-f]{40})*) -->[ \t]*\r?$", RegexOptions.Multiline);

    // Every marker the harness writes on a story's thread, which a seat's or an outsider's words never carry.
    static readonly Regex AnyStoryMarker = new(@"<!--\s*harness:[^>]*-->");

    public static string Fix(IEnumerable<string> shas)
    {
        return $"{FixOpens} {string.Join('|', shas)} -->";
    }

    // The fix the newest such comment names, written by this harness or one of the fleet as a whole
    // HTML comment on its own line; null with none. Dated by the comment, which is when the story's
    // work was said to be there.
    public NamedFix? FixOf(IEnumerable<Board.StoryComment> comments, string login)
    {
        foreach (var c in comments.OrderByDescending(c => c.At))
        {
            var mine = Mine(c.Author, login);
            if (mine && FixLine.Match(c.Body) is { Success: true } m)
            {
                return new NamedFix(m.Groups[1].Value.Split('|'), c.At);
            }
        }
        return null;
    }

    // A seat's words with no harness marker of their own in them (a fix, main's red, a voyage): the
    // harness writes those itself, after it checked the commits or ran the gate.
    public static string StripStory(string text)
    {
        string shorter;
        while ((shorter = AnyStoryMarker.Replace(text, "")) != text)
        {
            text = shorter;
        }
        return text;
    }

    // What main's gate found red at a head, on its report on the red-main story: every failure, packed,
    // so a PR's gate on any harness, or after a restart, tells main's red from the PR's. None when the
    // set is empty (red by time alone) or too long for a comment: then main's red is unknown.
    public static string? MainRed(string sha, IReadOnlySet<string> failed)
    {
        return Pack(failed) is { } packed ? $"<!-- harness:main-red:{sha}:{packed} -->" : null;
    }

    // main's red at the head, from the newest such marker on a body this harness or the fleet wrote.
    public IReadOnlySet<string>? MainRedAt(IEnumerable<Board.StoryComment> comments, string sha, string login)
    {
        foreach (var c in comments.OrderByDescending(c => c.At))
        {
            var mine = Mine(c.Author, login);
            if (!mine) continue;
            foreach (Match m in Regex.Matches(c.Body, @"^<!-- harness:main-red:([0-9a-f]+):([A-Za-z0-9+/=]+) -->[ \t]*\r?$", RegexOptions.Multiline))
            {
                if (m.Groups[1].Value == sha && Unpack(m.Groups[2].Value) is { } failed) return failed;
            }
        }
        return null;
    }

    // On a red verdict: what failed at the head and the main it merged, so a round that pushes nothing is
    // read against main's red at that main (DevJob). Under the gate's prefix, which a seat's words lose.
    public static string? GateFailed(string sha, string main, IReadOnlySet<string> failed)
    {
        return Pack(failed) is { } packed ? $"<!-- harness:gate:failed:{sha}:{main}:{packed} -->" : null;
    }

    // The newest red's failures at the head and the main it merged; null with none.
    public static (string Main, IReadOnlySet<string> Failed)? FailedAt(IEnumerable<string> bodies, string sha)
    {
        var all = FailuresAt(bodies, sha);
        return all.Count == 0 ? null : all[^1];
    }

    // Every red's failures at the head, oldest first.
    public static IReadOnlyList<(string Main, IReadOnlySet<string> Failed)> FailuresAt(IEnumerable<string> bodies, string sha)
    {
        var found = new List<(string, IReadOnlySet<string>)>();
        foreach (var body in bodies)
        {
            foreach (Match m in Regex.Matches(body, @"^<!-- harness:gate:failed:([0-9a-f]+):([0-9a-f]+):([A-Za-z0-9+/=]+) -->[ \t]*\r?$", RegexOptions.Multiline))
            {
                if (m.Groups[1].Value == sha && Unpack(m.Groups[3].Value) is { } failed) found.Add((m.Groups[2].Value, failed));
            }
        }
        return found;
    }

    // A body with no packed failure set in it (main's red, a red verdict's): the harness's to read, and noise
    // in what a seat reads, whose words beside it already name the failures.
    public static string WithoutPacked(string body)
    {
        return Regex.Replace(body, @"^<!-- harness:(main-red|gate:failed):[^>]*-->[ \t]*(\r?\n|$)", "", RegexOptions.Multiline);
    }

    // A comment holds 65536 characters: a set packed past this leaves room for the words around it.
    const int PackedMost = 50_000;

    static string? Pack(IReadOnlySet<string> failed)
    {
        if (failed.Count == 0) return null;
        using var bytes = new MemoryStream();
        using (var zip = new GZipStream(bytes, CompressionLevel.SmallestSize))
        {
            zip.Write(Encoding.UTF8.GetBytes(string.Join('\n', failed.Order(StringComparer.Ordinal))));
        }
        var packed = Convert.ToBase64String(bytes.ToArray());
        return packed.Length <= PackedMost ? packed : null;
    }

    static IReadOnlySet<string>? Unpack(string packed)
    {
        try
        {
            using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(packed)), CompressionMode.Decompress);
            using var text = new StreamReader(zip, Encoding.UTF8);
            return text.ReadToEnd().Split('\n').Where(l => l.Length > 0).ToHashSet();
        }
        catch (Exception e) when (e is FormatException or InvalidDataException)
        {
            return null;
        }
    }

    // A story comment carries the marker when this harness (`login`) or one of the fleet wrote it and the
    // marker is a whole HTML comment on its own line: anyone else's is a forgery.
    public bool Says(Board.StoryComment comment, string marker, string login)
    {
        return Says(comment.Author, comment.Body, marker, login);
    }

    public bool Says(string author, string body, string marker, string login)
    {
        return Mine(author, login) && Regex.IsMatch(body, $@"^{Regex.Escape(marker)}[ \t]*\r?$", RegexOptions.Multiline);
    }

    // Whether this harness (`login`) or one of the fleet wrote the comment.
    public bool Wrote(Board.StoryComment comment, string login)
    {
        return Wrote(comment.Author, login);
    }

    public bool Wrote(string author, string login)
    {
        return Mine(author, login);
    }

    // How many comments carrying the marker close the thread in a row since a hand lifted a hold:
    // any other word between them (a seat's, a person's) breaks the run, but not the harness's own lift,
    // a voyage's bare end nor an ending that is not the story's.
    public int InARow(IEnumerable<Board.StoryComment> comments, string marker, string login, DateTimeOffset? since = null)
    {
        var run = 0;
        foreach (var c in comments.Where(c => since is null || c.At > since).OrderBy(c => c.At))
        {
            if (Says(c, LiftOnly, login) || Says(c, SailedOnly, login) || Says(c, Uncounted, login)) continue;
            run = Says(c, marker, login) ? run + 1 : 0;
        }
        return run;
    }

    // The push that did not arrive or the seat that left no result the harness's newest comment on the story tells of,
    // its own lifts and every other ending that is not the story's aside: null when it tells of neither, as after a
    // seat's words, a voyage's end or any other word of the harness.
    public (string Kind, Board.StoryComment Said)? ProviderEndedLast(IEnumerable<Board.StoryComment> comments, string login)
    {
        string[] kinds = [UndeliveredPush, SilentSeat];
        foreach (var c in comments.Where(c => Mine(c.Author, login) && !Says(c, LiftOnly, login)).OrderByDescending(c => c.At))
        {
            if (kinds.FirstOrDefault(k => Says(c, ProviderEnded(k), login)) is { } kind) return (kind, c);
            if (!Says(c, Uncounted, login) && !Says(c, ProviderEnded(FailedApi), login)) return null;
        }
        return null;
    }

    // The comment that tells of the agent's API failing the story's seats, while no seat of the story got past it since.
    public Board.StoryComment? OutageOf(IEnumerable<Board.StoryComment> comments, string login)
    {
        var said = comments.Where(c => Says(c, ProviderEnded(FailedApi), login)).MaxBy(c => c.At);
        return said is null || Says(said, ProviderBack, login) ? null : said;
    }

    // A green names the main it merged: it is that main's green (GateLapsed).
    public static string Gate(bool green, string sha, string? main = null)
    {
        return $"<!-- harness:gate:{(green ? "green" : "red")}:{sha}{(main is null ? "" : $":{main}")} -->";
    }

    // Beside a green: the tree its gate built and tested, and the approved heads it merged before the head
    // (MergeQueue). Its own word, which no older harness reads as a verdict.
    public static string GateStack(string sha, string tree, IReadOnlyList<(int Pr, string Sha)> ahead)
    {
        return $"<!-- harness:gate:stack:{sha}:{tree}:{(ahead.Count == 0 ? "-" : Ahead(ahead))} -->";
    }

    // Approved heads as a gate item and a stack marker carry them: `pr-sha,pr-sha`.
    public static string Ahead(IEnumerable<(int Pr, string Sha)> ahead)
    {
        return string.Join(',', ahead.Select(a => $"{a.Pr}-{a.Sha}"));
    }

    public static IReadOnlyList<(int Pr, string Sha)> Ahead(string? text)
    {
        if (string.IsNullOrEmpty(text) || text == "-") return [];
        return [.. text.Split(',').Select(a => a.Split('-')).Where(p => p.Length == 2 && int.TryParse(p[0], out _) && Regex.IsMatch(p[1], "^[0-9a-f]+$"))
            .Select(p => (int.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), p[1]))];
    }

    // The stack of the head's standing green, written in the same verdict as the green GatedOn reads:
    // its tree and the heads merged before it; null with no green standing, or one that wrote none. A
    // lapse takes it with the green.
    public static (string Tree, IReadOnlyList<(int Pr, string Sha)> Ahead)? StackOf(IEnumerable<string> bodies, string sha)
    {
        (string, IReadOnlyList<(int, string)>)? stack = null;
        var green = false;
        foreach (var body in bodies)
        {
            foreach (Match m in GateMatches(body))
            {
                if (m.Groups[2].Value != sha) continue;
                if (m.Groups[1].Value == "lapsed")
                {
                    (green, stack) = (false, null);
                }
                else if (m.Groups[1].Value == "green" && !green)
                {
                    green = true;
                    var own = Regex.Matches(body, @"^<!-- harness:gate:stack:([0-9a-f]+):([0-9a-f]+):([0-9a-f,\-]+) -->[ \t]*\r?$", RegexOptions.Multiline)
                        .FirstOrDefault(s => s.Groups[1].Value == sha);
                    stack = own is null ? null : (own.Groups[2].Value, Ahead(own.Groups[3].Value));
                }
            }
        }
        return stack;
    }

    // A green whose main has since changed what the head changes or builds on: no verdict stands at
    // the head, and it is gated again before it merges.
    public static string GateLapsed(string sha, string? main = null)
    {
        return $"<!-- harness:gate:lapsed:{sha}{(main is null ? "" : $":{main}")} -->";
    }

    // Beside every verdict: the machine that gave it and the Harness version it runs, escaped. Its own
    // word, which no older harness reads as a verdict.
    public static string GateBy(string sha, string machine, string version)
    {
        return $"<!-- harness:gate:by:{sha}:{Uri.EscapeDataString(machine)}:{Uri.EscapeDataString(version)} -->";
    }

    // Beside a pin's green: its gate ran every browser suite of the fleet (PinSuites), which is what lands
    // it (PinBumps.Standing). A whole run's verdict replaces a green without it; over one with it, it is
    // dropped as any second word is.
    public static string GateWhole(string sha)
    {
        return $"<!-- harness:gate:whole:{sha} -->";
    }

    // Whether the head's standing green is a whole run's; a lapse takes it with the green.
    public static bool WholeGreenAt(IEnumerable<string> bodies, string sha)
    {
        var whole = false;
        foreach (var body in bodies)
        {
            foreach (Match m in GateMatches(body))
            {
                if (m.Groups[2].Value != sha) continue;
                if (m.Groups[1].Value == "lapsed") whole = false;
                else if (m.Groups[1].Value == "green") whole |= Regex.IsMatch(body, $@"^{Regex.Escape(GateWhole(sha))}[ \t]*\r?$", RegexOptions.Multiline);
            }
        }
        return whole;
    }

    // Beside a green whose selected run goes on in its gate's job, beside the review: the head lands only
    // once that run says green, and by `until` it has said, or its job is gone. No verdict.
    public static string SelectedOwed(string sha, DateTimeOffset until)
    {
        return $"<!-- harness:gate:selected:owed:{sha}:{until.ToUnixTimeSeconds()} -->";
    }

    // The selected run's own word at the head, beside its green; a red one also takes the green back
    // (GateLapsed) and is the gate's red.
    public static string Selected(bool green, string sha)
    {
        return $"<!-- harness:gate:selected:{(green ? "green" : "red")}:{sha} -->";
    }

    // The head's selected run: pending while owed and unsaid, with the time it is owed by; green or red
    // once said; null when none is owed. A lapse takes it with the green.
    public static (CiState State, DateTimeOffset Until)? SelectedAt(IEnumerable<string> bodies, string sha)
    {
        (CiState, DateTimeOffset)? at = null;
        foreach (var body in bodies)
        {
            foreach (Match m in Regex.Matches(body, @"^<!-- harness:gate:(?:selected:(owed|green|red)|(lapsed)):([0-9a-f]+)(?::(\d+))?(?::[0-9a-f]+)? -->[ \t]*\r?$", RegexOptions.Multiline))
            {
                if (m.Groups[3].Value != sha) continue;
                if (m.Groups[2].Success)
                {
                    at = null;
                    continue;
                }
                var until = m.Groups[4].Success && long.TryParse(m.Groups[4].Value, out var epoch) ? DateTimeOffset.FromUnixTimeSeconds(epoch) : at?.Item2 ?? DateTimeOffset.MinValue;
                at = m.Groups[1].Value switch
                {
                    "owed" => (CiState.Pending, until),
                    "green" => (CiState.Green, until),
                    _ => (CiState.Red, until),
                };
            }
        }
        return at;
    }

    // A head red only where main is red: no round owes it, and it is gated again once main moves.
    public static string GateWaits(string sha, string main)
    {
        return $"<!-- harness:gate:waits:{sha}:{main} -->";
    }

    // A pin's head whose red went to the story built on its branch (PinBumps.Hold, HoldBuild): it waits
    // open, and is not sent again until its head moves. No verdict.
    public static string PinHeld(string sha, int story, DateTimeOffset at)
    {
        return $"<!-- harness:pin:held:{sha}:{story}:{at.ToUnixTimeSeconds()} -->";
    }

    // A pin's head that holds merged work and does not merge with the default branch, whose conflict went
    // to the story built on its branch (PinBumps.Clash): it waits open, and no job is planned for it until
    // its head moves or it merges. No verdict.
    public static string PinClash(string sha, int story)
    {
        return $"<!-- harness:pin:clash:{sha}:{story} -->";
    }

    // The story the head's conflict went to; null when it went to none.
    public static int? PinClashAt(IEnumerable<string> bodies, string sha)
    {
        var said = bodies.SelectMany(b => Regex.Matches(b, @"^<!-- harness:pin:clash:([0-9a-f]+):(\d+) -->[ \t]*\r?$", RegexOptions.Multiline)).LastOrDefault(m => m.Groups[1].Value == sha);
        return said is not null && int.TryParse(said.Groups[2].Value, out var story) ? story : null;
    }

    // The story the head's red went to; null when it went to none.
    public static int? PinHeldAt(IEnumerable<string> bodies, string sha)
    {
        return PinHolds(bodies).LastOrDefault(h => h.Sha == sha) is { Sha: not null } held ? held.Story : null;
    }

    // Since when the PR has waited open on a red: its first hold, whatever head it was at.
    public static DateTimeOffset? PinHeldSince(IEnumerable<string> bodies)
    {
        return PinHolds(bodies).Select(h => (DateTimeOffset?)h.At).Min();
    }

    static IEnumerable<(string Sha, int Story, DateTimeOffset At)> PinHolds(IEnumerable<string> bodies)
    {
        foreach (var body in bodies)
        {
            foreach (Match m in Regex.Matches(body, @"^<!-- harness:pin:held:([0-9a-f]+):(\d+):(\d+) -->[ \t]*\r?$", RegexOptions.Multiline))
            {
                if (int.TryParse(m.Groups[2].Value, out var story) && long.TryParse(m.Groups[3].Value, out var at))
                {
                    yield return (m.Groups[1].Value, story, DateTimeOffset.FromUnixTimeSeconds(at));
                }
            }
        }
    }

    // Beside the lapse that takes a head's own red back when a round that pushed nothing said why in words:
    // the head's one more gate is spent, and its next red is no round's (DevJob, GateJob). No verdict.
    public static string GateRerun(string sha)
    {
        return $"<!-- harness:gate:rerun:{sha} -->";
    }

    public static bool RerunAt(IEnumerable<string> bodies, string sha)
    {
        return bodies.Any(b => IsRerun(b, sha));
    }

    // The head's one more gate is spent and no green or red was written at it since: the next verdict is that gate's.
    public static bool RerunDue(IEnumerable<string> bodies, string sha)
    {
        var due = false;
        foreach (var body in bodies)
        {
            if (IsRerun(body, sha)) due = true;
            else if (GateMatches(body).Any(m => m.Groups[2].Value == sha && m.Groups[1].Value is "green" or "red")) due = false;
        }
        return due;
    }

    static bool IsRerun(string body, string sha)
    {
        return Regex.IsMatch(body, $@"^{Regex.Escape(GateRerun(sha))}[ \t]*\r?$", RegexOptions.Multiline);
    }

    // On the gate's comment when a head ran out its clock with no test failed: no verdict (GateAt does not read it),
    // only the count of such runs in a row at the head (LateAt).
    public static string GateLate(string sha)
    {
        return $"<!-- harness:gate:late:{sha} -->";
    }

    // Whether the head's last gate since `since` ran out of its time with nothing red: a red, a wait, or a green
    // that owes no selected run breaks the run, and a saturated machine's says nothing of it.
    public bool LateAt(IEnumerable<PrNote> thread, string sha, string login, DateTimeOffset? since)
    {
        var late = false;
        foreach (var note in thread.Where(n => Mine(n.Author, login) && (since is null || n.At > since)).OrderBy(n => n.At))
        {
            if (Says(note.Author, note.Body, GateLate(sha), login)) late = true;
            else if (GateAt([note.Body], sha) is { } word && !(word is CiState.Green && SelectedAt([note.Body], sha) is { State: CiState.Pending })
                || SelectedAt([note.Body], sha) is { State: CiState.Green }) late = false;
        }
        return late;
    }

    // On the gate's broke comment when a head ran out its clock on a saturated machine: no verdict
    // (GateAt does not read it), only the count that lets one such timeout with a test red per head be the machine's.
    public static string GateSaturated(string sha)
    {
        return $"<!-- harness:gate:saturated:{sha} -->";
    }

    public static bool SaturatedAt(IEnumerable<string> bodies, string sha)
    {
        return bodies.Any(b => Regex.IsMatch(b, $@"^{Regex.Escape(GateSaturated(sha))}[ \t]*\r?$", RegexOptions.Multiline));
    }

    public string Review(string word, string sha)
    {
        return $"<!-- {review}:{word}:{sha} -->";
    }

    // The bodies on a thread that this harness or another of the fleet wrote: a marker from anyone else is a forgery.
    public IEnumerable<string> Bodies(IEnumerable<PrNote> thread, string login)
    {
        return thread.Where(n => Mine(n.Author, login)).Select(n => n.Body);
    }

    // A text with the protocol's markers taken out until none remains (removing one can join the halves of another), for words that are not the harness's own.
    public string Strip(string text)
    {
        text = StripStory(text);
        var marker = new Regex($@"<!--\s*(harness:gate|{Regex.Escape(review)}):[^>]*-->");
        for (var shorter = marker.Replace(text, ""); shorter != text; shorter = marker.Replace(text, ""))
        {
            text = shorter;
        }
        return text;
    }

    // The gate's verdict at a head: a green once written, else the last one written. A head judges once,
    // so a later red at a green head (another harness's run that read the thread before the green) is no
    // verdict. A head waiting on main reads pending while main is still the head it waited on (none known: still).
    // A lapse takes every verdict before it: the head is judged anew.
    public static CiState? GateAt(IEnumerable<string> bodies, string sha, string? main = null)
    {
        CiState? word = null;
        var green = false;
        foreach (var body in bodies)
        {
            foreach (Match m in GateMatches(body))
            {
                if (m.Groups[2].Value != sha) continue;
                switch (m.Groups[1].Value)
                {
                    case "lapsed":
                        green = false;
                        word = null;
                        break;
                    case "green":
                        green = true;
                        break;
                    case "red" when !green:
                        word = CiState.Red;
                        break;
                    case "waits" when !green:
                        word = main is null || main == m.Groups[3].Value ? CiState.Pending : null;
                        break;
                }
            }
        }
        return green ? CiState.Green : word;
    }

    // Beside a red that is the PR's own: not a conflict nor a clock spent, which a red without it may be. Its
    // own word, which no older harness reads as a verdict.
    public static string GateOwn(string sha)
    {
        return $"<!-- harness:gate:own:{sha} -->";
    }

    // The heads whose red is the PR's own since the last green, and when that green was said. A red its round
    // found to be main's (a lapse and a wait in one comment) is taken out. A green taken back before its
    // selected run said green never was one.
    public (IReadOnlyCollection<string> Heads, DateTimeOffset? Green) OwnReds(IEnumerable<PrNote> thread, string login)
    {
        var notes = thread.Where(n => Mine(n.Author, login)).ToList();
        var owed = new Dictionary<string, PrNote>();
        var unmade = new HashSet<PrNote>(ReferenceEqualityComparer.Instance);
        var unmaking = new HashSet<PrNote>(ReferenceEqualityComparer.Instance);
        foreach (var note in notes)
        {
            foreach (Match m in GateMatches(note.Body))
            {
                var sha = m.Groups[2].Value;
                if (m.Groups[1].Value == "lapsed" && owed.Remove(sha, out var green))
                {
                    unmade.Add(green);
                    unmaking.Add(note);
                }
                else if (m.Groups[1].Value == "green" && SelectedAt([note.Body], sha) is { State: CiState.Pending })
                {
                    owed.TryAdd(sha, note);
                }
            }
            foreach (var sha in owed.Keys.Where(s => SelectedAt([note.Body], s) is { State: CiState.Green }).ToList()) owed.Remove(sha);
        }

        var heads = new HashSet<string>();
        var standing = new HashSet<string>();
        DateTimeOffset? last = null;
        foreach (var note in notes)
        {
            var words = GateMatches(note.Body);
            foreach (Match m in words)
            {
                var sha = m.Groups[2].Value;
                switch (m.Groups[1].Value)
                {
                    case "lapsed":
                        standing.Remove(sha);
                        if (!unmaking.Contains(note) && words.Any(w => w.Groups[1].Value == "waits" && w.Groups[2].Value == sha)) heads.Remove(sha);
                        break;
                    case "green" when standing.Add(sha) && !unmade.Contains(note):
                        heads.Clear();
                        last = note.At;
                        break;
                    case "red" when !standing.Contains(sha) && IsOwn(note.Body, sha):
                        heads.Add(sha);
                        break;
                }
            }
        }
        return (heads, last);
    }

    // A red that names its failures is the PR's own too: one written with no GateOwn beside it counts.
    static bool IsOwn(string body, string sha)
    {
        return Regex.IsMatch(body, $@"^<!-- harness:gate:(own:{sha}|failed:{sha}:[^>]*) -->[ \t]*\r?$", RegexOptions.Multiline);
    }

    // The green or red a head already carries, waiting on main aside: a gate that finds one stands down.
    public static CiState? VerdictAt(IEnumerable<string> bodies, string sha)
    {
        CiState? word = null;
        var green = false;
        foreach (var body in bodies)
        {
            foreach (Match m in GateMatches(body))
            {
                if (m.Groups[2].Value != sha) continue;
                switch (m.Groups[1].Value)
                {
                    case "lapsed":
                        green = false;
                        word = null;
                        break;
                    case "green":
                        green = true;
                        break;
                    case "red" when !green:
                        word = CiState.Red;
                        break;
                }
            }
        }
        return green ? CiState.Green : word;
    }

    // The main the head's standing green merged; null with no green standing, or one that names none.
    public static string? GatedOn(IEnumerable<string> bodies, string sha)
    {
        string? on = null;
        var green = false;
        foreach (var body in bodies)
        {
            foreach (Match m in GateMatches(body))
            {
                if (m.Groups[2].Value != sha) continue;
                if (m.Groups[1].Value == "lapsed")
                {
                    (green, on) = (false, null);
                }
                else if (m.Groups[1].Value == "green" && !green)
                {
                    (green, on) = (true, m.Groups[3].Success ? m.Groups[3].Value : null);
                }
            }
        }
        return on;
    }

    static MatchCollection GateMatches(string body)
    {
        return Regex.Matches(body, @"^<!-- harness:gate:(green|red|waits|lapsed):([0-9a-f]+)(?::([0-9a-f]+))? -->[ \t]*\r?$", RegexOptions.Multiline);
    }

    // The reviewer's last word at a head (clean, approved: clean from a reviewer that does not merge,
    // findings), null when nobody read it or a builder answered its findings since: the head is read again.
    public string? ReviewAt(IEnumerable<string> bodies, string sha)
    {
        string? word = null;
        foreach (var body in bodies)
        {
            foreach (Match m in ReviewMatches(body))
            {
                if (m.Groups[2].Value == sha) word = m.Groups[1].Value == "answered" ? null : m.Groups[1].Value;
            }
        }
        return word;
    }

    // The heads a reviewer read with findings, oldest first: a head once, and once more for each read
    // after a builder answered it in words, so those rounds count toward the cap like any other.
    public IReadOnlyList<string> Findings(IEnumerable<string> bodies)
    {
        var reads = new List<string>();
        var open = new HashSet<string>();
        foreach (var m in bodies.SelectMany(ReviewMatches))
        {
            var sha = m.Groups[2].Value;
            if (m.Groups[1].Value == "answered") open.Remove(sha);
            else if (m.Groups[1].Value == "findings" && open.Add(sha)) reads.Add(sha);
        }
        return reads;
    }

    IEnumerable<Match> ReviewMatches(string body)
    {
        return Regex.Matches(body, $@"^<!-- {Regex.Escape(review)}:(clean|approved|findings|answered):([0-9a-f]+) -->[ \t]*\r?$", RegexOptions.Multiline);
    }
}
