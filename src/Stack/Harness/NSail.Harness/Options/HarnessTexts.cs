// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// Every word the harness itself posts on a board or a PR, as templates with `{name}` slots. Bound
// from `Harness:Texts`, so a project may say them in its own language; a seat's own words are its
// prompt's business, never these.
public sealed class HarnessTexts
{
    public string Signature { get; set; } = "— harness";

    public string TwoDeadVoyages { get; set; } = "Two dead voyages in a row — `stalled` instead of a third try: the analyst reads why. The transcripts are in the harness's log ({machine}).";
    public string QuotaWall { get; set; } = "The voyage died on the account's usage limit, not on the story: the account refused this job until {until} UTC.";
    public string NothingPushed { get; set; } = "The voyage ended with nothing new pushed on PR #{pr}: the round did not advance. {next}";
    public string AnsweredInWords { get; set; } = "The round answered the review of PR #{pr} in words, with nothing to push: they are on the PR, and `{head}` is read again with them. No dead voyage; the review's cap still counts the read.";
    public string NextDeadStalls { get; set; } = "The story can be taken again; a second dead voyage in a row, with nothing pushed since this one started, goes to `stalled`.";
    public string ThisDeadStalls { get; set; } = "It is the second dead voyage in a row with nothing pushed since the first started: the next does not sail, and the story goes to `stalled`.";
    public string RoundOnMainsRed { get; set; } = "The round pushed nothing on PR #{pr}, and its gate's red at `{head}` is all `main`'s own at `{main}`: not this story's, and no dead voyage. The PR waits for `main` to move and is gated again then.";
    public string CiOnceMore { get; set; } = "The round pushed nothing on PR #{pr} and said why its CI's red at `{head}` is not its change: no dead voyage. The failed jobs run once more at `{head}`; a second red there is the round's again, and buys no further run.";
    public string GatedOnceMore { get; set; } = "The round pushed nothing on PR #{pr} and said why its gate's red at `{head}` is not its change: no dead voyage. The red is taken back and `{head}` is gated once more on today's `main`; a second red there stalls the story for a hand, and buys no further gate.";
    public string RerunGreen { get; set; } = "PR #{pr} at `{head}` is green at the gate its round's words bought. Red at the first gate and green at this one: {tests}.";
    public string RerunRed { get; set; } = "PR #{pr} at `{head}` is red again at the gate its round's words bought — `stalled` for the analyst and a hand, with no round on the same result. First red: {first}. Second red: {second}.";
    public string GateFourthRed { get; set; } = "Fourth red of PR #{pr}'s own at its gate with no green between — `stalled` instead of another round: the analyst reads why it does not converge.";
    public string GateStillRed { get; set; } = "For a hand: decide what becomes of PR #{pr}, whose rounds do not converge, then take `stalled` off. Its gate is red again at `{head}` after the reds that stalled the story, with no green between.";
    public string HeadMoved { get; set; } = "PR #{pr} moved to `{head}` under this round, past the head it was planned on and built from: nothing was pushed, and the gate judges the new head.";
    public string VoyageProviderEnded { get; set; } = "The voyage ended on the provider on {machine}: the agent's API {why}. It does not count toward `stalled`; the story is sent again on a later pass.";
    public string NoBuildTurn { get; set; } = "{machine} gave this voyage no build turn: it waited {minutes} min, from its first unanswered request to its end, and nothing was pushed. That is the machine's failure, not the story's: it does not count toward `stalled`. The story goes back to the queue, and {machine} leaves it to the other machines for {hours} hours.";
    public string DeadVoyage { get; set; } = "The voyage ended with no PR and no hand-off ({why}{pushed}). {next}";
    public string TurnsSpent { get; set; } = "the seat used all its turns";
    // Before what a job says of a seat that ended so, where its words name no cause.
    public string TurnsSpentFirst { get; set; } = "The seat used all its turns.";
    public string VoyageEnded { get; set; } = "The voyage on {machine} ended: {outcome}.";
    public string PushRefused { get; set; } = "The push to `{branch}` was refused (the branch moved past the head the voyage started from): the builder's commits are on `{rescue}`. A hand reconciles them.";
    public string PushNotDelivered { get; set; } = "The push to `{branch}` did not reach the remote in {tries} tries: the provider's failure, not the story's. It does not count toward `stalled`, and the story is sent again on a later pass; a second such push in a row, with nothing delivered between them, counts as a dead voyage. The builder's commits are on {machine}'s local branch alone, and the next voyage of the story there starts from the remote's branch and drops them: unless a hand pushes them first, the work is built again.";
    public string PushNotDeliveredTwice { get; set; } = "The push to `{branch}` did not reach the remote in {tries} tries, as the push of the story's voyage before this one did not, with nothing delivered between them: this one counts as a dead voyage. The builder's commits are on `{rescue}`. A hand reconciles them.";
    public string PushNotDeliveredTwiceKept { get; set; } = "The push to `{branch}` did not reach the remote in {tries} tries, as the push of the story's voyage before this one did not, with nothing delivered between them: this one counts as a dead voyage. The rescue push did not go through either: the builder's commits are on {machine}'s local branch alone, and the next voyage of the story there drops them unless a hand pushes them first.";
    public string SeatSilentTwice { get; set; } = "The agent's process ended with no result, as it did for the story's seat before this one, with nothing delivered between them: this one counts as the story's own.";
    public string PushRefusedKept { get; set; } = "The push to `{branch}` was refused and the rescue push failed too: the builder's commits stay on the harness's local branch only. A hand reconciles them before the story's next voyage.";
    public string ParallelBuild { get; set; } = "The push to `{branch}` was refused: another job built this story in parallel ({other}). This voyage's commits are on `{rescue}`; a hand reconciles the two builds.";
    public string ParallelBuildKept { get; set; } = "The push to `{branch}` was refused: another job built this story in parallel ({other}), and the rescue push failed too: this voyage's commits stay on the harness's local branch only. A hand reconciles the two builds before the story's next voyage.";
    public string WorkPushed { get; set; } = ", what it committed pushed";
    public string NotOwnPr { get; set; } = "The builder asked to close PR #{pr}, which is not a PR of this story: nothing was closed.";
    public string ProtectedPathsLost { get; set; } = "The builder's commits touch protected paths ({paths}): nothing was pushed, and the work could not be kept on the harness machine, so it is lost. The story waits as `ruling`; `{label}` lifts the screen, and the next voyage builds it again from scratch.";
    public string ProtectedPaths { get; set; } = "The builder's commits touch protected paths ({paths}): nothing was pushed, and the story waits as `ruling` instead of being built again. Should the screen lift for it? A hand who says yes adds `{label}`: the hold comes off by itself, and the kept work is pushed if the branch has not moved.";
    public string ProtectedAhead { get; set; } = "The analysis finds this story's change must touch protected paths ({paths}), which no builder's push carries without a hand's word: it waits as `ruling` before any voyage. Should the screen lift for it? A hand who says yes adds `{label}`, and the hold comes off by itself.";
    public string CannotContinue { get; set; } = "This PR cannot be continued.";
    public string PrStory { get; set; } = "Story: {story}.";
    // Said to a builder's seat, never on a board: the order it is sent back with when its repository's guards (BuildOptions.Guards) are red on its commits.
    public string GuardsRed { get; set; } = "The harness ran {projects} on your commits before delivering them, and the run is red: nothing is pushed yet. Fix what failed in this same checkout and branch, run those tests yourself until they pass, commit, and leave your ending in `.voyage/out/` again: the one you left is still there, so rewrite it only where what it says changed. A red you judge is not this story's to fix changes no ending: say so in your `pr.md`, which you leave in place, and it is delivered with your commits.\n\n**What went red:**\n{failures}";
    // Added to GuardsRed when the seat's checkout held changes no commit carries.
    public string GuardsUncommitted { get; set; } = "**Not committed when it ran:** the run judged your checkout as it stood, these files included, and the push carries your commits alone. Commit what the fix needs and undo the rest:\n{files}";
    public string LandedNothingToBuild { get; set; } = "Nothing left to build: {evidence}. The voyage added nothing, so the story goes to **Merged** instead of back to a builder.";
    public string MainRedFixed { get; set; } = "Closed by the harness: {evidence}. A red that comes back files this story again.";

    public string ReviewNotGreen { get; set; } = "The review did not read PR #{pr}: its CI is not green ({ci}). Back to the queue.";
    public string ReviewNoVerdict { get; set; } = "The review of PR #{pr} died without a verdict — `stalled`: the analyst reads why.";
    public string ReviewProviderEnded { get; set; } = "The review of PR #{pr} ended on the provider on {machine}: the agent's API {why}. It does not count toward `stalled`; the PR is read again on a later pass.";
    public string WalkProviderEnded { get; set; } = "The QA walk ended on the provider on {machine}: the agent's API {why}. It does not count against the story; it is walked again on a later pass.";
    public string ReviewStoryCrack { get; set; } = "Reading PR #{pr}, the reviewer found a crack in the story's logic, not in the code. Back to Analyze to rule it; the branch `{branch}` stays.";
    public string ReviewFourthRead { get; set; } = "Fourth read with findings on PR #{pr} — `stalled` instead of another round: the analyst reads why it does not converge.";
    public string MergeRefused { get; set; } = "The review came back clean but PR #{pr} did not merge (the head moved after the review read it, a conflict with main, or the API down). Back to Ready: the next round brings main in and asks for a review again.";
    public string Merged { get; set; } = "Merged: PR #{pr} — {title}";
    public string Approved { get; set; } = "Clean read: PR #{pr} waits for a hand's merge";
    public string ApprovedLapsed { get; set; } = "Clean read: PR #{pr} is gated again on today's main";
    public string ApprovedRed { get; set; } = "Clean read: PR #{pr}'s gate is not green at this head, so it does not land";
    public string MergeSelectedLost { get; set; } = "PR #{pr} read clean. Its selected run said nothing by its clock: it is gated again and lands by itself when green.";
    public string MergeLapsed { get; set; } = "PR #{pr} read clean. `main` moved under its gate, in what the PR changes or builds on: it is gated again on today's `main` and lands by itself when green.";
    public string StillOpen { get; set; } = "Still open for this story: {prs}. Back to **Ready** instead of Merged: the story rides main only when none is left.";

    public string JobBroke { get; set; } = "The harness's {kind} job broke ({error}) on {machine}: it is tried once more. A second break in a row goes to `stalled`.";
    public string JobBrokeTwice { get; set; } = "The harness's {kind} job broke twice in a row ({error}) — `stalled` instead of a third try: a broken job breaks the same way every time. The log is in the harness ({machine}).";
    public string HandStopped { get; set; } = "{by} stopped the harness's {kind} job on {machine} at {at} UTC{why}. The story wears `hand`: no harness takes it again until a hand takes `hand` off.";
    public string DailyCap { get; set; } = "The harness ran {count} {kind} jobs on this story in a day on {machine}, its worker's cap: `ruling` instead of another. Something keeps sending it back — the jobs' logs are in the harness. Lifting `ruling` starts the count again.";

    public string AnalysisDied { get; set; } = "The analysis ended without a verdict on {machine}: it is sent again. A second in a row goes to `stalled` and `ruling`.";

    public string StuckWakes { get; set; } = "{note}: `stalled`, so the analyst reads why it stands and what moves it.";
    public string VerbRan { get; set; } = "The harness ran the analyst's `{verb}` ({cause}): {what}.";
    public string VerbRefused { get; set; } = "The harness did not run the analyst's `{verb}`: {why}.";
    public string VerbRegated { get; set; } = "The analyst read PR #{pr}'s red at `{head}` as no round's: the harness took it back, and the head is gated again";
    public string VerbSent { get; set; } = "it starts on the harness's next pass";
    public string VerbUnlocked { get; set; } = "`{lock}` released: no job of it ran";
    public string VerbRepeated { get; set; } = "The analyst asked `{verb}` ({cause}) again: it ran on {first} UTC already, and a cause that takes the same verb twice in a week is a fix the harness lacks. Filed {story} instead of acting again; this story waits `blocked` on it.";
    public string VerbRepeatTitle { get; set; } = "harness: `{verb}` taken twice in a week for {cause}";
    public string VerbRepeatBody { get; set; } = "The analyst of {story} asked the harness for `{verb}` ({cause}) on {first} UTC and again on {second} UTC. A cause that keeps taking the same verb is something the harness does not do by itself: make it, so no analyst has to ask.";

    public string AnalysisDiedTwice { get; set; } = "The analysis died twice in a row without a verdict — `stalled` and `ruling`: it is not taken again until a hand looks. The log is in the harness ({machine}).";
    // What follows a refused verdict's own words, in the same comment: the first in a row, and the second.
    public string AnalysisRefused { get; set; } = "It counts as an analysis without a verdict and is sent again. A second in a row goes to `stalled` and `ruling`.";
    public string AnalysisRefusedTwice { get; set; } = "The second analysis in a row that ends without a verdict the harness takes — `stalled` and `ruling`: it is not taken again until a hand looks. The log is in the harness ({machine}).";
    // A hold the harness lifts by its own rules, where no other comment of the job says it, and one it announced and did not lift.
    public string Lifting { get; set; } = "The harness takes `{label}` off by its own rules ({why}): nothing it counts on this story starts over.";
    public string LiftWithdrawn { get; set; } = "The harness did not take {labels} off after saying it would: it is still on.";

    public string AnalysisProviderEnded { get; set; } = "The analysis ended on the provider on {machine}: the agent's API {why}. It does not count toward `stalled` nor `ruling`; it is sent again on a later pass.";

    public string SplitInto { get; set; } = "Split into {parts}: the story is built through them from here on.";
    public string SplitHalfMade { get; set; } = "The split broke after filing {parts} ({error}) — `stalled` and `ruling`: a hand files what is missing, or closes what was filed and lifts both.";
    public string ElsewhereInto { get; set; } = "Built first in its other repositories: {parts}. The story waits `blocked` for them and is analyzed again against the tree that holds them.";
    public string ElsewhereTwice { get; set; } = "This story's parts in other repositories have not all landed ({parts}): more would file them twice, so an analysis of it waits for them.";
    public string StallStill { get; set; } = "Nothing moved since the stall before this one ({stalled} UTC): no commit on its branch, no part or blocker landed. It is not sent to Ready again: `stalled` holds it until a hand lifts the label.";
    // Under an analysis's words: the lines of its `tests.txt` the harness did not take.
    public string TestsRefused { get; set; } = "Not taken into the tests to run, no such project or class in the tree: {lines}.";
    // After it, or alone: how many of those lines hold an edge of an HTML comment and are not quoted.
    public string TestsUnquoted { get; set; } = "Lines of the list that do not read and are not quoted here: {count}.";
    // A verdict whose words name a story it waits for, with no `waits.txt` that says so.
    public string WaitsUnfiled { get; set; } = "The analysis's words name {blockers} as a story to wait for, and it left no `waits.txt`: only that file links a blocker, one `#123` per line, each a story that must be merged before this one is built. A collision or a story that is only near goes in the Dev notes, not in the file; where this story waits for nothing, the file is there and empty.";

    // A verdict whose `waits.txt` names a story that itself waits for this one: linked, neither would be built.
    public string WaitsRing { get; set; } = "`waits.txt` names a story that itself waits for this one, so with the link neither would ever be built: {rings}. An arrow reads \"waits for\": by a blocker the board links, an epic's part, or a version that is built only once an earlier one has cut its branch. If this story does not need the other merged first, leave it out of the file and name it in the Dev notes. If it does, one of the two is in the wrong version: end `ruling` and ask which milestone moves, which a person approves.";

    // Under an analysis's words: the lines of its `waits.txt` that name no story.
    public string WaitsRefused { get; set; } = "Not linked as blockers (`waits.txt`), each line is one story of this board, `#123`: {lines}.";

    // On the story of a split's part refined in full, with the list its own `tests.txt` names.
    public string PartTests { get; set; } = "Filed with the tests its analysis lists, which a gate of its PR runs first.";
    // The line that closes the body of the story an analysis's `root/` asks for, and what the failure's thread says of it.
    public string RootOf { get; set; } = "Root of #{story}'s failure.";
    public string RootOpened { get; set; } = "Opened #{root} for the root cause of this failure: a story of its own, analyzed and built before the rest.";

    public string Unlinked { get; set; } = "A release walked this Merged story and found no merged PR of it to link: a PR links by a title that opens with `{key}#N:` or by a branch named {branches}. Until one does, no release moves it to Released; a hand can move it.";

    // What links a PR to its story; and the word on an open PR of the crew that names none.
    public string Links { get; set; } = "a title that opens with `{key}#N:` or a branch named {branches}";
    public string UnlinkedPr { get; set; } = "This PR names no story, so no worker of the harness takes it: {links} links it.";

    public string NoWalk { get; set; } = "Not walked: the analysis marked it `no-walk` (nothing of it shows on a screen), so the gate and its tests are its proof. Closed with its release.";

    public string DoubtHold { get; set; } = "QA waits until {until} UTC before walking it again.";

    public string GateVerdict { get; set; } = "**Gate (harness), {word} at `{sha}`** — {text}";
    public string GateGreen { get; set; } = "build and affected tests green.";
    public string GateSuitesRun { get; set; } = "Browser suites run: {suites}.";
    // A suite of a whole run as GateSuitesRun names it when it left out tests red at its cut.
    public string GateSuiteLeftOut { get; set; } = "{suite} (leaving out {tests} test(s) red at its cut)";
    public string GateSuitesNone { get; set; } = "None of the fleet's browser suites is in the tree: none was there to run.";
    public string GateBy { get; set; } = "Gated by {machine}, Harness {version}.";
    // A pin's whole run red only on main's own tests, which lands it.
    public string GatePinMainsOnly { get; set; } = "every suite ran to its end, and every failed test is red on `main` at `{main}` without this pin too: {tests}. None is the pin's.";
    public string GatePinMains { get; set; } = "Red on `main` at `{main}` without this pin too, so not the pin's: {tests}.";
    public string GatePinShort { get; set; } = "Not every suite ran to its end: {suites}.";
    public string GatePinShortOnly { get; set; } = "no failed test is the pin's, but its whole run did not take every suite to its end, so it does not land:";
    public string GatePinSuitesUnreached { get; set; } = "the run ended before the browser suites";
    public string GatePinUnchecked { get; set; } = "The check on `main` without this pin did not run: {why}. Every failed test it did not find red there counts as the pin's.";
    public string GatePinUncheckedPart { get; set; } = "The check on `main` without this pin could not say it all: {why}. What it did not find red there counts as the pin's.";
    public string GateSelectedRan { get; set; } = "Selected run, {minutes} min: {ran}.";
    public string GateSelectedNone { get; set; } = "Selected run: nothing was selected, 0 min.";
    public string GateSelectedNoneRan { get; set; } = "Selected run: nothing ran, 0 min.";
    public string GateSelectedLeft { get; set; } = "Left to the cut: {left}.";
    public string GateLeftBudget { get; set; } = "past the PR's {minutes} min";
    public string GateLeftWhole { get; set; } = "the whole solution is affected";
    public string GateLeftNoRecord { get; set; } = "no record";
    public string GateLeftMachine { get; set; } = "this machine cannot run it: {why}";
    public string GateUnreachable { get; set; } = "{endpoint} does not answer";
    public string GateLeftClock { get; set; } = "past the gate's clock";
    // Why pieces were left, with the minutes their record gives them.
    public string GateLeftMinutes { get; set; } = "{why}, ~{minutes} min";
    public string GateSelectedOwed { get; set; } = "Its selected run goes on beside the review ({ran}, {minutes} min at the last cut), and it lands only once that run is green too.";
    public string GateSelectedVerdict { get; set; } = "**Selected run (harness), {word} at `{sha}`** — {text}";
    public string GateSelectedRed { get; set; } = "the selected run is red, which takes this head's green back. That is the next round's work:";
    public string GateSelectedLost { get; set; } = "the selected run owed at `{sha}` said nothing by its clock: its job is gone, so the head is gated again.";
    public string GateRed { get; set; } = "{why}. That is the next round's work:";
    public string GateRedTests { get; set; } = "build or tests red";
    public string GateUnreadable { get; set; } = "a project or the solution of this PR could not be read, so nothing was built or tested";
    public string GateLapsed { get; set; } = "it was green on `main` at `{gated}`, and `main` (now `{main}`) has since changed what this PR changes or builds on. That green no longer stands: it is gated again before it merges.";
    public string GateWaits { get; set; } = "red only where `main` is red at `{main}`: not this PR's round. It is gated again once `main` moves.";
    public string GateTimedOut { get; set; } = "passed the {minutes} min";
    public string GateSaturated { get; set; } = "it passed the {minutes} min while the machine was saturated: {reading}";
    public string GateOutOfTime { get; set; } = "the run {late} with nothing red: {green}. No verdict: the head is gated again.";
    public string GateOutOfTimeWord { get; set; } = "out of time";
    public string GateOutOfTimeAgain { get; set; } = "the run {late} with nothing red: {green}. The second in a row at this head: the story is held for a person, and no gate runs until they lift it.";
    public string GateOutOfTimeRed { get; set; } = "the run {late} with nothing red: {green}. The second in a row at this head, red by time alone.";
    public string GateOutOfTimeTwice { get; set; } = "For a hand: see why PR #{pr}'s gate does not fit its {minutes} min, then take `stalled` off to have it gated again. It ran out of time twice in a row at `{head}` with no test red: {green}.";
    public string GateTestsGreen { get; set; } = "the build and {count} test projects green ({names})";
    public string GateBuildGreen { get; set; } = "the build green, no test project finished";
    public string GateNothingGreen { get; set; } = "the build had not finished";
    public string GateConflict { get; set; } = "the head does not merge with `{base}`: there are conflicts. The next round brings `{base}` in and resolves them.";
    public string GateBroke { get; set; } = "the gate broke on infrastructure, not on this PR ({error}). The head is gated again after a short wait.";

    public string BumpOwns { get; set; } = "This story owns the adaptation";
    public string BumpRedTitle { get; set; } = "fix: the default branch builds at {repo} {ref}";
    public string BumpRedStory { get; set; } = "Every release of {repo} waits on this one: the first comment says what is red.";
    public string BumpRed { get; set; } = "{repo} `{ref}` is released, but the gate is red at it on PR #{pr}, so the pin did not move. {owns}: its PR moves the pin in `{file}` to this version or a newer one together with it.\n\n```\n{failed}\n```";
    public string BumpRedClosed { get; set; } = "Red at `{sha}`: closed, and the red went to {owners}, whose PR moves the pin together with the adaptation.";
    public string BumpTestsRedTitle { get; set; } = "fix: the default branch's tests pass at the newest {repo} pin";
    public string BumpTestsRedStory { get; set; } = "The pin's PR waits on this story: its gate, which runs every product's browser suite, is red at a {repo} release. This story is built on the pin's branch, and each comment names a gate's failed tests. Each one is sorted against {repo}'s release notes: a test the release made stale is fixed on that branch, test files only, and the pin is gated again; a rule the release breaks goes to a {repo} story that names the test, and the pin waits for the next {repo} release.";
    public string BumpTestsRed { get; set; } = "{repo} `{ref}`: the gate of PR #{pr} (`{branch}`) is red at `{sha}`, so the pin waits open.\n\n```\n{failed}\n```";
    public string BumpBuildRed { get; set; } = "{repo} `{ref}`: the gate of PR #{pr} (`{branch}`) is red at `{sha}` with no failed test, and its branch holds merged work, so the pin waits open.\n\n```\n{failed}\n```";
    public string BumpBuildHeld { get; set; } = "Red at `{sha}` with no failed test: this branch holds merged work, so the pin waits open, and what failed went to #{story}, built on this branch.";
    public string BumpRedKept { get; set; } = "PR #{pr} stays open with the work merged into its branch, and what failed went to #{story}, built on that branch, as well.";
    public string BumpHeld { get; set; } = "Red at `{sha}`: the pin waits open, and its failed tests went to #{story}, built on this branch.";
    public string PinRedAfter { get; set; } = "the whole run of pin PR #{pr} (to {version}), which ended after the pin landed";
    public string PinRedOnMain { get; set; } = "`main` without pin PR #{pr} (to {version}), whose whole run found it";
    public string PinPr { get; set; } = "{repo} `{ref}` is released: this moves the pin from `{from}` to `{version}`. The gate judges the default branch at it, every product's browser suite included; green lands it, a red test `main` does not have without it holds it open for the story built on its branch.";
    public string PinStory { get; set; } = "Story: {story}.";
    public string PinSuperseded { get; set; } = "Superseded by the pin to `{ref}` (#{pr}).";
    public string PinCarries { get; set; } = "It starts at `{branch}` (#{pr}) and carries what was merged there.";
    public string PinKept { get; set; } = "The pin to `{ref}` (#{pr}) does not carry what was merged here: this PR stays open.";
    public string BumpClash { get; set; } = "{repo} `{ref}`: PR #{pr} (`{branch}`) holds work merged into its branch and does not merge with `{main}` at `{sha}`, so the pin waits open. This story's PR merges `{main}` into `{branch}` and settles the conflict there:\n\n```\n{files}\n```";
    public string BumpClashStory { get; set; } = "The pin's PR waits on this story, which is built on the pin's branch: each comment names what it waits on. A conflict with `{main}` is settled by merging `{main}` into this story's branch, so that its PR brings it into the pin's.";
    public string BumpClashHeld { get; set; } = "Does not merge with `{main}` at `{sha}`, and this branch holds merged work: the pin waits open, and the conflict went to #{story}, built on this branch.";
    public string PinMeets { get; set; } = "`{main}` moved the pin's line: `{main}` is merged into this branch at `{sha}`, with `{file}` as `{main}` has it and the pin at `{version}`. The gate judges the new head.";
    public string PinMeetsBehind { get; set; } = "`{file}` on `{main}` pins `{at}` already: `{main}` is merged into this branch at `{sha}` with its own pin, and this PR lands what was merged here. The gate judges the new head.";
    public string BumpBehind { get; set; } = "`{file}` on `main` pins `{at}` already, at or past `{version}`: nothing to move.";
    public string BumpConflict { get; set; } = "The pin does not merge with `main`: closed. The next release of {repo} opens it again.";

    public string SuiteRedTitle { get; set; } = "Regression red on main ({product})";
    public string SuiteRed { get; set; } = "**{product}**'s suite went {why} on `{sha}` ({where}).\n\n**What went red:**\n```\n{failed}\n```{detail}\n\nThe run's log and evidence: `{log}` on {machine}.";
    // A suite its clock cut with nothing red (`{why}` as in SuiteRed): what it left running, what was green, where it stood.
    public string SuiteOutOfTime { get; set; } = "**{product}**'s suite ran out of time with no test failed: it {why} on `{sha}` ({where}).\n\n**Started and not finished:** {unfinished}\n\n**When it was cut:** {green}\n\n**Its last lines:**\n```\n{tail}\n```\n\nThe run's log and evidence: `{log}` on {machine}.";
    public string SuiteNoneUnfinished { get; set; } = "no test project";
    // Under a red's names, what each failed test said (GateJob.Detail); `{detail}` in SuiteRed and MainRed is where it goes.
    public string RedDetail { get; set; } = "**What each failed test said:**\n{entries}";
    public string MainRedTitle { get; set; } = "CI red on main";
    public string MainRed { get; set; } = "`main`'s gate went {why} at `{sha}` — the commits in {range} are the suspects.\n\n**What went red:**\n```\n{failed}\n```{detail}\n\nThe gate's log: `{log}` on {machine}.";
    public string MainRedWithoutFix { get; set; } = "`{sha}` does not hold this story's merge `{merge}`: its red is no news about the fix, and the story stays in {stage}.";
    public string RedQuestion { get; set; } = "A release red waits for no hand: the crew rules its question by doctrine, and the work goes on.";
    public string RedRulingRefused { get; set; } = "An analysis of a release red ends `ready` or `done`, never `ruling`: its questions are the analyst's to rule by doctrine.";

    public string AndonStill { get; set; } = "The release andon ({product}) has nothing of the release to start and nothing of it running since {since} UTC: it waits for {waits}. The line runs behind it, and the release's work goes first the moment there is any.";
    public string ClosedNotTelemetry { get; set; } = "Only a `telemetry` story is closed by its analysis: the watch files it again if the error recurs, and nothing else would.";
    public string DoneNamesNoFix { get; set; } = "An analysis of a release red that ends `done` with no PR of the story merged names the commits of the default branch that fix it (`fix.txt`, one sha per line): with none the release has nothing to carry.";
    public string ObviousMerged { get; set; } = "Merged with no read: PR #{pr} — {title}. Every failed test was stale, as the change that broke it says:\n\n{said}";
    public string ObviousRefused { get; set; } = "PR #{pr} is no obvious fix: an obvious one touches only test projects, and this one touches {files}. It is read as any other.";
    public string ObviousReviewTitle { get; set; } = "review: PR #{pr}, an obvious red fix merged with no read";
    public string ObviousReviewBody { get; set; } = "PR #{pr} ({title}) fixed {story} as obvious — its failed tests were stale — and merged on its green with no read. Read it cold: a finding reopens {story}.";
    public string ObviousReviewFiled { get; set; } = "Its cold read is {story} (PR #{pr} merged with no read).";
    public string ObviousReviewNotFiled { get; set; } = "PR #{pr} merged with no read, and its review story was not filed ({error}): a hand files it.";
    public string RevertTitle { get; set; } = "revert {shas} on {branch}";
    public string RevertBody { get; set; } = "The commits that turned these tests red, reverted on `{branch}` for {story}: each test holds a rule the change never dropped.\n\n{tests}\n\nThe release job proves it on the failed tests and the gate's own selection; green lands with no read and is carried to the release branch.";
    public string RevertMerged { get; set; } = "Merged with no read: PR #{pr} — {title}, the harness's revert of the culprits.";
    public string RevertOpened { get; set; } = "The culprits of this red are reverted on `{branch}` by PR #{pr}, which lands on its green with no read.";
    public string CulpritReverted { get; set; } = "Reverted on the default branch (`{sha}`, {where}): it turned {tests} red, and each holds a rule this change never dropped — {story} says which. Built again, keeping that rule.";
    public string HalvedTo { get; set; } = "Halved: `{sha}` is the first commit of `{branch}` that turns {tests} red.";
    public string Race { get; set; } = "No commit of `{branch}` turns {tests} red, and run once more they pass: a race. {bug} names it, and the cut goes on.";
    public string RaceTitle { get; set; } = "bug: {test} fails under load";
    public string RaceBody { get; set; } = "`{test}` went red in {story} and passes alone on every commit of `{branch}`: it races. It must pass under load — no retry and no longer timeout.";
    public string CapReverted { get; set; } = "The andon's two hours ran out with no fix merged: the harness reverts the culprit.";
    public string CutUnpublished { get; set; } = "This red's cut went green on its tests and {what} was not published: {step}. `hand`: its cut is not tried again until a hand lifts it.";
    public string TriageRefused { get; set; } = "The analysis's sort of this red's failed tests (`triage.txt`) cannot be acted on: {why}. Each failed test is named once, as `<test> obvious <the sentence of the change that states the new value>`, `<test> complex <the culprit's sha on the default branch>` or `<test> none`.";
    public string CulpritMovesPin { get; set; } = "the culprit `{sha}` moves the pin of {repo}, and a pin is never put back: the fix is that repository's, filed there by the verdict `elsewhere`";
    public string RedRouted { get; set; } = "The fix of a product's red is built in the default repository, and no label routes it away: one that belongs in {repo} is filed there by the verdict `elsewhere`.";
    public string PinCulprit { get; set; } = "The culprit `{sha}` moves the pin of {repo}, and a pin is never put back: the fix goes in {repo}, and nothing is reverted or built here for it.";
    public string ElsewhereRed { get; set; } = "The fix goes in {parts}, and nothing is built here for it. Once the default branch holds the pin that carries it, the product's next release job proves it there and carries that pin's commit to the release branch.";
    public string RedStopped { get; set; } = "The release job can go no further with this red: {why}.\n\n**Tried:** {tried}\n\n`hand`: no release job takes it again until a hand lifts it.";
    public string CarryRefused { get; set; } = "The fix is on the default branch and does not apply on `{branch}`: {why}. That release is skipped and its branch left as it was; the next cut of the default branch carries the fix.";
    public string RedAstray { get; set; } = "This red's fix, PR #{pr}, merged into `{base}` and not into `{default}`: a release job reads a red's fix on `{default}` and carries it from there, so no merge it waits for is coming.\n\n`hand`: no release job takes it again until a hand lifts it. Lifted with a merged PR into `{default}` that names this story (a title that opens with `{key}#{story}:`), that merge is proved, carried and cut; lifted with none, the red goes on as one with no fix.";
    public string RedIdle { get; set; } = "The release job still ends with nothing done on this red, {minutes} min after its fix merged: {why}.\n\n`hand`: no release job takes it again until a hand lifts it.";
    public string NamedRan { get; set; } = "The red's tests ran on it: {tests}.";
    public string NamedNone { get; set; } = "None of the red's tests ran on it, for the run ended before any did: {tests}.";
    public string NamedGone { get; set; } = "No test runs by the name of {tests} (renamed or removed), so the fix is read.";
    public string DoneOwesMain { get; set; } = "This story's fix merged into `{branch}` ({prs}) and `{default}` does not hold it yet: `{verdict}` would end the story short of its carry. The analysis ends `ready`, for the builder to carry it; a fix `{default}` must not get wears `no-carry`, a hand's label.";
    // A story now built on a line's branch (`{line}`) whose branch on the remote was born on the default one.
    public string BornOffItsLine { get; set; } = "`{branch}` was born on `{default}`, not on `{line}`: continued, its PR would bring into `{line}` commits that line never took. This voyage starts from `{line}`'s tip and its push replaces the branch; the earlier work is kept at `{kept}`, to pick from.";
    public string DoneOffItsLine { get; set; } = "This story is of the fix `{version}`, which is cut from `{branch}`, and that branch does not hold {what}: `done` would leave the story out of that version. The analysis ends `ready`, for the builder to bring the change to `{branch}` by the story's PR into it (the commit of `{default}`, picked with `-x`); `{default}` already holds it, so no carry is owed.";
    public string DoneFixNotThere { get; set; } = "The analysis named {sha} as holding this story's work, and the default branch holds no such commit.";

    // What the release job says on the issue that asked for its cut (ReleaseIssues): `{version}` is the tag
    // in backticks or ReleasePreview; `{beyond}`, `{epics}` and `{carried}` are the blocks under it, each
    // empty with nothing to say. ReleaseLeft is a comment of its own, after the published one.
    // ReleaseStamped is what the walk of the published tag says, `{kept}` empty or ReleaseKept, and
    // ReleasePreviewStamped what it says on a preview. ReleaseDispatched is said before the workflow is
    // pressed, ReleaseOverdue once when the press brought no version out in the worker's PublishMinutes
    // (`{minutes}`), ReleaseNotPressed when the code host refused the press (`{error}`).
    public string ReleaseStarted { get; set; } = "The release job cuts this release: {version}, at `{sha}`.{beyond}{epics}";
    public string ReleasePreview { get; set; } = "a preview";
    public string LineBeyond { get; set; } = "\n\n**Its line's branch carries beyond this release's scope**, merged since {last}: {stories}{more}.\n\n{titles}";
    public string ReleaseBeyond { get; set; } = "\n\n**The default branch carries beyond this release's scope**, merged since {last}: {stories}{more}.\n\n{titles}";
    public string ReleaseHalfEpics { get; set; } = "\n\n**Epics half done:** {epics}.";
    // A fix release's own cut went red on its line's branch (`{branch}`) at `{sha}`: LineRedTitle and LineRedBody
    // are the `bug` story filed for it under the release (#{release}), LineRed what the release says of it.
    public string LineRedTitle { get; set; } = "fix: {product} {version} is red at {sha} on {branch}";
    public string LineRedBody { get; set; } = "This is a story of the fix release #{release}: it is built on `{branch}` and its PR merges there, then the fix is carried to `{default}` by a PR of its own. The release is cut again once that first PR is merged.";
    public string LineRed { get; set; } = "Its suite went red at `{sha}`, the tip of `{branch}`: the fix is #{red}, a `bug` story of this release, built on that branch and carried to `{default}`. This release is cut again once its PR there is merged.";
    public string ReleaseRed { get; set; } = "Its suite went red at `{sha}`: the red is #{red}, and the release job works it at once. This release stays open until it publishes.";
    public string ReleaseHeld { get; set; } = "The red of this release, #{red}, waits under `{hold}`: so does this release, until a hand lifts both.";
    public string ReleaseWaiting { get; set; } = "This release wears `{hold}`: its red, #{red}, is mended on the default branch and nothing is cut. With the hold lifted, the release is cut again from there.";
    public string ReleasePublished { get; set; } = "Published `{tag}` at `{sha}`.{carried}";
    public string ReleaseDispatched { get; set; } = "`{workflow}` is pressed at `{sha}` for {version}: the code host cuts and publishes it, and this issue says it published once the version is out.";
    public string ReleaseStands { get; set; } = "`{tag}` stands at `{sha}` and this release was never said published: its cut stopped after the tag, and in {minutes} min no machine that publishes {product}'s cut has finished it. The one that reads it now cannot: {cannot}. A machine that can publishes its page and says the word, with nothing cut again.";
    public string ReleaseOverdue { get; set; } = "`{workflow}` was pressed at `{sha}` for {version} and no such version is out after {minutes} min: its run failed or never ran, and it is read on the code host.\n\n`hand`: taking it off presses the workflow again. If the version comes out meanwhile, this issue goes on by itself.";
    public string ReleaseNotPressed { get; set; } = "`{workflow}` was not pressed at `{sha}`: {error}.\n\n`hand`: taking it off presses the workflow again.";
    public string ReleaseWalked { get; set; } = "Every story of this release is closed: the version is walked.";
    public string ReleaseStamped { get; set; } = "The walk of `{tag}` is done: what shipped in it wears this release's milestone.{kept}";
    public string ReleasePreviewStamped { get; set; } = "The walk of `{tag}`, this preview's cut, is done: what shipped in it and wore no milestone wears `{tag}`'s.";
    // What a release that opens a line says once when a fix entered an earlier line (`{line}`) after its cut began.
    public string ReleaseOvertaken { get; set; } = "Nothing is published from this cut: it does not hold the fix #{story} merged into the line {line}. Once `{default}` holds its carry, or the story wears `no-carry`, this release is cut again from `{default}` and its suite runs there.";
    // What a release that opens a line says once of a closed story it waits for: its merge into an earlier line's
    // branch (`{branch}`) is still owed to the default branch.
    public string ReleaseLacks { get; set; } = "This release waits for #{story}, which is closed: its fix merged into `{branch}` and the default branch does not hold it. Only its carry settles that, or `no-carry` on the story: reopened to Ready, the story is carried.";
    // What a published release issue says once of a story that wears its milestone and is worked again.
    public string ReleaseReturned { get; set; } = "#{story} is being worked on and wears the milestone of this version, which is published — QA sent it back, or it was put there since: what is built for it now is in no cut of this version, and it is built on the default branch. Put it in a new patch's milestone, or in the next version's.";
    public string ReleaseKept { get; set; } = " Shipped in it and left in the open milestone each wears: {stories}.";
    public string ReleaseCarried { get; set; } = "\n\n**It carries:** {stories}{more}.";
    public string ReleaseMore { get; set; } = " and {count} more";
    // A fix made on a line's branch (`{branch}`) and its way to the default one (`{default}`). LineLanded is the
    // reviewer's word once the PR into the line merged; CarryOf what the carry's PR says it is, `{picked}` the
    // merges it carries and `{prs}` their PRs; CarryBody the rest of a PR picked with no hand; CarryMerged its
    // landing with no read; CarryConflict and CarryRead why a builder is seated for it; CarryHeld that the
    // default branch already holds the change. CarryListed names the files of the fix that the repository's
    // `Build.CarryRead` lists (`{files}`), and CarryListedNote is what a deployment adds about them (`{note}`).
    public string LineLanded { get; set; } = "Merged into `{branch}`: PR #{pr} — {title}. The fix is owed to `{default}`, by a PR of its own: this story is back in **Ready** for that carry, and is Merged once it lands. A fix that must not go there wears `no-carry`, with the reason said here.";
    public string CarryOf { get; set; } = "Carry of the fix of {story} as it merged into `{branch}` ({picked}; {prs}), onto `{default}`.";
    public string CarryBody { get; set; } = "Picked with no hand in it. Its gate is its proof: green, it lands with no read.";
    public string CarryRead { get; set; } = "The fix merged into `{branch}` ({picked}) picks onto `{default}`, and it touches files a carry is always read for. A builder carries it on `{carry}`, and its PR is read as any other.";
    public string CarryNotSquashed { get; set; } = "{prs} did not merge into `{branch}` as one squash commit that names its PR: the pick holds the last commit of each, which may not be its whole change. The carry brings every commit of it.";
    public string CarryListed { get; set; } = "These files are carried under the same names as on `{branch}`, never re-created: {files}.{note}";
    public string CarryListedNote { get; set; } = "";
    public string CarryMerged { get; set; } = "Merged with no read: PR #{pr} — {title}, the fix carried from its line's branch as it merged there.";
    public string CarryConflict { get; set; } = "The fix merged into `{branch}` does not apply on `{default}`: {why}. A builder carries it: the same fix on `{default}`, by a PR of its own from `{carry}`, and nothing else.";
    public string CarryWaived { get; set; } = "This story wears `no-carry`: its merge into `{branch}` ({prs}) is its landing, `{default}` takes no carry of it, and the story goes to **Merged**.";
    public string CarryClosed { get; set; } = "Closed with no merge: {story} wears `no-carry`, so `{default}` takes no carry of this fix. The reason is on the story.";
    public string CarryOpened { get; set; } = "The carry to `{default}` is PR #{pr}.";
    public string CarryShut { get; set; } = "The carry to `{default}`, PR #{pr}, was closed with no merge, and `{default}` still lacks the fix merged into `{branch}`. It is not opened again: a fix `{default}` must not get wears `no-carry`; to carry it again, lift `hand`.";
    public string CarryHeld { get; set; } = "`{default}` already holds the change merged into `{branch}` ({picked}): there is nothing to carry, and the story goes to **Merged**.";
    // What a builder's job says once on a story of a fix release ({version}) whose line has no branch
    // and no tag to make it at. LineNotOpened: what a published release that opens its line says when that branch
    // could not be pushed at its tag (`{tag}`).
    public string LineMissing { get; set; } = "This story is of the fix release `{version}`, whose stories are built on `{branch}`, and the repository has neither that branch nor a tag of that line to make it at. No builder takes it until that branch is there.";
    public string LineNotOpened { get; set; } = "The line's branch `{branch}` could not be opened at `{tag}`, the version this release published: {why}. A hand pushes it there; until it stands, a fix of this line is built from the line's newest tag.";
    public string ReleaseLeft { get; set; } = "**Not in this version:** {stories} — their work is not in what was cut, and they no longer wear its milestone.";
    public string ReleaseVerdict { get; set; } = "The analysis of a release ends `ready` or `ruling`, each with its `comment.md`, or `hand`: a release is never split, sent elsewhere, closed or done by its analysis.";
    public string ReleaseBlockersRefused { get; set; } = "Not linked as blockers of this release (`blockers.txt`), each line is one open issue, `#123`: {lines}.";
    public string ReleaseBlockersInside { get; set; } = "Not linked as blockers of this release (`blockers.txt`), they are in its milestone and hold it as its scope already: {lines}.";
    // The same, of the ones that wait for this release themselves.
    public string ReleaseBlockersRing { get; set; } = "Not linked as blockers of this release (`blockers.txt`), each waits for it already (an arrow reads \"waits for\"): {lines}.";
    public string ReleaseScopeRefused { get; set; } = "Not given this release's milestone (`scope.txt`), each line is one open story that wears no other: {lines}. One that wears another milestone is that one's, or holds the release as a blocker; another product's story ships in that product's own release, and holds this one only as a blocker; a release that wears none is a preview, with none to give.";
    public string ReleaseAsked { get; set; } = "This release names no story: it is cut where {check}'s suite first goes green from `{sha}` on, and that suite is asked for there.";
    public string ReleaseNothingNew { get; set; } = "Nothing reaches {product} since `{last}`: there is no preview to cut. Closed with nothing published.";
    public string ReleaseChanged { get; set; } = "This release was analyzed as {read} and asks for {asks} now: nothing is cut, and it goes back to Analyze.";
    public string ReleaseJoined { get; set; } = "{stories} joined this release's scope after its analysis read it: nothing is cut, and it goes back to Analyze.";
    public string ReleaseRefused { get; set; } = "This release is not cut: {why}.\n\n`hand`: no release job takes it until a hand lifts it.";
    // A release whose product's releases have rings (ProductOptions.Ring): ReleaseBuilt is said for each build it
    // publishes before its version, `{walked}` empty or, on a preview, PreviewWalked; BuildShipped once the build's
    // stories are where they are walked. RingAsked, RingUp, RingFailed, RingHeld, RingWaits, RingAnew, RingStays, RingGone and RingTaken are the ring's own, `{reason}`
    // empty or what Ops said, fenced; TestRing is what `{ring}` reads as where the release is walked on the test tenant.
    public string ReleaseBuilt { get; set; } = "Built `{tag}` at `{sha}`, for its walk: no version is published yet.{carried}{walked}";
    // What a release whose builds are walked says once of a fix merged into an earlier line that none of them holds.
    public string ReleaseWithout { get; set; } = "`{build}` is walked and does not hold the fix #{story} merged into the line {line}, which its builds were cut without.\n\n`hand`: lifted, `{tag}` is published without it. To bring it, give this release's milestone to a story that makes that change: it is built on `{branch}` and goes out in the next build.";
    // What a release whose milestone was changed after a build says once of that build.
    public string ReleaseOther { get; set; } = "`{tag}` is a build of what this release asked for before its milestone was changed: no version is published from it, and a ring of its own at it is removed. What the issue asks for now starts with a build of its own.";
    public string PreviewWalked { get; set; } = "\n\nA preview is walked by whoever asked for it, on its ring, and publishes no version. Closing this issue removes the ring.";
    public string BuildShipped { get; set; } = "What went in `{tag}` is on the board where it is walked.{kept}";
    public string BuildKept { get; set; } = " Planned for another version and in this build, so walked with it: {stories}. Each keeps its milestone.";
    // What a release says when its version is due and its last build carries stories nobody walked.
    public string BuildHolds { get; set; } = "`{tag}` is not published: `{build}` carries {stories}, open and not walked on this version's build. They are walked with it first.";

    // What a release says of the stories it cannot tell its build carries, a line for each with why.
    public string BuildUnsure { get; set; } = "No version is published from `{build}` while it cannot be told whether it carries these. It is asked again until it can.\n\n{stories}";

    // What a release says once of the merged PRs its build holds that nothing places on a story, a line for each.
    public string BuildStrays { get; set; } = "In this build, of no story: `{build}` holds these merged PRs, and no title, branch, description or commit says whose they are. They hold nothing, and nobody walks them unless a person does.\n\n{prs}";

    // What a release says once of a story its build carries and no worker takes from where it stands.
    public string BuildWaits { get; set; } = "The version waits for #{story}, which `{build}` carries and which stands in {stage}, where no worker takes it. Put it in Released to have it walked, or close it once a person walked it.";

    public string RingAsked { get; set; } = "{ring} is asked for `{tag}`.";
    public string RingUp { get; set; } = "{ring} runs `{tag}`: {url}";
    public string RingFailed { get; set; } = "{ring} failed at `{tag}`. It is asked for once more.{reason}";
    public string RingHeld { get; set; } = "{ring} does not get to `{tag}`: {why}.{reason}\n\n`hand`: taking it off asks for it again.";
    public string RingWaits { get; set; } = "{ring} does not get to `{tag}` yet: {why}.{reason}\n\nNothing is asked of a hand: it is asked for again by itself, and this is said once until it is up.";
    public string RingStays { get; set; } = "{ring} is still not removed: Ops tried and it failed.{reason}\n\nIt is asked for again every few hours, and this is said once. Taking the ring down in Ops ends it.";
    public string RingAnew { get; set; } = "{ring} is removed, to be made anew at `{tag}`.";
    public string RingGone { get; set; } = "Its ring is removed.";
    public string RingTaken { get; set; } = "{ring} was taken down in Ops at `{tag}`.\n\n`hand`: taking it off has it made again.";
    public string ReleaseRing { get; set; } = "Its ring";
    public string TestRing { get; set; } = "The test environment, where this release is walked,";
    public string ReleaseUnpublished { get; set; } = "This release's cut went green and {what} was not published: {step}.\n\n`hand`: it is not cut again until a hand lifts it.";

    // A story the harness filed for a red suite or a red main: the release's work, which no hand rules.
    public bool IsRed(string title)
    {
        var slot = SuiteRedTitle.IndexOf("{product}", StringComparison.Ordinal);
        var suite = slot < 0 ? SuiteRedTitle : SuiteRedTitle[..slot];
        return title.StartsWith(suite, StringComparison.Ordinal) || title.StartsWith(MainRedTitle, StringComparison.Ordinal);
    }

    // The template with its `{name}` slots filled.
    public static string Fill(string template, params (string Name, object? Value)[] values)
    {
        var text = template;
        foreach (var (name, value) in values)
        {
            text = text.Replace("{" + name + "}", Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "");
        }
        return text;
    }
}
