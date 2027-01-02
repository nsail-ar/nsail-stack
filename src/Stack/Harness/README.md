# NSail Harness

A local dispatcher for an AI crew: it reads a board (stories, PRs, CI, what is in flight), plans
the next work in one fixed order — finishing before starting — and starts what fits on this
machine: an analyst shapes a story, a developer builds it to a PR, the harness's own gate builds
and tests the PR, a reviewer reads it cold and lands it, a release cuts what landed — on a
release branch: the job whose suite goes red files the red and takes it to the end in the same turn, sorted, fixed,
proved, read and merged on main, then carried to that branch, where only what failed
runs again before the cut; once the cut is published, its
stories go to Released — and a QA walker checks it live. The seats hold no board or code-host token: the harness hands each one its story on disk and acts on
the files it leaves.

| Project | |
|---|---|
| `NSail.Harness.Sdk` | the API's contract: its messages (`Api/`, NSail Stack messaging with `[Http]` routes) and models, and a generated typed client (`AddHarnessHttpClients`) for whoever drives the harness from elsewhere |
| `NSail.Harness` | the core: planner, loop, jobs, the API's handlers, and the seams every outside system plugs into — `IBoard`, `IRepository`, `IStoryLock`, `IAgent`, `ILaneEnvironment`, `ILogSource` |
| `NSail.Harness.GitHub` | the `GitHub` provider: a board (issues, each in a column of a project), the code host and the story lock (`AddGitHub`) |
| `NSail.Harness.Claude` | Claude Code as the seats' agent (`AddClaude`) |
| `NSail.Harness.OpenObserve` | OpenObserve as the `OpenObserve` log source a Watch worker reads (`AddOpenObserve`; `OpenObserve:Endpoint`, `Organization`, `Stream`, and a reader's `Username`/`Password`, each also as a `...File`; also the read door's telemetry, over the streams `Readable` (whole) and `Production` (error lines' fingerprint) list; each search takes its client from the client factory, so its pooled connections are recycled with the factory's handler; a search unanswered within its client's timeout or cut off is sent once more, and a second such failure throws `ProviderTimeoutException` or `ProviderTransportException`; an answer, any status, is not sent again) |
| `NSail.Harness.Hosting` | what every host is, added to a plain `WebApplication`: `builder.AddHarness()` and `app.MapHarness()` (service or daemon, machine-local settings, the log file, the API and its reference, the status page) and the build-turn shim |

- **The order** is the workers' (`Workers/WorkerPlanner.cs`, one pure function) with its tests over
  hand-written boards (`test/Stack/Harness`), planned with a whole crew's sample configuration
  (`harness-settings.json` there). A rule changes there and in
  its test together.
- **Everything a project names lives in configuration** (`Harness` section, `HarnessOptions`); the
  code's defaults are neutral, a crew's values are its host's `appsettings.json`:
  - `Board` and `Repositories`, each naming its `Provider`. One harness runs one board; two boards
    are two harnesses (their limits split by hand on a shared machine). The repository
    without a `Label` is the default; a story whose only area label is another's is built there.
    A story with that label beside other areas has two halves: it builds in the labelled repository
    until a PR of it merged there, then in the default one.
    `Authors` lists the logins whose PRs are the crew's there (none: any author; when listed, it
    includes the login of the token that opens the harness's own PRs). A PR whose head lives in
    another repository (a fork) is never matched, gated, reviewed or merged.
    The default repository's story PRs are gated, read and landed by the harness once the settings name a
    Verify worker over PRs, enabled on this machine or not: a machine with it off (`Enabled: false`) runs no PR
    gate and works by the verdicts the other machines write, so a head with none waits for one of them; the same
    of main's gate and its `Target: main` worker. The start line says both: `gate: runs off, judges acme/app on`;
    another's are when it is `Gated` (it then names a `Build`, which the start checks): the gate builds them
    with that `Build` in that repository's slots, never the worker's `Command`, which is the default
    repository's; the reviewer reads them there, and they queue and lapse and land as the default's,
    each repository its own queue. A pin's PR stays the default repository's. Any other
    repository keeps its own CI and its own review, and a green head of it unread past
    `UnreadElsewhere` is a plan's note. A `Gated` repository's main has no gate of its own (main's gate and
    its red-main story are the default repository's): a red its heads share with its main is each one's
    round, and no `waits` holds them. A gate's or a review's log lines name the repository when it is
    not the default (`gate nsail-stack#618`), and `harness.jobs` carries a `repository` tag: the one
    the job's PR is in, else the default.
    `Board:RetryDelay` (default one second) spaces the three attempts at a column write, which together end within a fixed ceiling (a wait the provider asks inside it counts): when they
    all fail, the project item that call added is removed, so no story reads as columnless. The project's and its columns' ids are read
    on every write, since a column recreated on the board takes a new id; a board with no column by the stage's name fails
    `SetStage`, and `TrySetStage` answers it `false` with a warning, as it does a provider's failure.
    `Board:ReleaseLabel` names the label that makes an issue a release, whose version is the title of the milestone
    it wears (below, the release issue); with no label nothing reads an issue as a release, nor a milestone as a version.
    With one, the open milestones are listed at most every `Board:MilestonesMinutes` (default 5) on each machine.
    A story the harness files is born with its labels and found again by its title among the open
    issues (the list API, never the search index), so labels stay free to edit.
    The harness creates its own labels: a `Live` start reads the board's and creates each one of `Labels.All`
    it lacks (`walk-on-test` only where a product's `Ring` is `Own`), through the label mapping below and ignoring case (`HarnessLoop.EnsureLabels`, `IBoard.CreateLabel`). One the board
    holds is never written, two harnesses creating the same one at once is no error, and the prefixes (`area:`) and the
    labels a configuration names (`RedLabels`, `HarnessLabels`, a seat's `RuledLabel`) are not its to create. A token
    that may not create one (on GitHub it needs to write issues), or a board that does not answer, stops nothing: the
    log says it, and `/status` (`LabelsFailing`) and the status page name each label left uncreated until the next start.
    A board that holds one of them in another case maps it in `Labels`, since the harness reads a story's labels by their exact name.
    `GitHubLiveTests` proves the creation on the real GitHub (*The live tests*, below).
    A board that names its columns or labels otherwise maps them (`Stages`, `Labels`); a repository
    says its `DefaultBranch`, and its `Build` (`Kind` DotNet: the solution, the `Roots` whose changes
    seed projects (a file no project sits above, inside them or not, seeds the projects that compile it by link, `CompileLinks`, unless a `.props` or `.targets` links it, which is every project's; any other non-Markdown change outside them builds it all), the `Everything` that builds it all (file names or patterns, matched anywhere, by default solutions, `global.json`, props, targets, `nuget.config`, `.editorconfig`, `Directory.Build.rsp`, `*.globalconfig`; paths, folders or globs, such as `.claude-plugin` or `src/Web/client/**`), the `Owners` (a folder to the project that builds it, so a file under it seeds that project, as a front end built by a host project), `Unbuilt` (folders or globs, such as `.github/**`, whose changes build nothing, as Markdown does; `Everything` wins over these, `Owners` and Markdown), the `Tests` and their `TestFilter`, `Integration`: the packages or projects whose reference, direct or through a referenced project, makes a test project an integration one, which the gate builds and does not run unless `GateIntegration` (then a PR's gate runs, a project its filter leaves no test in failing nothing, — main's leaves them, as it leaves the browser suites, to the cut, which is its net — the affected ones, the integration suite's last reds left out, and none when the whole solution is affected), `Parts`: folder patterns, as `src/Kits/*`, each naming a part by the folder it matches — with them, the integration projects and browser classes a gate runs are those of the parts the change's own projects sit in (a test project of a touched part, a class that opened a page of one), not of everything built on them, while a project in no part (an app's tests, which compose what they reference) runs whenever the change affects it, so a kit's change runs the tests of each app over it, `GateMinutes`: the one budget of a PR's selected run — the integration projects above and the classes of each browser suite a change can reach (`SuiteRecords.Select`: a class that opened a page of a project the change reaches, a page of a project the change newly composes into the suite's product counting as reached, a class whose file changed, every class when a file of the suite, or one it links, that declares no test class changed, Markdown aside, and the classes its map marks `always` whenever its project is affected), the suite's last reds left out, in its release worker's environment — together, each at the minutes its last cut took (an integration project's off its integration suite's record, `SuiteRecord.Projects`, one new to it at the record's average; a class its map marks `"narrows": "pages"` at the share of its pages the change reaches, and it runs with those pages' projects in `HARNESS_SUITE_REACHED`, names separated by `;`), class by class: the `always` ones first, which run whatever they take, then the tests the story's analysis listed (`StoryTests`, the newest list the fleet said on the story's thread: a class of a browser suite by the suite's folder and its name, an integration project, under `GateIntegration`, by its folder — whenever the gate builds anything, they run whether the change reaches them or not, the whole solution affected included, built beside what it affects, and are left to the cut as any other piece is; a browser suite's folder alone selects every class of it too, built as they are, but among the rest and not ahead of them, so the whole solution affected leaves them to the cut; a listed test project that is neither runs with the unit tests; a PR of no story and a pin's gate have none), then those whose own file changed, then the rest and the integration projects, the cheapest first, while they fit and the gate's clock has them left; what does not fit, has no record of its suite's last whole run (the fleet's or the machine's: a browser suite the change affects that none records is named too), comes with the whole solution affected (the `always` classes still run), or is what this machine cannot run (an endpoint its release worker names as `Reachable`, itself or through a condition it uses, does not answer here; a browser suite whose Chromium, brought by its Playwright's installer, does not launch here as the gate's tests would launch it — checked only for a suite with a class that fits, its minutes then going to the next), the cut runs, the verdict names it, and the PR is not red for it; a browser or Postgres test that hangs is cut (`DotNetBuilder.SuiteHangMinutes` with no test ending, a suite's cold start included) and is a red by its name, a pin's whole run included; a selected piece starts only while the clock holds its time and that hang cut; otherwise the release's cut runs it (zero, the default: no browser class, and the integration projects with no budget; a filter that matches no test left, the map being older than the tree, runs nothing and fails nothing). A story's PR with a selected run makes it beside the review (*A PR's selected run*, below); a pin's gate and a PR of no story say one verdict, after everything, `Npm`: the root npm scripts each suite runs, and each gate that built the whole solution, after `npm ci` and the build, before the tests, because they judge what the whole build writes; so what a script judges — the workspaces' sources, its manifests — goes in `Everything`, or a change to it alone builds narrower and the script does not run, and `Guards` with their `GuardMinutes`: the test projects, by file name, the harness itself runs on a builder's commits before it pushes them, a red going back to that builder instead of to the gate (`Guards`, below)): the
    gate builds and tests what a change affects through the solution's ProjectReference graph (the
    `Solution` itself, when its change only adds projects — their entries, configurations, nesting and new solution
    folders, `DotNetBuilder.AddedOnly` — seeds those projects instead of building it all, so a new kit builds itself and
    what references it; a PR
    red only where main's own gate is red waits for main to move (main's red at the main it merged is the set main's
    gate found, read off the `harness:main-red:<sha>:<set>` marker its report on the open red-main story carries, so a
    harness that did not gate that main, or restarted since, knows it as the one that did): no round owes it — except the red-main story's own PR,
    the one that moves main: its red is its round, whatever part of main's red it already fixes, and a head of it already
    marked as waiting is gated again, so its red verdict names what failed for the round (`WorkerPlanner.StateOf`); a head carries one verdict, whichever
    harness gates it: a gate re-reads the PR's thread when it starts and again before it writes, and when another harness
    judged the head meanwhile (green or red; waiting on main is none) it stands down with no comment, no status and no
    event, a line in its log alone, and a green at a head outlasts any later red there (`Markers.GateAt`); a verdict of any color, one that waits for main and a selected run's included, names the machine and the Harness version that gave it, in its words (`Texts:GateBy`) and as `harness:gate:by:<sha>:<machine>:<version>`, which no Harness reads as a verdict; a green is of the
    main its gate merged, which its marker names: before a merge, when main has since changed a project the head changes or
    builds on, or the head a project that change builds on (`IBuilder.Meets`; two changes that only share a dependent do not
    meet, and one that cannot be proven narrower than everything does), the green has lapsed — the PR says so
    (`harness:gate:lapsed:<sha>:<main>`), the clean read stands as an approval, and the head is gated again on today's main
    and lands with no second read. The heads for the default branch their reviewer read clean and that can still land as they stand (gated green, or not judged yet at
    their head, their story in a column a gate takes and held by no hand) are the merge queue, in PR order (`MergeQueue`): only a clean read holds a place, so an approved head never waits for an unread one. A
    head is gated on top of the approved heads before it, its first gate too, never on an unread one (`WorkItem.Ahead`: each that merges, in
    order, leaving out one that does not, then the head; the affected set is what the head changes over that stack), and
    its green names the tree it tested and the heads it stacked (`harness:gate:stack:<sha>:<tree>:<pr-sha,...>`). An approved head lands
    after them: while an older head is open, read clean at its head and not red, it waits, whether its gate stacked that head or the read came since (`ReviewJob.Behind`), and the planner
    lands no approved head with an approved one before it. The fix of a red — main's or a release suite's — queues behind nothing: the red holds the line behind it. A head before it that changes, goes red or is held leaves
    the stack it was tested in, and the heads behind are gated again; so is, once, a green stacked on a head nobody read clean. A head not yet read clean holds no place: what is approved lands
    before it, and its green stands while that leaves the tree its gate tested, or, when it stacked on no head, touches nothing it changes or builds on, and is gated again
    otherwise, when its clean read comes — a slow read pays one more gate, the approved pay no wait. A green stands whenever landing it makes the tree its gate tested,
    whatever moved on main; a stacked one that does not make that tree has lapsed; a gate that broke on infrastructure writes
    no verdict and no status, only an unmarked comment — the machine's own disk or git, not even that: its log alone — and the head is gated again after the backoff,
    and so is every gate that runs out its clock with no test red while the machine is saturated (its
    comment, said once per head, carries `harness:gate:saturated:<sha>`, which is no verdict; with a test red only the first at a head is the machine's); a unit test that runs past the hang cut (`DotNetBuilder.HangMinutes`, under the Verify `Minutes`) fails
    the run naming it (blame, no dump), so a hung or starved test is a red, not the clock spent; any other run that passed its `Minutes` with
    nothing failed is no verdict either: its comment names what was green (the build, each test project that passed) and carries
    `harness:gate:late:<sha>`, the status reads pending, a green that was waiting for its selected run is taken back, the Verify event `OutOfTime` fires (no action by default),
    and the head is gated again on the next pass. The second in a row at the same head, counted since a hand last lifted a hold, holds the story for a hand
    (`stalled` with `harness:hand-held`, `HarnessTexts.GateOutOfTimeTwice`, event `Held`): no builder can fix a clock, and no analysis reads it first. A run on a saturated
    machine is none of the two. A PR with no story, a pin's, is red by time alone at that second one; a malformed project or a
    missing solution in the PR is its red), and a
    Release's `Suite` (a test project, `{Product}` its name) runs there — no script; so does a Release with `Integration`, whose suite is every integration test project and takes a build turn and no browser's. A whole run of either, green or red, leaves the gates its record (`SuiteRecord`) on its machine's disk (`suites/<repository>/<worker>.json` under the work root) and on the fleet's (`FleetRecords`: the one commit of `refs/harness/suites/<worker>` on the repository's remote, a ref per suite so machines publishing different suites never race, reached by address; a record the remote refuses leaves the cut as it was, and its log says so). A PR's gate on any machine selects by each suite's newest record (`SuiteRecord.At`), the fleet's or its own disk's (its disk's alone when the fleet's do not read), whether its worker is enabled there or not; a pin's gate runs by its machine's own (below). A record holds its red tests, the seconds each test project took (read off the summary line `dotnet test` writes for it; a run that wrote none carries the newest the fleet or the disk knows), and for a suite that writes one, its map — the suite is given a file in `HARNESS_SUITE_MAP` and writes `{ "classes": { "<class>": { "seconds": n, "projects": ["<project file name>"], "pages": [{ "page": "<route>", "project": "<project file name>" }], "always": true, "narrows": "pages" } } }`, each test class, the seconds it took and the projects whose pages it opened, and where it has them the pages (an object of page to project reads too) and the two marks a gate's selection reads (`GateMinutes`); a run that wrote none carries the newest map known, whichever machine wrote it. A run that ended before its tests, or one narrowed to some tests, leaves the last record standing. Another repository
    says its `Pin` when the default one builds against a version of it (a file, a pattern, the ref):
    a release holds that repository's merges when the version its tag pins does, and a story merged
    there has landed on the default branch at the oldest commit whose pin names a version holding
    that merge (`RepositorySet.LandingOf`): until then a red fix is not cut, QA does not walk it,
    main's gate has not judged it. A story it blocks is held only until a release of that repository
    holds the merge (the newest tag named like the pin's ref, `SnapshotReader.ReadAwaitingRelease`),
    not until the pin does: the dependent is often the adaptation the pin cannot move without, so its
    PR moves the pin. A pin's `Branch` (`stack/v{version}`) is the head of the PR that repository's release
    opens to move the pin (`PinBumps`): the first Verify worker gates it like a story's, with no story
    behind it, and past its own tests it runs every browser suite of the fleet whole — the `Suite` of each
    Release worker of the shared configuration for the default repository, whether this machine enables
    it or not (`PinSuites`) — each in its worker's environment from the record its cut left on that
    machine (never another machine's), the cut's last reds left out (a suite whose record holds more of them than `DotNetBuilder.WholeLeavesOutMost` is not run whole without them:
    the machine lacks it, below; one whose record a cut wrote during the gate is not run, the run is short of it, and its green says so (`Texts:GatePinShort`) and lands nothing), under a suite's build turn and with the minutes those cuts took
    and one hang cut (`DotNetBuilder.SuiteHangMinutes`) added to the Verify `Minutes`, whatever the change reaches and whatever `GateMinutes` says (the
    repository's builder runs them; a Verify `Command` runs none). Only a machine that runs them all plans
    a pin's gate while its head has no verdict to land on, a green that ran less counting as none whichever machine
    gave it (`PinBumps.Standing`; a fleet that names no suite lands its pin on any green): on any other (a suite's worker off in its Local, no record of its cut on the
    machine, a record there with more reds than a whole run leaves out, or a Verify `Command`) the pin is not planned and the plan's notes name the suites it lacks, and with no such machine up the pin waits.
    A gate that would still skip one, its record missing on the machine or over that count, never says green: it ends idle
    with no verdict, its log and outcome naming the suite. One machine runs it at a time: it holds the
    fleet-wide lock `pin-<pr>` (`HarnessLoop.CutOf`), renewed, released and swept as a cut's is. A record
    naming a project the tree no longer has is older than the tree: its suite is said gone, not red.
    Its log ends naming each suite and its result, and a green names each
    suite it ran, with how many tests red at its cut it left out when any (`Texts:GateSuitesRun`, `Texts:GateSuiteLeftOut`, beside `harness:gate:whole:<sha>`), or says none was in the tree to run.
    A red one's failed tests run once more, by name, on the main it merged, without the pin (`FailedAgain`), in the
    same slot, under the same turn and on what is left of the clock. One red there too, a theory's case by its arguments, is
    main's: it goes to the board as a red after the merge does (below, `Texts:PinRedOnMain`) and the pin does not carry it.
    One that run cannot judge (main or the suite does not build, the run breaks, the test is not there, no time is left), or does not try
    (the test did not end in the pin's run: hung again, it would spend the clock), is
    the pin's, and the verdict says what the check could not say. With every failed test main's the verdict is a whole
    green that names them — unless a suite did not run to its end (the run ended before it, it does not build, it died, the
    clock cut it): then it is a red with no failed test. A red main's own gate reported at that main still waits for main to move.
    A whole run's word over a green that ran less at the same head — a red by its
    tests or its build, or a run out of its clock, a saturated machine's included — is never dropped: with the PR open it takes that
    green's place (`harness:gate:lapsed:<sha>:<main>` beside it), and the pin is judged on it as below; with it merged, a red's browser tests go to the board as a red suite's do, one red-suite story per
    product (`Texts:PinRedAfter` says where it went red) quoting what each of its tests said, each test an
    open story already names left out (that product's red story, or a comment the board's search finds)
    and a test of no browser suite (its name does not open with a suite project's) left to main's gate, so a
    red by its clock alone files nothing; with it closed unmerged (superseded, or closed by a person), the log alone. A red over a whole
    green is dropped, as any second word at a head is.
    A whole run asks its PR's state every `PinWatch` (a minute), and once more before its verdict. With
    the PR closed unmerged it ends: its processes are killed, its suite build turn released, its outcome says
    so and nothing is commented, set or filed. A merged PR's run goes on whole, and a read that fails changes
    nothing.
    Its job lands a whole run's green with no read. A merge GitHub refuses because main moved during the call
    (405, "Base branch was modified") is sent again for the same head, three sends in all, seconds apart; refused each time,
    the outcome says so and the green stands, so the next pass its `Lands` allows merges it with no suite run. Any
    other refusal ends the job after one send. A red that failed tests of its own waits open: the tests go, once per head,
    to the one story built on the pin's branch (`Texts:BumpTestsRedTitle`, a p1 in Ready when none is
    being built; its builder's base is the newest open pin PR's head), which sorts each one — a test the
    release made stale is fixed there, test files only, and the pin is gated again; a rule the release
    breaks goes to the pinned repository as its own story, and the pin waits for a newer version, whose
    PR supersedes it. The PR carries `harness:pin:held:<sha>:<story>:<since>`, and one held past a day says
    so on the status page with the stories it waits on: that story, then the open ones it waits on. Any
    other red (a build's) is closed and sends what failed to the story that owns the adaptation — the open
    stories the released story (`{key}#{n}` in the PR's body) blocks, else the ones an earlier red pin went
    to (`Texts:BumpOwns` in a comment, still being built), else a new p1 in Ready (`Texts:BumpRedTitle`).
    One whose branch holds merged work is not closed on such a red: it waits open as on a red of its tests, what
    failed gone once per head to the story built on its branch (`Texts:BumpBuildRed`), so a newer version is
    offered over it, carrying the work, while nobody builds that story; the stories that own the adaptation are
    told as well, and none is filed for it, since a PR of theirs that moves the pin lands this one's work once it
    meets main.
    Main never takes a pin its gate found red.
    A pin main moved under meets main before its gate (`PinMeets`), so that what a story's PR merged into its
    branch does not go with it. One that conflicts with main in its pin's line alone — a PR that lands the pin
    with its adaptation moved it — takes main into its branch: the job merges main there in its slot, the pin's
    file as main has it with the pin at the PR's version, and pushes it, never forced, under the pin's lock
    (`Texts:PinMeets`). The next pass gates the new head whole; it bears no hold, so a red a story was settling
    is judged again there and goes to the same story. One main has caught up with is closed when it holds no
    merged work; with merged work it takes main in with main's own pin (`Texts:PinMeetsBehind`), or stands as
    it is where it already merges, and its gate lands that work alone. A conflict that is not the pin's line —
    another file's, or merged work in the pin's own — closes a PR that holds its pin commit alone; one that
    holds merged work stays open, the conflict goes once per head to the story built on its branch, whose PR
    merges main into it (`Texts:BumpClash`, `harness:pin:clash:<sha>:<story>` on the PR), and no job is planned
    for the pin until its head moves or it merges.
    A release of the pinned repository opens its pin's PR and closes an older open one in its favour
    (`Texts:PinSuperseded`) — unless that one is under a verdict (`PinOffers.Stands`): its gate is under way, its
    lock `pin-<pr>` held, since a whole run takes hours and would never reach its verdict under a repository that
    releases more often; its head stands green, and lands by itself; or its red tests went to a story, at this
    head or an earlier one, whose work is on the pin's branch. The release then opens nothing and its log says
    so. An older one that only waits for its window is superseded. Each pass offers what those releases did not
    (`PinOffers.Keep`, one machine at a time under the lock `pins`): the pinned repository's newest version (its
    newest tag named like the pin's `Ref`), past main's pin, when no pin PR is open, or each open one is held and
    nobody builds its story — the story is being built while a job holds it, it stands in In-Progress or Review
    with no `blocked`, `ruling` or `stalled` and no open blocker, or a PR is open onto the pin's branch; and, over
    any open one, the version that holds a lit andon's fix the open one lacks, its PR naming that story. A PR open
    onto the branch of a pin PR that is gone would land where nothing lands from: a pass moves it onto the newest
    open pin's (`PinOffers.Keep`), so the next round, review and gate of it are of that pin. What a
    story's PR merged into a pin's branch goes with the pin that supersedes it: an older PR that holds more than its
    own pin commit hands its branch on — the new one is cut at its head, the newest such one's when several are
    open, with the pin's commit on top, and its PR says where it starts (`Texts:PinCarries`) — while one that holds
    its pin commit alone is superseded from the default branch. An older pin whose merged work the new one does
    not carry, another's having been chosen or its branch having moved meanwhile, is not closed: it stays open and
    is told (`Texts:PinKept`); and where the pin cannot be read off the older branch's file, nothing is opened or
    closed. A pass offers a version once: one that ever had a
    PR, whatever became of it — landed, closed red on its build, closed by a person — is not offered again and
    the pin waits for the next release. The newest version is asked for once when the last pin PR is gone, on
    every pass while a held pin waits with nobody on its story, and never while that story is being built. A pin's `Lands` (a Start and an End, read like a worker's `Schedule`) is the window its PR is gated
    and lands in: every pin moves every project, so each landing lapses every green of the default
    repository. Outside it the PR waits, and with it the stories that wait for the pin; one whose released
    story is a lit andon's fix goes at once.
    A story's merged PRs are read off the repository's own list of merged PRs, whole once and then
    only what changed since (never the search index, whose budget every job on the token shares).
    The story's merge (`IRepository.MergeOf`) is the newest of them that went into the repository's default
    branch, and so is the landing built on it (`RepositorySet.LandingOf`, `StoryLanding`): to those a PR
    merged into any other (a release branch) put nothing there. The list read whole
    (`PrsOf(story, "merged")`) still counts every base.
    A PR no gate judges (an ungated repository's, or any where the settings name no Verify worker over PRs) whose red CI failed only
    tests or build errors that main's newest completed CI run failed too waits for main the same way,
    read again each pass; nothing re-runs it. The red-main story's own PR never waits so: its red is its round.
  - `ProtectedPaths` (default `.github/workflows/**`): a builder whose commits touch one is not pushed,
    since CI would run the changed workflow with the repository's secrets before review. A file counts when the voyage's
    commits touch it and it differs from the default branch since their merge base, as a PR's files do: one merged in
    from main as main holds it runs nothing main does not. Both ends are out of the seat's reach: the voyage's start is
    the commit resolved at checkout, main is read from the remote, never from a ref the seat can move. `AllowProtectedPaths`
    lifts it for the harness, the `allow-protected` label for one story. A refused story waits where it stands wearing `ruling` and
    `screened` and is not built again; its commits and its ending stay on the machine that built it (a ref and a folder under
    `harness-kept` in its git directory), never on the remote; when keeping fails, the comment (`Texts.ProtectedPathsLost`) says the work is lost, promises nothing, and the voyage ends failed. The refusal is no dead voyage. Adding `allow-protected` releases
    it: the planner lifts the `ruling` the screen set (one from any other question stays), and the next voyage on that machine
    pushes the kept work and opens or updates the PR with its builder's words, with no seat, while the story's remote branch is
    still at the head the work was built from (still absent for a new one) and no PR of the story merged since; otherwise it
    builds as any voyage. An analyst whose story's change must touch a protected path lists it in its `protected.txt` (its prompt's `__PROTECTED__` slot names the
    list): a Ready verdict then waits in Ready under the same hold before any voyage. Extend the list when a workflow runs
    scripts taken from the PR checkout; configuration appends to the default, it does not replace it.
  - Commits a cancelled job or a refused push would lose go to `rescue/<key>-<n>` (a numeric suffix if it exists), under the same
    protected-paths screen (a held rescue logs a warning naming the label that lifts it); the refs accumulate and a hand
    reconciles them. A refused push behind a parallel build — a PR of the story opened since the voyage claimed it, or the
    story's branch it found absent now on the remote, or the branch moved while the story's lock is no longer its
    machine's — is said as one, naming that PR, or the story's PR the other build pushed to, or the branch
    (`ParallelBuild`, `ParallelBuildKept`); a branch that moved under a lock still its machine's is a hand's, and keeps
    `PushRefused`. A refusal is the remote's own word on the ref (a lease that did not hold, a protected branch, a hook),
    read from the output of a git run under the C locale, so it reads as one whatever the machine's language.
    A push that did not reach the remote (a name that did not resolve, a lost connection, a time-out, a 5xx, a credential
    not taken) is none: it is sent again a few times, a short wait apart, and if it still does not go through the job ends
    on the provider, as a call GitHub did not answer does, with no voyage counted (`PushNotDelivered`). Nothing holds
    those commits: they stay on the machine's local branch until its next voyage of the story starts from the remote's.
    The second such push in a row on a story, with no branch of it moved between them, is the story's: it ends as a
    refused push does, rescue and all, a dead voyage (`PushNotDeliveredTwice`, `PushNotDeliveredTwiceKept`).
    The push names the remote by its address (`IRepository.CloneUrl`), never by `origin`: the clone's config, which
    resolves that name, is the seats' to write.
  - `Guards` (a repository's `Build`; none by default): the test projects the harness itself runs on a builder's
    commits before it pushes them — tests that read the tree and need nothing running, which a builder that skipped
    them would otherwise meet as a red gate a round later. They run when a seat ended offering its commits as a PR (a
    `pr.md` and no ending read before it, with commits to push that the protected-paths screen lets through), in the
    seat's checkout as it left it (what it left uncommitted is judged too, though the push carries the commits alone:
    a red's order names those files, `HarnessTexts.GuardsUncommitted`, and a green's log line says they were there),
    its environment and its account, with the repository's `Configuration` and
    `RestoreArgs` (`IBuilder.Guards`), under a build turn of the job's own, as a build its seat starts takes one
    (a builder run as a step of a release, which holds the turn through its steps, runs them under that one), and
    within `GuardMinutes`, which is also the most they wait for that turn, and never past the voyage's own time; their
    output is in the job's log. Green:
    the push goes up, and the log alone says they ran. A run that names no failed test (out of its time, no turn, a
    restore or a build that broke, a test host that died) judges nothing: the push goes up, the log says why, and the
    gate stays the judge, so the guards are never a way for a round to fail. A failed test is read off the test
    step's own output, never off the restore's or the build's. A run cut by its time that had named failed tests is
    red by them, as a gate's is, unless the machine was saturated (`Pressure`), which judges nothing. A red whose every failed test main's
    gate found red at the commit of the base branch the voyage's branch stands on is main's, as a PR's gate reads it
    (`red only where main is red`): the push goes up and no seat is sent back; the red-main story's own red is its
    work, and so is one whose main no gate is known to have found red, or whose reds could not be read. Any other
    red, with failed tests named: the push
    waits, and the same seat is sent back in the same voyage with what failed (`HarnessTexts.GuardsRed`, the names and
    what each said as a red verdict carries them, a name cut as a line of what it said is): its session goes on
    where the driver keeps one
    (`AgentResult.Session`, which Claude Code resumes by its id), else it is seated again in the same checkout on the
    same dossier with the order after its prompt. A session that could not be resumed (the run ended in an error
    before any turn, or its process ended with no result) is said in the log, and the seat is seated again that
    same way, once, with no return counted for it. The order leaves a red the seat judges is not the story's to its
    `pr.md`, left in place, never to another ending. Either way the voyage's time and turns keep counting, the story and
    the PR hear nothing of it, no voyage is counted, and the seat's first ending stays where it left it, so a return
    that dies delivers what that ending offered. A seat is sent back `DevJob.GuardReturns` times at most: guards
    still red after the last, a return that committed nothing, and a red the voyage has no time or turns left to
    answer deliver the push as it is, the log saying the guards were still red; a seat that ended with none left, or
    that the usage wall or its agent's API ended, is not judged at all. A return the usage wall ended delivers the
    ending left before it, and the job's outcome still carries the wall, so no agent starts into it.
    A return that ends on anything but a PR's words (a hand-off, a
    wall, a question) ends the job as that ending does, with no further run. A stop of the job while the guards wait
    for their turn or run cuts no seat: the voyage had ended, and what its seat left is delivered as with no guards,
    in the time a stopped job has to end (`DevJob.StopGrace`); a stop that cuts a seat sent back is a cut voyage's,
    rescue and all, and a job that lost its lock delivers nothing. The guards are the branch's code run as
    the seat's account, so the clones are rewritten after them as after a seat's run, before the push; the filter
    the harness writes for them (`guards.slnf`, beside the solution) replaces whatever stands at its path, and a link
    there is refused: that run judges nothing.
  - A seat's `close-pr.md` closes only a PR of its own story, and an analyst's `labels.txt` sets only the
    board's `area:` and driver labels, `no-walk`, `walk-on-test` where a product's releases have rings, and the labels under a prefix `AnalysisLabelPrefixes` names (none by
    default; `size:` where a deployment sizes its stories), each only when the board knows it and never a lock, a hold
    or `p1` (`Labels.SeatForbidden`); `labels-known.txt` lists what that story's may
    set. A product's red routed by its labels to another repository than its worker's own is refused (`RedRouted`): that fix is a part
    the verdict `elsewhere` files there. A `ready`'s `labels.txt` is the story's whole routing: a routing
    label (a repository's `Label`) the story wears and the file does not carry comes off, so `RepositorySet.RoutedBy`
    stops sending its voyages there; a `labels.txt` with no label the board knows removes nothing.
  - A `ready`'s `tests.txt` names the tests the story's change must run, a line each: a test project's folder
    from the repository's root and, after a space, a class of it; a bare folder is the whole project (`StoryTests`).
    The harness takes each one the analyst's checkout holds — the folder with a project file in it and, where a
    class is named, a source file under it that declares the class — and says the list on the analysis's comment
    (`harness:tests:<project>[ <class>]|…`) for a gate of the story's PR; the lines it does not take, those that
    do not read among them, are named in the same comment (`TestsRefused`), each quoted without its backticks; a
    line that then holds an edge of an HTML comment (`<!--`, `-->`) is counted and never quoted (`TestsUnquoted`), so
    no line of a seat lays a marker in the harness's own comment. The checkout is the default
    repository's: a story built in another one (`RepositorySet.RoutedBy`, by the labels the ready leaves on it) has no
    tree here to be checked against, and every line of its list that reads is taken as written. The newest list stands: an analysis with no
    `tests.txt` says none and leaves the earlier one, and one whose file is empty or wholly refused says an empty list.
  - An analysis (`ready`, `ruling`, `elsewhere`) says what must be merged before its story is built in `waits.txt`, a story
    of this board a line, `#123`: each is linked as a blocker, and a line that names none is said in a `ready`'s comment
    (`WaitsRefused`). Its words link nothing. Where they name a wait (`Waits — #N`, `blocked by #N`, `waits on #N`,
    `depends on #N`) and there is no file, a `ready` or an `elsewhere` is refused and sent again (`WaitsUnfiled`); an empty file says the story waits
    for nothing. So is one whose file names a story that itself waits for this one (`ReleaseIssues.WaitsFor`): by a
    blocker the board links, by an epic's part, or by a version that is built only once an earlier one has cut its
    branch. The refusal says the way, `#7 → #9 → #4` (`WaitsRing`); a `ruling`, which may be the question of which of the
    two changes its milestone, links the others and leaves that one out. A release's `blockers.txt` is judged the same way
    (`ReleaseBlockersRing`).
  - A `ready` may ask for a story of its own for the root cause of the failure it shaped: its `root/` holds a
    `title.txt` (one line), a `body.md` and, where it has them, a `labels.txt`. The harness files it as it files a
    part — beside the story, with the labels an analyst may set and `p1`, in Analyze unless its body names a
    blocker —, closes its body with a line naming the failure (`RootOf`) and says which story it opened on the
    failure's thread (`RootOpened`, `harness:root:<n>`). One story opens its root once: a thread that carries that
    marker, written by the harness or one of the fleet, opens no second, and a `root/` with no title of one line or
    no body is ignored; the job's log says either. The root is beside the ready: one the provider
    refuses before any story is created is said in the job's log and the ready stands, a later analysis opening it;
    one created and then cut short holds the failure for a hand as a part cut short does (`SplitHalfMade`), with the
    marker on the thread all the same, so the root that exists is the only one; and a marker the provider refuses is said
    in the job's log, the ready standing.
  - An analysis lays `family.md` in the seat's out folder, beside `original.md` and `thread.md`, when the board hangs
    the story under another: the parent with its stage, then the other stories under the same parent, each with its
    stage and whether it is open (a story with sub-issues of its own is an epic, which no analysis takes).
    Their titles follow, a line each under its reference, fenced as untrusted text (`Untrusted.Fence`): a title is the
    board's text, whoever wrote it, and none reads as an instruction to the seat or breaks its line. The board answers
    both (`IBoard.Parent`, `IBoard.SubIssues`; on GitHub the issue's `parent`, a 404 meaning none, and its
    `sub_issues`, one of another repository left out as no story of this board). A story with no parent is laid none.
  - An analyst ends a story whose work the default branch already holds with `VERDICT: done`. When no PR of
    the story did that work (another story's merge fixed it), its `fix.txt` names the commits that did, one sha
    per line: the harness checks the default branch holds each and writes them on the story, and from there they
    stand for the story's merge wherever one is read — a release red's fix is carried to the release branch and
    cut, the story ships with the release that holds them. A release red with no merge of its own must name at
    least one; a `done` that names none there, or a commit the default branch does not hold, counts as an
    analysis with no verdict.
  - An analyst ends a story that is several which must land apart (a change in one repository and its use in
    another) with `VERDICT: split`: its `comment.md` says why, and `parts/<n>/` (numbered from 1, between
    `StoryParts.Fewest` and `StoryParts.Most`) each hold a `title.txt`, a `body.md` and, where the part has them, `labels.txt`,
    `comment.md` (its refinery comment), `protected.txt`, `tests.txt` and `waits.txt`. A part is blocked by what its `waits.txt` names and by
    the `Blocked by __PART_<n>__` of its body, and one whose words name another wait with no file refuses the verdict. A part names an earlier one as `__PART_<n>__`, which
    becomes that story's reference: the seat never knows a number the board has not given. The harness files the
    parts in order as sub-issues of the story, with its area and priority: a part that waits on another story goes to Backlog
    wearing `blocked` and is analyzed once its blocker has landed, one with its refinery comment goes to Ready (under the
    protected-paths hold, if it lists one), any other to Analyze. A part with its refinery comment and a `tests.txt` has its list
    said on its own story, read and refused as a `ready`'s (taken as written when the part's labels route it to another
    repository), in a comment of the harness's (`PartTests`); any other part's list is its own analysis's to write. The story itself takes the `Split` event (Backlog by
    default) and is never analyzed or built again: it is an epic. A release red and a `stalled` story are never split,
    and a split the harness cannot file whole (a part missing its title or body, one naming itself or a later part)
    counts as an analysis with no verdict. One the board cut short after its first part waits `stalled` and
    `ruling` for a hand, since a second analysis would file the first parts twice.
  - An analyst whose story needs work in another repository first ends it with `VERDICT: elsewhere`. Its
    `repositories.txt` names each repository a label routes to (`Repositories[].Label`, a line `label name`);
    only the analyst, reading the code, knows a part belongs there. `body.md` is the story's own half, its
    `labels.txt` the story's, `comment.md` says why, and `parts/<n>/` (from 1, as a split's) are the other
    repositories' halves, each wearing exactly one of those labels in its `labels.txt` — any other is no
    verdict. A part's `tests.txt` is taken as written, as that of any part built in another repository. The parts are filed beside the story, not under it, with its priority and not its areas, each
    where a split's part goes; the story drops every routing label (its half is the default repository's),
    waits `blocked` on the parts and takes the `Elsewhere` event (Backlog by default), so the keeper that
    lifts `blocked` (`unblock-backlog` in NSail's configuration) sends it back to Analyze once they land —
    a pinned repository's once a release holds the merge (`WrittenBlockers.Landed`) — and it is analyzed
    against that tree. A part is never filed twice: the comment that names the parts carries them
    (`harness:elsewhere-parts:<n,…>`; one said before it, every reference it makes), and an `elsewhere`
    while any part the story sent has not landed is refused (`ElsewhereTwice`) and counts as a death — a part
    whose read the provider failed ends the job on the provider, filing nothing;
    once every one has landed, the next `elsewhere` files the new parts the same way. Never on a release
    red; a `stalled` story's analysis may end it, and the `Elsewhere` event takes `stalled` off.
  - An analyst whose `telemetry` story is causeless (a one-off error that did not recur since) ends it with
    `VERDICT: closed`: its `comment.md` says what it read — the error's occurrences and that nothing recurred since —
    and the story is closed as completed (the `Closed` event), never as not planned, so the watch files it again if
    the error returns. On a story without `telemetry` the verdict is refused (`ClosedNotTelemetry`) and counts as an
    analysis with no verdict.
  - An analyst whose story cannot be proven by a walk, and that nothing it could add to the story would make
    walkable, ends it with `VERDICT: unwalkable` and says in `comment.md` what is missing: the story takes
    `unwalkable` where it stands (the `Unwalkable` event) and waits for a hand, as a walk that found the same
    does. Never on a release red.
  - A verdict the harness refuses (`TriageRefused`, `ElsewhereTwice`, `RedRulingRefused`, `ClosedNotTelemetry`,
    `DoneNamesNoFix`, `DoneFixNotThere`) is an analysis with no verdict: one comment says why, what follows
    (`AnalysisRefused`, or `AnalysisRefusedTwice`) and carries `harness:analysis-died`, so the second in a row, refused
    or silent, takes `stalled` and `ruling`.
  - What counts "since a hand last lifted a hold" (the daily cap, dead voyages, dead analyses, broken jobs, review
    findings, QA's bugs and doubts, a stall's mark) reads it off the board's label events (`IBoard.LabelEvents`, `Lifts`).
    The harness's login lifts `stalled`, `ruling` and `unwalkable` for people too (an answer in Ops, `allow-protected`,
    a seat on the crew's account), so it says its own lifts: the comment a job's ending already writes carries
    `harness:lifting:<label>`, or, where none does, one of its own (`HarnessTexts.Lifting`) before the removal. The
    announcement takes the label's next event when that is a removal by the harness's or a fleet login within
    `Lifts.Window`; any other lift, one with nothing said included, is a hand's. One that took nothing off is withdrawn
    (`harness:lift-withdrawn:<label>`, `LiftWithdrawn`). A comment that says only that (`harness:lift-only`) is no word
    between two breaks or deaths, nor is the one a voyage leaves only to say it ended (`harness:sailed-only`). A custom `IBoard` answers `LabelEvents` with who made each change.
  - An analyst of a `stalled` story unsticks it by verbs the harness runs (`Jobs/Verbs.cs`), with `VERDICT: acted`
    and, one per line under it, verbs of a closed list: `regate` (the red at the head of the story's open PR, in any
    repository the harness gates (`RepositorySet.Gates`), is taken back, `harness:gate:lapsed:<sha>` with a pending status, and the story goes to Review to be gated again),
    `rerun gate|review|dev|qa` (the story's job of that kind, a gate or review on that PR, started on the passes after the analysis lets go of the
    story, for at most `HarnessLoop.AskedFor`), `unlock <lock>` (a named lock of this machine no job of it holds; another
    machine's is its own sweep's, and a ring's record is let go only while no product has a `Ring`) and `cut <product>` (that product's cut, on this machine's Release worker of it);
    `comment.md` says what it read. A line off the list is left out, said in the log; an `acted` with none of the list,
    on a story not stalled, or with every verb refused counts as an analysis with no verdict. Each verb run is said on
    the story with `harness:verb:<verb>:<cause>`, the cause being the newest wake since anyone last lifted a hold, the harness included
    (`harness:wake:<cause>`, also in the seat's `cause.txt`), else `stalled`; a refused one is said with no marker, so it
    counts for nothing. A cause takes a verb once in `Verb.Window` (a week): asked again, the harness runs none of the
    verdict's verbs and files a story about itself in Analyze, born with `HarnessLabels` (`area:stack` in NSail's configuration),
    naming both asks (`harness:verb-filed:<verb>:<cause>`, once in the window); the story waits `blocked` on it (the
    `Repeated` event) and the analysis ends `Acted` otherwise, which lifts `stalled`. Anything else the line needs —
    code, infrastructure, a provider's write — is a story or a PR through the gate, never the seat's.
  - An analyst whose story needs what only a hand can do (a label the seat never sets; an
    act outside the harness's verbs) ends it with `VERDICT: hand`: its `comment.md` is posted as written, its first
    line the hand's act, with `harness:hand-held`; the story takes `stalled` where it stands (the `Held` event,
    which moves nothing by default) and neither `ruling` nor `hand`, and no analysis takes it — nor a voyage,
    which `stalled` holds — until a hand lifts `stalled`: a hold said before the label was last put on, or before
    a hand last lifted a hold, holds nothing. The plan starts nothing for it and its notes say so, once; nor does it
    plan an analysis of a story that wears `ruling`, `blocked`, `hand` or `unwalkable`, whatever the worker's
    `Filter` leaves in. The job checks both again as it starts. Open to a release red; a `hand` with no comment counts as a death.
    A builder holds a story the same way with a `hand.md`, or a `wall.md` that names no story, and the gate with a PR's
    red past the one that stalled it (both below): their `Held` moves it to Analyze.
  - A stall round's `ready` carries the stall it read (`harness:stall-read:<epoch>:<landed blockers>`). A later
    stall whose `ready` finds nothing moved since that one — no commit on a branch of the story
    (`JobContext.PushTimes`, read in the repository the story is routed to), no blocker of it landed that had not — is not sent to Ready: the analyst's comment
    goes up, the harness says so (`StallStill`) and holds it as `hand` does. The mark is spent once a hand
    lifts a hold; the lift of `stalled` that the `Ready` event makes, announced as the harness's own, spends nothing. The stall of a job that broke twice (`harness:broke-stalled`) is the machine's: its `ready` goes to
    Ready and carries no mark; quota and the agent's API put no `stalled` on.
  - `Workers` (by name, ordered by `Priority`): everything the harness takes.
    Each has a `Type` (Analyze, Develop, Review, Verify, Test, Release, Watch, Standup, Packages, UpdateBoard) whose defaults
    (`Workers/WorkerTypes.cs`: filter, events, what each event does on the board, minutes) it changes only
    where it says: `Filter` (status, labels `x`/`!x`/`a|b`, PR and its checks, sub-issues,
    blockers, title, an epic started or with every child closed), `When` (schedule, CPU, memory, quota, reachable endpoints, named
    `Conditions`), `Max`, `Seat` (from `Seats`), a prompt layered after the seat's, `Command`,
    `Minutes`, `DailyCap`, `Setup`, `Variables` (a Release also its `Product`, `Workflow`, `Paths` and `PublishMinutes`, and a
    `When.Schedule` with no End: its day's cut fires there — or none, where `Board:ReleaseLabel` is set and it cuts only what a release issue asks —, and a `Rehearse` schedule read the same way: its rehearsals fire there (below, the rehearsal); one with a suite and no `Workflow` is a check, which cuts nothing and needs no `Paths`, and a Release that `Needs` a check's `Product` cuts only where that check stands green; a red's carry asks no check, since its branch was opened where the check stood green; a check that names `Publish` (`Branch` and `Path`, both required, and only on a check: the start refuses one beside a `Workflow`, `Image` or `Packages`) puts what its command left under `Path` on `Branch` of the repository it checks (its `Repository`) once its suite is green, as that branch's one commit, forced over the last), and `On` — per event, a list of actions (`MoveTo`, `AddLabel`,
    `RemoveLabel`, `Comment` — `{report}` quotes what the job wrote —, `Close`) that replaces the type's; a
    comment signs as the worker's `Seat`. A story worker's job moves the board only through its
    events, at its end or while it runs (a Develop's `Started` to In-Progress, `Opened`, `Pushed` and `Answered` to Review — in progress with its PR open, which the code reads as In-Progress (`Stages.Building`) —, `Unfinished`, `Stalled`, `Landed`; a
    Review's `MergeRefused`, `Stalled`): an event whose actions name no `MoveTo` leaves the story where
    it stands, so a hand moves it (`"On": { "Ready": [] }`). An ending that moved nothing where its type
    would have leaves the story settled for that worker: not taken again until somebody touches it
    after (a comment, a label, a move — a minute past the ending, the board's clock against the
    machine's), kept across restarts in `state.json`; a board that does not say when a story was
    touched never holds one settled. A Review with `Merge: false` merges nothing: a clean read marks
    the head `harness/review` success (a check a branch rule can require), its word on the PR is
    `approved` — the `Checks` state no reviewer and no round takes — and it ends `Approved`, unless its gate's red stalled the story during
    the read, a stall no approval lifts; the story's move once a hand merges is a keeper's (`Pr: none`, `PrMerged: true`). A Release also walks each release of its product once
    published — oldest first, back to the last one walked (a version closed, or the walk's word on the release issue that published it), so a line's patch and a later version published before either walk are both walked, and a walk that died is taken up again before the release after it; what stands under a walked release is never gone back for, and of a product with no release found walked only the newest is; a walk started three times with none finished is given up until the harness restarts, said in the plan, and the walk of the release after it ends that walk too — the word on its release issue, else its version closed —, so none stays unwalked under a walked one: every story its commits name ships in its version (a milestone titled as its tag; where an issue may be a release the stamp spares every plan — *The stamp*, below), every Merged story
    whose PRs the tag holds (or, with no PR of its own, the commits its analysis named) moves to Released — a story fixed on a
    line's branch is two PRs, the one into the line and its carry to main (`{prefix}/{key}-{n}-carry`), and a tag that holds
    either holds it: the line's fix holds the first, a later version the carry, and the story keeps its fix's milestone
    whichever is walked first (*The stamp*, below); one still owing its carry when its fix is walked stays where it is, and moves once the carry lands (*A fix's stories*) — but for another
    product's red-suite story, which ships with its own product's cut, and for this product's, which moves when the tag holds
    its newest fix (`StoryLanding`): the one story carries every red of its product while open — and
    the closed version says it was walked (for a release issue's cut, the walk's word on the issue). A Merged story it would take with no merged PR it can link (no `{key}#N:`
    title, no branch with a repository's `BranchPrefix`) and no named commits is said in the walk's log, and once on its
    thread (`HarnessTexts.Unlinked`, `harness:unlinked`): what links a PR, and that a hand can move it. An open PR
    of the crew that names no story and is no pin's is in the plan's notes with its age
    and what would link it (`HarnessTexts.Links`), and told so once in its life by whichever harness of the fleet
    gets there first (`HarnessTexts.UnlinkedPr`, `harness:unlinked-pr`, under a named lock); a Debug machine
    only lists it. An open PR whose story stands in a column no gate or review takes, is closed or off the
    board, or wears a hold a person owns, is a note too, unless another note already names the story. A tag never
    published is no release, so a cut that died never reads as the last one. A Release that names its `Image` cuts by itself
    where the machine's `Registry` (`Host`, `User`, `TokenFile`: a file holding the token that may push) is set and the file
    is there and not empty; anywhere else its `Workflow` is pressed as with no `Image`, and the job's log says why. The
    `Image` is the `Project` to publish (the host project, `{Product}` its name), the `Dockerfile` whose build context is
    that published output, the image's `Name` without its tag (`{product}` the lowercase product; the tag is the version),
    `Args` (build args; a value may hold `{version}` and `{project}`, the project file's name), `Secrets` (BuildKit secrets
    by id, each a variable reference, `${config:KEY}` for a setting of the host's own configuration among them, read when the image is built and given to that process alone) and `Also` (further
    images of the same version, each with its `Dockerfile`, `Name`, `Args` and `Secrets`, built from the checkout at the
    cut's sha). Such a cut goes in one order: the version (`Jobs/ReleaseVersion.cs` — 0.1.0 first; then a minor when a
    `feat` is among the commits that reach the product's `Paths` since its newest tag, else a patch; a number a tag or a
    version of the board already claims is walked past), the suite with that version in its build (`Version` and
    `InformationalVersion` in its environment), the project published once at it (`publish/{product}` under the work root,
    under a build turn, as `RunCodeAs` when it is set), each image built and then pushed (docker runs as the harness
    user, never as `RunCodeAs`), the annotated tag `{product}/v{version}` at the cut's sha, the
    release's page. The first step that fails fails the cut and nothing after it runs — no tag whose image did not push — and
    so does a secret that resolves to nothing. A tag already on the cut's sha stands; on another commit it fails the cut.
    The token is read at the login, which takes it on its standard input: it is no lane's variable and no argument, and
    the login is kept in a docker configuration of the cut's own, removed when the cut ends — so the builds read the
    machine's own docker configuration, and the login and the pushes reach the daemon at its default address. A red fix
    on its release branch is cut the same way at the branch's tip; the last green of a red suite is always the
    workflow's (its build is not on the machine); a check takes no `Image`. A Release that names its `Packages` in
    place of an `Image` cuts by itself on any machine that holds the registry's token (one without leaves the round to another) and presses nothing, on `main`'s head with no release branch: its
    `Suite` (never a `Command`) builds and tests at the version — always a patch past its newest tag, whatever the
    commits, so the line its pins read stays `0.1.N` — `Pack` is packed from that build (`dotnet pack
    --no-build`), each `Npm` workspace folder is set to the version (a dependency one already declares on another moves
    with it) and built and packed on the `node_modules` the suite installed (so the repository's `Build` names an `Npm`), the `.nupkg` files are pushed to `Feed` (its service index read once; a refusal or a failed request is the cut's red) over the NuGet protocol from the harness's
    process with the registry's token in a request header, and the sha is tagged and the release's page published
    with every package (the symbol packages too) attached — a draft until the last file is on it, so a failed upload
    publishes no page short of files and the next cut moves past its tag — so a later push to a public shelf ships the files the suite tested. Its red fails the
    cut and ships nothing. Its `Repository` names the repository it cuts when that is not the default one, and
    `TagPrefix` the tags' prefix (by default `{product}/`; empty tags the version alone). A cut of another repository
    whose `Pin` has a `Branch` opens the PR that moves the default repository's pin to its tag (`HarnessTexts.PinPr`,
    with `PinStory` naming the `{key}#{n}` of the released commit's subject, the story `PinBumps` reads),
    once, and closes an older open one in its favour (`PinSuperseded`) unless that one is under a verdict (`PinOffers.Stands`); it lights no andon. A Test walks one story with its seat in a fresh browser
    (its `Mcp` servers; `Tools` adds what the walker may call): the harness lays down the story, its
    PRs, and which build each of `Products` runs — the build its tenant serves, the tag `Live.Tag` plus the value
    of its `Live.Header` on `Live.Url` (the tenant's own address when it names none) — or the commit itself when the
    value carries one (`1.0.0+<sha>`), and no build for a local one (`dev`) — asked after the walker's own sign-in when `Live.SignIn` names one (`Url`, and a
    JSON `Body` whose `{user}` and `{password}` are the product's `UserVariable` and `PasswordVariable`), since a
    tenant tells its build only to a signed-in caller. A product names a `Live.Header`, or declares `Live.TagOnly: true`
    because its tenant cannot say its build: it is then taken at the newest `Live.Tag`, which is the newest cut and
    not what it serves, so a walk can reach it before its deploy, and every walk's log says
    `{product} read at newest tag (no header)`; the start refuses a product that does neither, or both, naming it,
    rather than guess its build. A product may declare how its releases are walked before that tenant takes them
    (`Ring`; with none, they are walked there): `Mode: Own`, on a ring of the release's own — a clone of the test
    environment, at `Ring.Url` where a hand keeps one address for every release of the product —, or `Mode: None`, on the
    tenant itself. A `Ring` needs `Board:ReleaseLabel` and, unless it names a `Url`, an Ops to ask (`Harness:Ops:Rings`, below);
    `Mode: Own` names a `Url` or the `Domain` its rings answer under (`shop.example.com` for `https://r7.shop.example.com`),
    since the walker's user and password go to no other address: over `https`, at the `Url`'s host or under the `Domain`, on https' own port unless
    that one names another (`shop.example.com:8443`), and with no character outside ASCII,
    checked when a ring is said up and again before a walk; `Mode: None` needs an absolute `Tenant` and names no `Url`: the start refuses the product, naming it. A build runs the story when its history holds the story's merge on main, or a
    `cherry picked from commit <that merge>` (a cut from a release branch, which carries the fix as a pick), or the
    story's newest merge into a line's branch (`release/{product}/{X.Y}`: a patch holds that merge, and never its carry to main;
    a story worked again merges there again, and a build, a cut or a line's tip that holds only its earlier merge does not hold its work;
    nor does one that holds its merge into a line where the story was worked again on main since — a merge there that is no carry). A tenant
    that names a header and says no build (a failed sign-in, no answer) is not live, and says why. Whether a story
    is live is read by the pass, not by a job (`LiveBuilds`): a pass that plans walks reads each tenant once, side
    by side, on a machine whose Test worker may run (the sign-in's variables are resolved there at most hourly), and
    plans a walk only for a story every product it names runs; one waiting for a build starts no job, takes no lock
    and says nothing, and is planned the pass its tenant takes the build, with no clock. The plan's notes say it
    in one line per product — how many stories wait, the tenant, the build it runs (or why it says none), and the
    newest among the first release of the product that holds each of them, or that no release holds them yet (a
    pinned merge waiting for its pin) — and past `AwaitedBuild.Late` since the oldest of those releases was published,
    since when, which the status page shows among what waits for a person; the harness updates no tenant. A walker
    that found the tenant it was sent to behind (the thread's, not the board's) is not seated again on that story
    until one of the builds changes. A walk whose worker names a `Command` is not read for: its command says by its
    verdict whether the story is live, and a `not-live` is tried again after `QaJob.DoubtRecheck`, as is a walk whose
    job found behind a tenant the pass had read live, unless a later pass reads that tenant on a build that lacks
    the story and holds the walk itself. A walk a hand sends goes round the plan, so the job checks its tenants again
    before a walker sits down. A walk attaches
    the walk's shots to the board (on GitHub, the attachments a pasted file becomes). A walk that could
    not be made for a reason outside the story (a doubt: the tenant is down, the tools failed) puts its
    report on the story, moves nothing and is tried once more after `QaJob.DoubtRecheck`; a second doubt
    since a hand last lifted a hold puts `stalled` on the story where it stands, since a wall that did
    not go away by itself is a hand's to read and another walk would only spend a walker on it. A doubt
    that waits on something with its own horizon (a provider's review, a notice's hour) says it on the
    line right under its verdict — `Until: 2026-12-07T02:19:00Z — <what it waits for>`, an ISO 8601
    instant with its offset — and holds the story until then, no further than `DoubtHoldHours` (default
    30, which a one-day review said a while after it was sent fits); its comment says until when
    (`HarnessTexts.DoubtHold`). An `Until:` line missing or unreadable, or a horizon already past, is a
    plain doubt. A doubt with a horizon is not the second over plain ones; once its hold passed, any doubt after it is, since a
    wait that outlived its horizon is a wall. A doubt holds its story on every harness that shares the
    board, one that never walked it or restarted since included: the newest doubt since a hand lifted
    a hold is read off the story's comments before a walk (its hold, or `QaJob.DoubtRecheck` from when
    it was said). A walk leaves one of three clocks: walked, wait for the next cut; in doubt, tried again
    and when; not live, tried again and when. An ending that walked nothing (the story left the walks before its
    walk started, the quota wall) leaves none, and the story is walked at its next turn. All three are read back from the machine's own job record
    when the harness starts (`QaJob.Remembered`), so a restart walks nothing twice, and they hold the walk
    alone, never the story's other work. The doubt's and the not-live's go once the board shows the story
    out of the walks: another column, or a hold that is no job's lock (a hand's, lifted to have it
    walked). A story missing from a pass's plan lifts neither; the not-live's goes too once a pass holds
    every walk planned of the story on a build its tenant said, as above. The walked clock of a story that wore
    `unwalkable` goes with the label: back among the walks without it, the story is walked again before the next
    cut, by the machine that walked it too (one that was down when the label went waits for the cut).
    A story wearing `no-walk` (the analyst's word that nothing of it shows on a screen; a hand takes
    it off to have it walked) closes as `n/a` with no walker and no browser: its gate and tests are its proof.
    The walker writes `VERDICT: ok|n/a|bug|unwalkable|not-live|doubt` and its report: the verdict is
    the event, and the board is the harness's. The verdict line is the first that is not blank, and the verdict its
    first word after `VERDICT:`, whatever its case and the punctuation around it (`VERDICT: OK`, `VERDICT: ok — it
    printed`); what follows the word on the line opens the report, and any other word is no verdict.
    A story of a release that has a ring is walked there (`ReleaseRing`): the open release issue of its milestone, or of
    the nearest epic's above it, names the ring's address and the build it was given (`<!-- harness:ring {url} {tag} -->`,
    the newest this harness's own login wrote: `MarkerAuthors` does not count for this one, and each login of a fleet says its own), that build is the
    newest of what the issue asks for, its product's `Ring` is `Own`, and the story is walked for that product: it wears its
    label or, wearing no product's or several, is in its release. A story that wears no product's label, or several, is walked for the
    product of the version that places it alone, with a `Ring` or without: its release issue's, else the one its milestone names. One
    no version places is walked for every product it names, or for the `Default` one. The
    product is then read and walked at that address — `Tenant`, `Live.Url` and `Live.SignIn.Url` move to it, each with its
    path — with the same sign-in, in the pass and in the job alike, and a `Live.TagOnly` one is taken at the build the
    issue names; every other product the story names, and every other story, is walked on the test tenant. A story
    wearing `walk-on-test` (the analyst's word that a clone cannot prove it: what comes in by a message, what a schedule
    runs) is walked on the test tenant whatever its release names, and so waits there for a build that holds it. An `unwalkable` is a story that cannot be walked as it
    stands (it needs an account, an environment, a person, a payment nobody provided): it stays
    Released wearing `unwalkable` with the report, a hold every worker leaves alone, and it is walked again once a
    hand takes the label off. It is not `ruling`: that is a question for whoever rules, and a story that cannot be
    walked asks nobody one — a hand provides what is missing, proves it by hand or closes it. The QA column is what is being walked: a story enters it when its walk
    starts (after the check that every product it names runs it) and leaves it by its verdict; a walk that gave none (a
    doubt, an unwalkable, a dead walker, a tenant the walker found behind, the quota wall) puts it back in Released, where what waits its
    turn or its cut stands. A story a dead harness left in QA is walked again. A Watch reads its `Source` (a log source by name) every `Every` minutes, from where it
    last read (`Lookback` hours the first time) up to `IngestLag` minutes (default five) short of now, for a
    line the source ingests late. A pass reads at most 5000 lines, oldest first, and the next takes up after the
    last one read. A Watch groups the error lines by service, logger, message
    template and exception type, and files a story per new group in Analyze (`telemetry`, the service's
    area — a product of that name, or its `Areas` entry — and `bug` when a cell outside `NotProd` logged
    it), at most `MaxStories` a pass; an open one gets the count, once a day, with the newest stack
    when its body does not show that one (a stack opens with the cause chain,
    `exception.inner.stacktrace`, ahead of the outer frames, so a cut keeps the cause); one closed
    and logged again after is filed anew naming it (it broke twice); one closed as not planned mutes
    its error. A Standup mails its `To` once per firing of its `When` schedule, by whichever harness
    takes it first (the lock `standup-{name}`, then the mark `harness/standup/{name}` on main's head), as text and
    as HTML, each story linked to the board, its times in the schedule's `TimeZone`. Where `Board:ReleaseLabel`
    is set the mail is the milestones', as the loop's last plan read them, and counts no story: the story most
    versions under way wait for, themselves or through what blocks theirs; the release andon while it is lit;
    each version under way, the first due on top, with its date, the share of its stories landed as a bar
    (`MilestoneProgress`, the share new work is ordered by) marked at the share of its time gone, the three
    stories that weigh most of those still to land (`p1`, then the ones others wait for), what holds its release beyond them — its own hold and who can lift
    it, a wait none of those names, the plan's other notes about it — and where that release stands once that is
    more than waiting for them: ready, ready behind the release that cuts, still to arm in Backlog or Analyze,
    on its way out while its cut runs, `cedió el turno` where it gave the fleet's turn up, or where its build is
    where its product has a `Ring`; an open release issue that is no version's (a preview, or one whose milestone
    reads as none) in a line of its own; the versions already published that still hold open stories; what comes after, by its date alone: a version nothing of which is built or landed yet that is
    behind an earlier one of its product or has no release issue, and a milestone whose title is no version;
    what waits for a person in a milestone with a date, by who can free it (whoever it is assigned to, named by `People`, login to
    name, or nobody); and what was published since its last mail. Its `Seat`, when it has one, gives those stories
    their short names: its prompt's `__STORIES__` is a line each, number and title, and its answer a JSON object of number to name;
    a story it leaves unnamed, or every one when it fails, goes by its title. With no `ReleaseLabel` the mail is, in the order it is read: the board (each open
    column's stories and those closed since its last mail, then each hold's: `ruling`, `blocked`, `stalled`,
    `hand`, `unwalkable`) and the release andon; who owes what, the held stories grouped by who can free them
    (the people they are assigned to; the crew for one that waits only on open blockers; nobody); each product's newest
    release, said as out since the last mail or not, and held by its andon where one holds it; the stories each
    release since carried, as its notes name them (a change line opening `* key#N:`); Ready with `p1` first.
    It sends through `Mail` (`Host`, `Port`, `From`, a sign-in as
    `User`/`Password`, each also as a `...File`, and a `Logo`, a PNG the HTML shows inside the mail); a host that registers its own `IMailSender`
    before the harness's services keeps it. A Packages worker prunes the default repository owner's container
    packages (on GitHub, ghcr.io; never its NuGet or npm ones) once per firing of its `When` schedule, which it
    needs, by whichever harness takes it first (the lock `packages-{name}`, then the mark `harness/packages/{name}`
    on main's head, set whatever the run found: what failed waits for the next firing, and a run with a package
    that failed, or with no token to prune with, ends failed). Per package
    (`Pruning/PackagePrune.cs`): one with no tagged version is not touched; the `Keep` (default 5) newest tagged
    versions stay, as many of the newest that wear only a pre-release's tags (`1.4.0-rc.1`) beside them, and every version wearing a tag `Pinned` lists for that package (package name to tags,
    `"ops": ["0.36.0"]`); each kept tagged version keeps the untagged versions created in the 15 minutes before it,
    its own instant included, since a multi-arch list points at untagged platform manifests and deleting them breaks
    its pulls; every untagged version newer than the newest tagged one stays, a push in flight; the rest is deleted.
    A package whose versions were not read whole (a page that failed) loses nothing. `DryRun` (default `true`)
    deletes nothing and says what it would. Each version kept and deleted goes to the job's log; the log store
    gets one line per run with its counts (packages, versions kept, deleted or that would be, packages failed).
    Its token is `Harness:Packages` (`Token` or `TokenFile`, a token that may read and delete the organization's
    packages, apart from the harness's own); without one the run warns, prunes nothing and ends failed. A
    seat's `PromptFile` beside the harness's configuration (`prompts/`) is the harness's, for every
    repository; any other is the repository's. A pass: the UpdateBoard keepers, every story worker over
    the `bug` stories (broken where a customer runs: before a release too, and past the WIP limit), the
    workers on their own, then every story worker over the p1 stories and a red main's
    (the red first, and past the WIP limit too), then over the rest; at the limit (`WipLimit`, none
    unless a machine sets one: it counts the whole board, not that machine's stories), its note names
    the first story it holds; one job per story per pass. Over the rest, a worker that starts stories
    and the analyst take first those of the milestone furthest behind: the share of its time gone, from the
    day it was opened to the end of the day it is due, over the share of its stories landed, merged or
    closed — so ten stories weigh as two do — and, between two as far behind, the one with more stories left
    a day (the due day is the board's; the hour is read in the zone of the Standup's schedule, else of the
    first worker by name that has one, else UTC). A milestone counts while it is open and reads as a version not yet published, with the
    stories it places — an epic's own stories, never the epic, a release issue or a suite's red. One
    past its date goes before every other, the furthest past first; one with no date after the dated
    ones; and a story no such milestone places after them all, the one of an epic nearly done too.
    Inside one milestone, and among the stories of none, the builder takes the epic closest to done
    first, then the lowest number, and the analyst the lowest number. With two such milestones or more
    the plan's notes say the order in one line (`milestones, the furthest behind first: shop/v1.3 (50% of
    its time, 0 of 3 landed), clinic/v2.0 (87% of its time, 4 of 5 landed)`). Before that order a new story in an area (an `area:`
    label) nobody builds goes first, whatever its milestone, and a story the pass takes makes its areas
    built for the ones after it; with none left in a free area the next in order is taken, so no
    machine waits for an area. A product's own label (`Harness:Products`, `Labels`) is no area: most
    of its milestone's stories wear it. A keeper's (`On.Executed`) `MoveTo` is written
    only while the story's column is still the one the pass read: one a hand set since stays, the pass
    logs the dropped move, and the story gets no other chore that pass. A keeper whose filter asks for
    no open PR (`Pr: none`) reads an absence, so it takes a story In-Progress or in Review only when no job on any
    harness of the fleet holds the story's lock and nothing touched it (a comment, a label, a column
    move) for `OrphanGraceMinutes` (default 10, as long as a lock with no job behind it waits): a
    job's ending takes its label off before its PR opens. Right before its move is written, the open
    PRs are read again in every repository; one of the story drops the move and its comment, and the
    pass logs the PR it found. A lock label with no job behind it past `PlannerOptions.StaleLock` comes off
    and the pass logs it, read again right before: one another machine already took off is neither removed nor logged.
    A story In-Progress or in Review whose open PR stands red or in conflict, with no hold, no lock and no job on any
    harness, that no configured worker takes and nothing touched past `PlannerOptions.StaleLock`, waits for nobody:
    every pass's plan notes name it and its PR as stuck (`Plan.Stuck`), and the log says it once per story and head;
    a live harness then labels it `stalled` for the analyst, said on the story with its wake (`HarnessTexts.StuckWakes`,
    `harness:wake:stuck`), so the analyst's verbs are counted by it. The wake is said before the label and not twice
    since the story's last lift, a hand's or the harness's own; one the board refuses is tried again on a later pass.
    One a worker whose `When` does not hold this pass would take waits for it, and is not stuck. A machine that runs
    none of the round workers the configuration names says no story stuck: the PR waits for a machine that runs one,
    which judges it (`PlannerOptions.RoundsElsewhere`). A head red only where
    main's own CI is red, and a red main's story whose merged fix waits for main's gate, keep their own notes instead.
    A round of a PR starts only while the PR's head is still the one the pass planned it on, read once the
    story's lock is taken: one that moved since waits for the gate on the new head, its lock released,
    nothing said on the story, and the pass logs it.
    Every other keeper moves on the pass that sees its story. A story worker's `On.Starting` `MoveTo` goes with its job and
    is written as planned. A failed pass logs the call it was making, the provider's status and the
    rate limit it had left (numbers and an enum, so they reach the log store; the provider's body stays in the
    console line), counts `harness.passes{outcome=failed}` with that `status`, and the story filed for
    it names all three. A GraphQL read answered 2xx that failed adds, outside the message template so the
    watch's grouping does not move, `GraphQlFailure` (`NotAnAnswer` or `Errors`) and, for `Errors`, the first
    error's `GraphQlErrorType` (GitHub's `type`; `None` when it sent none, `Unknown` for one the harness does
    not list) and `GraphQlMessage` (`Timeout` for a message GitHub sends when it cut the query on time,
    else `Unrecognized`): enums, as none of GitHub's text reaches the store. A GitHub call refused for
    its rate limit (a 403 or 429 naming `Retry-After`, or `x-ratelimit-reset` with no calls left) waits
    that out once, when it is at most a minute away, and is sent again; the limit is shared by every job and lane on the token, so a second refusal, one that names
    no wait or a farther one, throws. A 429, or a 403 whose body names GitHub's secondary rate limit, that names no
    wait is thrown at once as a limit with none named. A call answered 401, a write or a mutation too, is sent once more after a
    second: GitHub answers "Bad credentials", now and then, to the token it serves the calls around it with,
    and refuses an unauthenticated request before acting on it. That resend, and every call after it, carries the token read again
    from the setting it came from, so a rotated `GitHub:TokenFile` needs no restart for the harness's own calls; git and the lanes
    keep the start's token until one. A second 401 throws, its message naming
    where the token was resolved from (`GitHub:Token`, `GitHub:TokenFile` and its path, `GH_TOKEN`, the `gh`
    login), never the token. A read that gets a 5xx is sent again up to twice, and so is a GraphQL
    query answered 2xx with a body that is not a GraphQL answer (empty, not a JSON object, or `errors` that
    are not a list of objects with a `message`) or with `errors` whose first message is one of GitHub's for a
    query it cut on time (its 502 in a 200), or a read whose connection is lost before its answer
    arrives whole; one still failing throws with its status, any other `errors` answer throws at once: a first
    `type` of `RATE_LIMITED` as a limit (the reset's wait with no calls left, else none named), `INTERNAL`,
    `SERVICE_UNAVAILABLE` or `TIMEOUT` as the provider's own failure (`ProviderException.Unavailable`), as a 5xx. A read
    nothing answers within the client's timeout is sent once more, at once, as each send costs the whole
    timeout. A connection attempt that does not open within the handler's connect timeout (`GitHubClient.Handler`,
    well inside the client's) fails its call as such a timeout and is abandoned, so the resend opens a
    connection of its own instead of queueing behind the stalled one (`GitHubConnectTests`). A write or a mutation is never sent again on any of those. Any other refusal throws at once (a merge refused because its base moved says so, `ProviderException.BaseMoved`, and a pin's job alone sends it again). An upload is a write like any other, held whole in memory so the resend after a limit or a refused credential carries the same file, and it goes through a client of its own whose timeout is a file's, not a call's (`GitHubClient.UploadTimeout`). A limit, on a pass or at a job's end, holds every pass after it for the wait it asked,
    at least `MinLimitBackoff` and up to `MaxLimitBackoff`, and a wake (a job's end, the API) does not end the
    hold; outside one, a wake runs the next pass at once. Every GitHub REST read is sent with the ETag of its last answer: one that has not
    moved comes back 304, which GitHub does not count against the token's rate limit, so a pass over an
    unchanged board bills no REST call (`PassBudgetTests`). A full page kept with no next link is read again
    without its ETag, as items appended behind it leave its answer unchanged. A call nothing answers
    within the client's timeout, or for which no connection opens, on its last send (a read's second) throws `ProviderTimeoutException`, a `ProviderException` with no status,
    never a cancellation: only the caller's own token is a stop. A call whose connection is lost on its
    last attempt (a write's only one, an upload's) throws `ProviderTransportException`, likewise with no
    status. The OpenObserve source's search keeps both, after sending the search once more: a watch whose log
    store does not answer, or cuts it off, twice, ends on the provider, as a GitHub call does. A pass that fails with no status, on either or in its own planning, logs `pass failed —
    nothing started` with the phase it failed in as `ProviderCall`, the field a failure with a status
    carries, and the story filed for it names that phase; it says the provider did not answer only for
    those two. A provider failure without a limit in a pass's lock sweep, of the stories' locks or the
    cuts', does not stop the pass: a lock whose read or release is answered a 5xx, or nothing in time, or
    whose connection is lost, stays where it is for the next pass's sweep, and the pass plans and starts on,
    logging a Warning that names the lock (`#{Story}` or the cut's) and the status it was answered, or that
    the provider did not answer, never the body. A listing of the locks reads each one's holder, so a
    failed listing, or a failed read of any holder in it, skips that whole sweep for the pass with the same
    Warning naming the sweep instead of a lock. Unlike the chores and the start, which drop what failed with a
    Warning whatever the cause, a limit in the sweep still fails the pass, under `Locks`. A job that ends on
    the provider's limit (a `ProviderException` with its `RetryAfter`, one that named none held for
    `MinLimitBackoff`), on a 5xx or its like in a 2xx (`Unavailable`), or on a timed-out or lost call is not a break: nothing
    is said on its story and nothing counts toward `stalled`; its lock label and lock come off and a Dev
    with no PR goes back to Ready, as a break's do. A limit holds the item for the same wait as the
    passes; a 5xx, a timeout or a lost connection backs the item off as a break. Its run's result is `provider` (`/jobs`,
    the pill, `harness.jobs{outcome=provider}`), its outcome `rate limited — <call>, retry in <wait>`,
    `provider failed — <status> <call>`, `provider failed — timed out <call>` or
    `provider failed — connection lost <call>`. A bare 403 or a 404 is
    an answer, and breaks. A break logs `{Item} failed`; one a provider answered carries beside the template,
    as a failed pass's record does, `ProviderStatus`, `RateLimitRemaining` and a failed 2xx's `GraphQlFailure`,
    `GraphQlErrorType` and `GraphQlMessage`, never the provider's text. A review or an analysis whose seat left no verdict, or a builder's round whose seat left
    no ending file, because its agent's API
    failed it (a 5xx) or never answered it (the stream's result ended on `api_error` with no status, or, for a builder's
    or an analyst's seat, the agent's process ended by itself with no result line and a failing exit: killed or crashed) ends on the
    provider too (`AgentApiException`, outcome `provider failed — the agent's API answered <status>`,
    `did not answer` or `gave no result`): it is the one provider end said on its story (`HarnessTexts.ReviewProviderEnded`,
    `AnalysisProviderEnded`, `VoyageProviderEnded`, `WalkProviderEnded`), with no death marker, so the review does not stall, the analysis is no death
    toward `stalled` and `ruling`, the round is no dead voyage, and the walk is no walk with no verdict. A builder's and an analyst's say it, as an undelivered
    push is said, with what ended it (`harness:provider-ended:push`, `seat` for a process that left no result, `api`),
    and the story's next job that ends on the provider reads the harness's newest comment there, on whichever machine
    it runs (`JobContext.ProviderEnded`): the API's failure is said once, whichever seat met it and however it read, until a seat of the story gets past the API and that
    comment is marked (`harness:provider-back`, `IBoard.Amend`), and a second
    `push` or `seat` in a row, with no branch of the story moved since the first, is not the provider's but the
    story's, a dead voyage or an analysis's death counted as any other and said with what failed both times
    (`SeatSilentTwice`). Any other word of the harness on the story between them (a seat's, a voyage's end) starts over, but for an ending that is not the story's
    (`harness:uncounted`): that one is no word between two deaths of the analysis or two breaks either (`Markers.InARow`). A reviewer's or a walker's
    process that ended with no result line has no such bound, so it is a read with no verdict, stalled as any other (`ReviewNoVerdict`), or a walk with none. A seat that used all its turns says so
    where its ending is said on the story (`HarnessTexts.TurnsSpent`, `TurnsSpentFirst`). What the round committed goes up first,
    through the protected-path screen, as every round's does. A seat that dies with its result written, its API answering, counts as any death, and so does one the job's time-out killed: a request the API refuses (a 400, a 413, a 422) is an answer, the seat's own from the first one. A job the host's stop cancels, or a hand's stop of it (`POST runs/{id}/stop`), is not a break either: its result is `stopped`
    (`harness.jobs{outcome=stopped}`), nothing is counted against its story, and the story goes back as a
    break's does. The host's stop and a lost lock say nothing on it; a hand's stop puts `hand` on the story before
    its lock is released and says who, when and why once (`HarnessTexts.HandStopped`), so no harness takes it
    again until a hand lifts the label. Nor is a job whose workspace this machine cannot prepare (`Workspace.Prepare`: the
    shared clone's branch sweep or `worktree add`, the slot's checkout, reset or clean, and the reset of
    a job's dossier, out folder or run folder, `reset <folder>`; a `Harness:Prepare` command, which runs without `GH_TOKEN`, as `RunCodeAs`, and for a story's branch from main's copy of its script when `Run` is a relative `.sh`/`.ps1` (any other program runs as it is, and reads the branch), that exits
    non-zero or times out, `prepare <command>`, before any seat or plugin install; the mirror's
    clone, config and fetch pause the harness instead, below), as the fault is the machine's and breaks every story its worker takes: nothing is said on
    any story or PR, the story goes back as a break's does, and that worker starts no job on this
    machine for the break's back-off, whatever the story; other workers, and the worker on other
    machines, go on. The machine's log says it once at error level, naming the worker, the machine and
    the step. Its result is `machine` (`harness.jobs{outcome=machine}`), its outcome `machine fault —
    <step>`, and it adds nothing to the crew's job stats. A fetch a job runs inside its own work (the
    tag fetches of a QA walk, a ship or a release) ends the job on the machine too, as a git command that failed (below). Those fetches write the tag store every
    slot shares, as the mirror's fetch does when it follows a new tag, so each waits for the mirror's
    turn (`Workspace.Fetch`): two writers of one tag race for its lock, and git fails the one that finds
    it taken. Repairing the clone is a hand's work
    on the machine. Nor is a job whose disk refused a read or a write, or whose git command failed (`JobEnding.MachineFailed`): nothing is
    said on the story or its PR, nothing counts toward `stalled`, and its item is tried again after the break's back-off. The
    machine's log says it at error level with what failed; its result is `machine`, its outcome `machine fault — <what failed>`. A
    file or folder that is not there says nothing of the disk: at a gate it is the PR's red, elsewhere a break. Nor is a gate that runs out its clock while the machine is
    saturated (`GateJob.MachineSaturated`), however many at the head: its PR already carries the saturated comment, so nothing
    more is said on the PR or the story, nothing counts toward `stalled`, the story goes back as a
    break's does, and the head is gated again after the break's back-off. The machine's log says it
    once at error level, naming the machine, the PR and the reading. Its result is `machine`, its
    outcome `machine saturated — <reading>`, and it adds nothing to the crew's job stats. A story gets the board's link and `blocked`
    for the blockers its analysis files (`waits.txt`, above), never for the ones its words name
    (`Board/WrittenBlockers.cs`), so a link a hand takes off stays off. A story no analysis shaped has no file: the
    blockers its body names in words (`blocked by #N`, `waits on #N`, a `Waits:` line) are linked before its first
    voyage, as the ones a builder's `wall.md` or `handoff.md` names are; a `Waits` line that answers
    `nothing`, `none`, `nada`, `ninguna` or `ninguno` names no blocker, whatever else it mentions, and
    a line that waits on or for something names only what its clause names. A
    blocker merged in a pinned repository holds until the pin holds its merge. A
    machine's Local changes or disables (`Enabled: false`) one by name.
    A worker's `DailyCap` is how many jobs that ran an agent one story takes from this machine in a
    day, counted by kind of work since a hand last lifted a hold (`Lifts.LastLift`; `HarnessLoop.Capped`):
    the next is not started, and the story takes `ruling` and one comment (Texts `DailyCap`). A story
    sent back that many times is not converging, and each lap costs an agent; a job that ended before
    its seat (a quiet ask, a tenant not live, a seat that could not be equipped) counts for nothing, and neither does one
    the provider, the quota wall, the host's stop, a lost lock, the harness's pause or the machine ended (`JobRecord.Result`):
    none of those is the story's try. A red's story and a job sent by hand
    are never capped. The builder and the analyst read that count in their dossier (`StoryCounts`), against
    the cap where it applies and alone where it does not.
    A worker's `Setup` is a command run once at start, before the first pass, in the work root: what
    its jobs need on the machine and no checkout carries (a Test's browser, which the machine's own
    cache cleaning may collect). Workers naming the same command share one run. One that fails or
    outlasts `HarnessLoop.SetupTimeout` logs an error and its workers are planned as workers whose
    `When` does not hold, until the next start; every other worker goes on. One the host's stop ends
    (its signal reaches the command too, which may die of it first: exit 143) is cancelled, not failed.
    A reading not taken yet (no CPU samples, no quota read since its reset) stops no worker.
  - `Seats` (signature, model, `Prompt` or `PromptFile`; a reviewer's prompt names the branch its PR merges into by its
    `__BASE__` slot, which its checkout holds as `origin/__BASE__`; from its third read of a PR on, its `NarrowPrompt` or
    `NarrowPromptFile` goes where the prompt has a `__NARROW__` slot, empty on the reads before, or after a prompt
    that has none) and `Conditions` (named Whens: a crew's
    `db-up` the test database answering, `quota-5h`/`quota-week` the agent's quota walls).
  - `Variables` for every lane, and a worker's own: literal, or `${vars:NAME}`, `${env:NAME}`, `${file:PATH}`.
  - What a process the harness starts sees: the machine's own names (PATH, home, temp, locale, the docker daemon a rootless install names in `DOCKER_HOST`; `Shell.Inherited`) plus
    the lane's `Variables` (a proxy or CA name — `HTTPS_PROXY`, `SSL_CERT_FILE` — is declared there too) and the node
    Playwright drives through (`PLAYWRIGHT_NODEJS_PATH`, under the browser check below) — never the harness's credentials. Off Windows the program is found on the harness's PATH, never in its process's current directory (a directory removed under a running service fails every start .NET would make by a bare name); a name on no PATH entry is left bare and fails to start like any missing program. A Gate (PR or main) or Release step, which runs a PR's or a branch's
    code, gets `GH_TOKEN` only where its `Variables` list it; any other lane step keeps it. With `RunCodeAs` set (a Linux
    account), that step — its `Command` or the builder's own `dotnet` — starts as the account through `sudo -n -H -u`,
    so the code reads neither the harness user's files nor the harness process's environment; it needs what `RunAs` below
    needs (the same sudoers shape, `setsid`, `pkill`, and write access to the slots, `gate/` and a publishing cut's `publish/` under the work root).
    Unset, the step runs as the harness user. Windows ignores it. `RunCodeAs` and `Claude:RunAs` name the same account,
    or neither names one: the seats and these steps build in the same slots, and a build sets the time of a file only if it
    owns it (MSBuild's `Touch`, error MSB3374), which no ACL grants, so two accounts there fail the start. What the account
    wrote in a slot (`.voyage`, a job's out folder, a walk's run folder, a suite's `bin` and `obj`) the harness removes
    through the account (`Shell.Remove`): a temp folder it made for itself is 0700 and lists for nobody else, and an
    entry it left read-only is made writable to its owner and removed. `.voyage`, which git ignores, goes whenever
    a slot is prepared (`Workspace.PrepareAt`): no job, of whatever kind, starts on the last seat's dossier and ending. A seat gets no token. The
    harness's own git authenticates through `Shell.GitEnvironment`, not the process environment. It reads no global git
    configuration and no global attributes file (a seat sharing the harness user writes both) and removes the shared
    repository's `info/attributes` before it checks a slot out: a `safe.directory` the host needs goes in the system
    configuration (`git config --system`).
  - How a story is named (`{key}#{n}`, `{prefix}/{key}-{n}`) and the words the harness posts (`HarnessTexts`).
  - A provider's own settings sit in its section (`GitHub`, `Claude`: the seats' plugins live there, and
    `SettingsFile`, the Claude Code settings every seat runs with, whatever the repository, beside the repository's own
    `.claude/settings.json` for the builder alone (every other seat runs `--setting-sources user`: a branch's hooks and allow list
    never undo a reader's or a walker's limits): the harness marks the seat's workspace trusted in the seat's config (`configRoot/<slot>/.claude.json`, and a worker's
    `Command` in its own, `configRoot/qa-<slot>`),
    and the seat's access (`--tools`, `--disallowedTools`) stays the ceiling whatever a repository allows; `RunAs`, a Linux
    account the seats run as through `sudo -n -H -u`, so a seat reads none of the harness user's `~/.ssh`, secrets file or docker
    group. The account owns none of them and each side must write what the other creates, which the Stack does not chmod:
    default ACLs on the work root (slots and the bare `repo.git`) and `configRoot` for both users (`setfacl -d -m u:<account>:rwx`
    and `u:<harness user>:rwx`), or a shared group with setgid folders and umask 002 for both (`umask=0002` in the sudoers rule).
    The harness user's sudoers rule for it carries the `SETENV` tag, `Defaults!<each command> !secure_path` (the seat keeps the
    machine's PATH), and allows `setsid` and `pkill` (a timeout kills the seat's session through sudo),
    and `Claude:Command` is best given as an absolute path. `RunAs` covers the agent's runs, plugin installs and the
    slots' browser check (`setsid -w dotnet exec …`, under the same rule), not a
    worker's own `Command` or `Setup` (a step that runs a PR's code has `RunCodeAs`, above): those run as the harness user, so what a `Setup` installs for a seat
    goes where both accounts read it. Windows ignores `RunAs`. A seat's run loads only the built-in tools its access and
    its worker's `Tools` name (`ClaudeAgent.Loaded`): every other one is context paid on each turn and never called.
    An MCP server's tools come with the server.)
- **A PR's selected run** (`GateJob.Owed`, `GateJob.SelectedVerdict`, `ReviewJob.Selecting`). A story's PR with
  a selected run to make (`GateMinutes`, above) says its green once the build and unit tests are, naming what the
  run will run and owing its word (`harness:gate:selected:owed:<sha>:<until>`), and lets its story's lock go so the
  review reads beside the run, in the same job, slot and build. The run's own verdict comes after
  (`Selected run (harness)`): each piece it ran and its minutes, and each left to the cut, why, and the minutes its record gives it (none where no record times it) — past the budget,
  the whole solution affected, no record, past the clock, this machine cannot run it (and what it lacks). A gate with nothing selected says so and adds
  no minute; one red at its build or unit tests selected nothing yet and says nothing of it.
- **A clean read lands only once that run is green**, read off the thread when the read ends: one that ends after the
  run took the green back lands nothing. While the run goes on the head is approved and waits; one that said nothing
  by its clock lost its job, so the review takes the green back, says so on the story, and the head is gated again.
  A landing with no read (a red release's obvious fix, the harness's own revert) waits for the run the same way.
  A red in it takes the green back (`harness:gate:lapsed`) and is the head's red, its failed tests and their messages
  its round's work order, whatever the read said; one all main's own waits for main to move, and one out of its clock
  ends as a gate's does, the machine's or out of time: the green is taken back with what it says, and the head is gated again.
- **Capacity is per resource, per machine**: agents, builds, browsers (`Agents`, `Builds`,
  `Browsers`). The plan is walked in order and every item whose resources are free is taken; a
  worker's `Max` caps its own jobs at once, its `DailyCap` one story's in a day.
  The building stories are bounded by the build turns besides: past `StoriesPerTurn` (default 2) of them for each turn the
  machine grants now, no new story starts from the queue, a `bug` one included, and reviews, analyses and walks go on
  (`Capacity.Pick`). Every developer job running counts, the builder a release's job seats on its red too. A round
  over an open PR, the andon's story, a red's fix (one that wears `bug` too) and the carry of a fix its line already
  holds start past it (`WorkItem.PastLimit`), and so does a story a hand starts. When it holds a story back the plan's
  notes give the building stories, the most the turns serve and the first story that waits (`HarnessLoop.Unserved`). Past the agent's quota wall (a refused run) only the agents stop. A seat that left its ending before it met the wall (an analyst's verdict, a builder's ending file) ends its job as that ending, with every act and its event; the wall is the outcome only of a run that left none, and nothing of that run is applied.
  A suite (a release's: a cut, or a red the job takes to its cut; or a pin's gate running every browser suite)
  holds its build turn alone against the gates
  (`BuildTurn`), whatever the repository's `Build` names: its browser timing bounds assume a machine
  no full build is starving, and a gate's clock starts at its turn. No
  gate is granted while a suite holds or awaits a turn, a suite waits only for the turns gates
  already hold, and a lane's turn is never held back for either. So a machine whose suite
  runs (a cut with a `Suite`, a `Command` or the `Integration` check, or a pin's gate with no verdict
  at its head, `WorkItem.Suites`) starts no other gate, a PR's or
  main's: one started there would wait the whole suite out holding its story's lock and a slot. The
  gate stays in the plan for a machine with no suite running, and the plan's notes say why
  (`HarnessLoop.HeldBySuite`). A cut that only presses its workflow holds nothing back, and one with no `Suite`
  and no `Command` takes no browser, as the `Integration` check takes none (`WorkerOptions.Browserless`). A pin's gate
  that runs the suites takes a browser as a cut does, so one machine runs no cut's suite beside it;
  of the suites one pass takes, a cut's starts before a pin gate's, else the first pin gate, and the
  one that starts holds the gates beside it (`HarnessLoop.StartEach`), so two pins' gates never hold
  each other. One refused at its start (its lock held elsewhere, no free slot, a daily cap, a failed
  start) holds nothing: the pass's gates start, the next pin's gate among them.
  A freed turn goes to the most urgent waiter (the planner's rank, then arrival), except that one in line
  longer than `BuildLeases.Aged` goes before every waiter that has not, oldest first, so a lane of the
  lowest rank is not starved by a line of gates. A holder's age runs from its first unanswered ask, so a
  `dotnet` its seat's shell cut and asked again keeps it; a grant or the job's end clears it, and so does a sweep once
  the holder neither waits nor holds. That a holder's last request was never granted is kept apart, past that sweep, until a grant
  or the job's end (`BuildLeases.UnansweredSince`): its voyage's ending reads it. Aging
  reorders who is next, never what the suite's rule lets be granted beside what.
  A release's job keeps one turn (`BuildTurn.Release`), from its first build until it publishes or ends, green or
  red: between its suites, through a red's steps (whose builds ask for none of their own) and while its image is
  built and pushed. It goes before every waiter, an aged one too, so it waits once, for builds that already run; the
  lanes go on with the machine's other turns, and with one turn alone they wait for the release. A rehearsal ships
  nothing and stands in line by its rank.
  A build turn whose holder died returns to the line once older than the longest step the machine's
  enabled workers run (a main gate counts twice its minutes) plus ten, and a pin's gate's turn the
  browser suites' time later still (the time its clock adds, `GateJob.SuitesTime`), which a restart's
  drain counts too. A lane's turn sooner: the
  shim names its process when it asks, and on Linux a turn whose process is gone (a build its seat's
  tool killed outright, which no trap outlives) goes back to the line at the next pass.
  A lane waits for a build turn at every `dotnet` that compiles (`build`, `test`, `publish`,
  `restore`, `pack`, `msbuild`, `ef`, `run`, `watch`): the `dotnet` shim first on its PATH asks for
  it at its round's rank (`HARNESS_RANK`, `Planner.Ranks`, every one a rank `POST leases` accepts), so the build turns alone bound the builds on a machine. A `run` or a `watch` builds under the turn and
  gives it back before its app starts; a `dotnet` that compiles nothing goes straight through, and
  one started under a held turn (an E2E fixture publishing its host) rides it. A turn not granted in
  `HARNESS_QUEUE_FIRST` seconds (default 5) is said on stderr as queued, not hung, with how many wait for a turn
  (from the open jobs read), and again every `HARNESS_QUEUE_EVERY` (default 180); a turn granted at once prints nothing. `BuildNodes` (default
  4) is how wide each build runs, and how many test hosts its tests start at once.
  The turns are `Builds`, no more than the machine's memory holds: `/proc/meminfo`'s `MemTotal` less
  `Pressure:MemoryFloorMb` (default 4096), over `Pressure:NodeMb` (default 3072, what one node takes at
  its peak) times `BuildNodes`, never under one; the plan's notes say so when memory holds fewer
  (`memory holds 1 of 3 build turns here`). A machine with less than its configured builds' worth of
  memory runs fewer of them instead of swapping. Where not even one build at `BuildNodes` fits, the one
  turn's build is narrower: as many nodes as the memory beyond the floor holds at `Pressure:NodeMb` each,
  never under one, and its test hosts the same (at the defaults, 1 node with 7944 MB, 2 with 10240, 4 with
  16384). The notes say it too (`memory holds 1 of 4 build nodes here`). It holds for every build, the harness's own and
  a lane's, except a lane's command that names its own width. A machine that reports no memory (Windows) builds at
  `BuildNodes`. While `MemAvailable` is under the floor no turn is
  granted beyond those held.
  Beside it, `affected` tells a lane what its work affects, as the gate reckons it: everything since
  the checkout's merge-base with the default branch, uncommitted work included. It asks the
  harness (`POST affected`, the lease token), which finds the checkout from the holder alone: the
  slot of the running job `HARNESS_HOLDER` names, in the repository the checkout's remote names, and
  never a path the caller sends. The answer is solution filters written into that slot
  (`affected.slnf`, `affected-tests.slnf`, `affected-integration.slnf`, and `affected-suites.txt` beside them, hidden from commits by the
  clone's exclude list). Line 1 is the path to build, the solution itself when nothing narrower can
  be proven; line 2 the path to test as the gate does, without the integration projects; line 3,
  when any is affected, the integration test projects, which the builder runs before it pushes
  (the gate runs them only under `GateIntegration`; the integration suite runs them all after); line 4, when the repository sets
  `GateMinutes` and a suite's record selects a class for the work, `affected-suites.txt`: a line per browser suite the gate's
  selected run would run classes of — the suite's project, relative to the checkout, a tab, and the test filter the gate would
  pass for them, the classes that fit the budget by each suite's newest record, the cut's reds left out. It runs nothing, asks no
  machine whether it can run a browser, knows no gate's clock and reads no story's listed tests. A line before the last one
  printed is empty when it has nothing, so a caller that reads three lines reads the same three. With nothing a project builds changed, it prints nothing and exits zero. A
  repository whose `Build` is unset has no answer.
  While the kernel reports the machine saturated (`/proc/pressure` over the last minute: memory
  `full` at or over `Pressure:MemoryFull`, default 10, or CPU `some` at or over `Pressure:CpuSome`,
  default 80), or with `MemAvailable` under `Pressure:MemoryFloorMb`, no new job of any kind starts, the jobs running go on, and the plan's notes give the
  reading (`machine saturated (memory full avg60 23.4 ≥ 10) — no new job starts`). A machine with no
  `/proc/pressure` (Windows, a kernel without PSI) holds nothing. `/status` carries the reading
  (`Readings.Pressure`, the memory with it).
  A slot whose browser does not launch gets no build round (`Lanes/BrowserCheck.cs`). At start, with a
  Develop worker enabled, the harness launches Playwright's Chromium in each slot as a seat's suite would:
  as `Claude:RunAs`, with a builder seat's environment, through the newest `Microsoft.Playwright.dll` a
  suite left in the slot's `bin` (its own CLI, headless, a blank page). A slot where none is built and no launch has
  failed is `unchecked` and holds nothing. A failed launch has the same library's CLI bring the Chromium
  revision it wants (`install chromium`, as the seat, which downloads nothing when the seat's cache holds it,
  with its own time limit for a download: `BrowserCheck.InstallTimeout`, where a launch has `BrowserCheck.Timeout`)
  and launches once more, as a suite does on its first run: a Playwright bump leaves every seat's cache a
  revision behind, and a held slot never runs that suite. A launch that still fails, or an install that
  fails (its last lines after the launch's), marks the slot `failed` with its last lines, logged once as an error.
  The start's launch that the host's stop ends, as it ends a `Setup`, is cancelled and marks nothing. A Develop
  item whose free slots are all failed does not start: it is dropped before its
  `Starting` chores, so its story stays where it stood, unclaimed, with no comment and no voyage counted,
  and the plan's notes name the slots. A failed slot an item would take is checked again first (once a
  pass, in `Live` only: `Debug` holds by the last check and launches nothing after the start's), so a slot
  a hand fixed takes the next round with no restart. Other work still runs there. A check that could not
  launch (the seat's environment failed, `dotnet` did not start) is `unchecked` with its reason, logged once
  as a warning, and proves nothing: a failed slot stays failed until a launch passes, even when its `bin`
  is gone (the browser lives in the seat's home). The seat's environment is built once. Every lane's
  Playwright, the check's and a suite's alike, drives through the machine's own node, the first on the
  lane's PATH (`PLAYWRIGHT_NODEJS_PATH`, `Lanes/PlaywrightNode.cs`), rather than the one the library bundles:
  that one needs `libatomic.so.1`, which a minimal Linux image lacks, so it fails every slot of such a box
  while Chromium itself starts. One the lane's `Variables` name stays; one older than
  `PlaywrightNode.Oldest` is not lent, nor is any when the PATH has none; each such decline is logged once as
  a warning with its reason, so a box left on the bundled node reads apart from one where the lent node fails.
  A node's version is read once and kept; a read that fails or times out is read again by the next lane, and
  by the check's next launch, which is lent the node again while its kept environment has none. The
  check installs no system library (a missing `libnss3.so`): that needs root, and a hand fixes the box. `/status` carries each slot's check
  (`Browsers`: `slot-4: failed — TargetClosedException: Process exited`). When every slot the check
  knows is `failed`, it is read as the check's own failure or a box with no working browser: the log
  says so once, after the start's checks or a pass, and again once a slot passes. `/status` carries
  that one line (`BrowsersFailing`: `browser check fails on every slot (1–5): exit 1: …`), and the
  status page shows it in place of one badge per slot. The hold on each slot stays. The capture
  the check hands Playwright is a `.png` in the temp folder, removed after: Playwright takes the
  image type from the extension.
- **The release andon** (`Planning/ReleaseAndon.cs`). A product's failed cut leaves its one open red
  story (`Regression red on main ({product})`, Texts `SuiteRedTitle`), born with `RedLabels` and the
  `area:` label of the `Products` entry of that name, which a later red adds when it lacks it, so QA
  reads the red's product from it (a check no product names wears none). The story is written before the
  red verdict on the commit: a job that dies between the two leaves a head with no verdict, whose suite the
  next job runs and reports again, never a red mark no story answers for. It is born in Analyze, and
  a later red sends a landed one back there: the analyst sorts each failed test (`Jobs/RedTriage.cs`)
  in its `triage.txt`, one line per test — `<test> obvious <the quoted sentence of the change that
  states the new value>` (the test is stale), `<test> complex <the culprit's sha>` (the test holds a
  rule the change never dropped) or `<test> none` (no culprit named). A `ready` with a triage that
  names a test the red did not fail, leaves one out, or names a culprit that is no commit of
  main, or that moves a pin (`CulpritMovesPin`: a pin is never put back), is refused and counted as a death (`TriageRefused`); one with no
  `triage.txt` sorts nothing. The sort goes on the analysis's comment as
  `<!-- harness:triage <test>=obvious:<sentence>|<test>=complex:<sha>|<test>=none -->`, culprits
  written whole and each sentence URI-escaped.
  The red is obvious when every test is, complex when any is. An obvious red's PR
  lands on its proof's green with no read when its diff touches only test projects (paths under
  `test/` or `tests/`, or inside a folder ending `.Tests` or `.E2E`), the merge naming each quoted
  sentence (`ObviousMerged`), and its cold read is filed after it as a story in Ready
  (`ObviousReviewTitle`), whose finding reopens the red; one whose diff touches anything else is no
  obvious fix, said once on the red story (`ObviousRefused`), and is read as any other. A sort older
  than the red's newest failed tests sorts nothing. A complex red's culprits are reverted, newest
  first, on main by the red story's own PR (`Jobs/CulpritRevert.cs`, `RevertTitle`,
  `RevertBody`), which lands on its proof's green with no read while its head is the one the harness
  pushed (`<!-- harness:revert:<sha> -->`), and
  each culprit's story — read off its commit's subject — is reopened in Ready with the tests it turned
  red (`CulpritReverted`).
  The job that finds the red, a cut or a rehearsal, goes on with it (`Jobs/ReleaseJob.Red.cs`): it takes the
  red story's lock and, in its own slot and under its one build turn, runs each step as the worker of that
  type would (Analyze, Develop, Review; the first enabled one by `Priority`), each in a log of its own beside
  the job's. The planner sends that story to no other job, and holds no cut or merge for it; a machine that
  runs no worker a step needs leaves the red to one that does. The steps:
  - the analysis, then the builder, on a branch off main's head whoever found the red;
  - the proof, which is the PR's gate verdict: on main with the fix, the tests the red names, then what a gate
    runs for the diff. A theory's failed cases run alone where the suite is the repository's builder's
    (`Suite`, `Integration`), else the whole theory, which the log says. A named test no longer there by that
    name is said in the verdict (`harness:named-gone:<sha>`), and the fix is then read whatever its sort. A run that ends
    before any of them did is red and says that none ran;
  - the read, whose findings go back to the builder; a clean one lands at once, with no merge queue;
  - the carry: when the product's newest day branch (`release/{product}/{day}`; a line's branch,
    `release/{product}/{X.Y}`, is never the carry's) holds the commit the red was found at
    (`harness:red-at`), the fix — or, when it was made in a pinned repository, the commit that moved the
    pin — is cherry-picked there alone, so the cut takes nothing else of main, the failed tests run on the
    branch, and their green cuts it as any cut. Several products' reds one fix closes are each carried by
    their own product's job. Nothing goes back from a release branch to main by a merge of the branch: a fix
    made on a line's branch goes to main by a PR of its own (A line's branch, below);
  - with no branch that holds that commit, nothing is carried or cut, and the red closes on main's green.
    So it does when the fix does not apply on the branch: that release is skipped, its branch as it was, and
    the red says so once with the files in conflict (`CarryRefused`).
  A fix that belongs in a pinned repository is that repository's: the analysis files it there (`VERDICT:
  elsewhere`, `ElsewhereRed`), nothing is built or reverted here, the job ends, and the product's next release job proves and
  carries once main holds the pin. A builder's `elsewhere.md` says so with or without a PR
  (`harness:elsewhere-asked`), and past the two hours it goes to that analysis, not to a revert; so do a `done.md` and
  a question of its builder with a PR of the red open. A `stalled` labeled after that mark is a stall, which stops the job. A red still
  red after its fix goes round again, three times at most; red on main, it keeps the commit it was found at,
  so its next fix is still carried. A job that can go no further says what it tried and where it stopped, once, and puts `hand` on the red
  (`RedStopped`); no release job takes it until a hand lifts it.
  A PR of the red's merged since its newest failure into another branch than the default one (a release
  branch), with no fix on the default branch and no PR of the red open in any repository, is a merge nothing
  carries from there: the job puts `hand` on the red and says so once for that PR (`RedAstray`,
  `<!-- harness:red-astray:<pr> -->`), the label first, so a job cut short between the two leaves the red held;
  in whatever stage it stands — a Merged one is planned for that alone. With a PR of
  the red open the job goes on with it, and nothing is said. Lifted, a merged PR into the default branch that names the
  story is proved, carried and cut; with none, the red goes on as one with no fix. A job that still ends idle
  half an hour after the fix merged (`ReleaseJob.IdleMost`), whatever its reason, says that reason once
  (`RedIdle`, `<!-- harness:red-idle:<reason> -->`) and puts `hand` on the red too, each time it ends so: a
  wait that cannot end is a hand's, never planned again every pass. A red with no fix merged is neither.
  Every step reads where the red stands off the board and the repository, so the next release job of the
  product takes the red of one that died from there (its `Why`: `the red #N goes on`), its lock lapsed or released.
  A red sorted with no culprit wears `halving` (the event `Halve`), and the job runs the failed tests on the
  first-parent commits of the tree that went red — the release branch's past the last release (the newest that is no fix of a line the branch never held) when it holds
  the red's commit, else main's since the suite's last green — tip first, then halving, and the first red one is the
  culprit, reverted as a complex red's (`HalvedTo`); one that moves a pin goes back to the analysis, which
  files its fix there (`PinCulprit`). A tip green twice is a race: each failed test is
  filed as a `bug` in Ready (`RaceTitle`, `RaceBody`: it must pass under load, no retry and no longer
  timeout), the red story closes, and the branch, when there is one, is cut. A tip that runs none of the failed tests, or no
  culprit found, stops the job. A fix merged, or a PR of the red's own opened, while the commits are halved
  ends the search before its next probe, and the red goes on from there. The andon carries its cap, two hours
  after its newest red — the red story's newest comment carrying `<!-- harness:failed … -->`, which
  every red writes, else its filing (`ReleaseAndon.Cap`, `RevertsAt` on `/status`) — and the status
  page counts down to it while no fix is merged. At the cap with no fix on main the same job reverts the
  culprits — the triage's when it is complex and sorted this red, else the halving's — whatever PR of a
  builder's is red (`CapReverted`, once per red: `<!-- harness:capped -->`), and that revert is proved,
  landed and carried as any fix. A PR of the red's own that is not red is proved first, and lands if it is
  green: the plan's note and the status page name it (`AwaitsPr` on `/status`). A culprit that does not
  revert is said by its commit and the files in conflict, or by
  git's first line when it names none. While that story is out of Released, QA and Closed, the release's work
  goes first and holds no merge: main never waits for a release. A push never writes over a release branch that holds
  a commit main lacks: a cut retried the same day opens the day's next (`release/{product}/{day}-2`). A cut that opens its day's branch deletes the day branches past the newest few (`ReleaseJob.BranchesKept`), and never a line's branch. The andon is the fleet's: it is read
  off the board against every product a Release worker of the default repository names, enabled on the
  machine or not (`PlannerOptions.ReleaseProducts`); a Release worker of another repository lights none.
  The line runs on (analysis, builds, gates, reads, merges, walks, other products' cuts) and the
  release's own work takes the first turn: that story's release job (and a red main's story, which may be what keeps the suite red); main's gate; the product's
  own cut and the walk of its published release.
  The WIP limit does not hold the release's stories; it holds the line as ever.
  A check (a Release with a suite and no `Workflow`) lights it the same way under its own `Product`; it ships
  nothing, so its red is taken the same way and closes on main's green. While its newest verdict is red or older than the day's firing, no cut
  that `Needs` it is due, and the plan's notes say so: red at which commit, or no verdict since the firing
  (its time in the schedule's `TimeZone`). A red's cut green on its tests whose publication then fails says
  the failed step on the red (`HarnessTexts.CutUnpublished`) and puts `hand` on it: no cut of that red is
  planned until a hand lifts `hand`. The day's cut goes on by its schedule meanwhile.
  Its items carry the `andon` tier, above `bug`: a customer's bug still waits behind the release
  because the release is the line's one way back to a shipped day. `take-new` off still holds the
  start of a story the andon would take — it is the operator's switch. The status page shows the
  product, since when and what it waits for (`/status` carries it as `Last.Plan.Andon`). Beside that
  English sentence (`Waits`) the andon carries the same as data a reader translates: the red story's
  `Title`, its `Wait` (`hand`, `cut`, `fix`, `builder`, `analysis`: the `Andon` constants), the
  `Hold` label it wears when the wait is a hand, its `Stage`, and `AwaitsPr`, the PR proved before its cap reverts; a report without them reads them
  null. A lit andon
  with none of the release's work planned or running, and its red in nobody's hands, waits on something outside the harness (a hand,
  a publication): past `HarnessLoop.AndonStill` it says so once: a warning in the log (it is a call to a person, and nothing of the harness fails), the status page (`AndonStillSince` on
  `/status`) and a comment on the red story (`HarnessTexts.AndonStill`), which is left unsaid while that
  product's cut runs on the code host. A red is in someone's hands (`HarnessLoop.Standing`) while any machine holds its story's
  lock, which the release job holds from the red's first step to its cut, or while a release job of its product runs, here or on
  the fleet (its cut's claim): the job that finds a red works it to its cut as the day's cut or the rehearsal it started as. Each
  andon stands still on its own: one in hands says nothing while another's is said, and `AndonStillSince` is since when the one
  standing longest does (`AndonsStill` on `/status` has each, with its own). The status page says it under the andon that stands
  still alone, and under one whose red story a job has locked it says whose job (machine, job, last renewal). Main's gate, the release's while an andon is lit, is no sign that the
  release moves: every merge of the line moves main. The andon stays lit; nothing unsticks it but what it waits for. It lifts when
  the red story ships (its walk moves it to Released, or its product published a release after the fix merged, read on every
  machine whether it cuts that product or not; on a pass that could not read the product's newest release the red
  stays as it stands, neither shipped nor cut again, and the plan's notes say so) or a hand closes it; a story a hand holds
  (`ruling`, `hand`, `blocked`, `stalled`, `unwalkable`) keeps it lit and says so. A red story (a suite's or a red
  main's, `HarnessTexts.IsRed`) never asks a hand: a builder's question sends it to Analyze with no
  `ruling` (event `Reanalyze`; with a PR open, `stalled` and `harness:elsewhere-asked` route it, as an `elsewhere.md` below), a reviewer's crack goes
  back to its builder as `Findings`, and an analysis that ends `ruling` is refused and counted as a
  death (`RedQuestion`, `RedRulingRefused`), as is one that ends `done` naming no fix the release can carry
  (`DoneNamesNoFix`, `DoneFixNotThere`). A voyage in another repository than the default also gets this slot's checkout of the default one, at its main, as `HARNESS_HOME_CHECKOUT`, and an empty folder for packages packed from its own tree as `HARNESS_LOCAL_FEED`: a change there is proved against the default repository's own tests before it is offered; the next voyage resets that checkout, and nothing in it is delivered. A builder's `wall.md` (something outside the story must change first) ends the round as `Walled`, an event configurable under `On` like the others: the story goes to Backlog wearing `blocked`, and a blocker the wall names (`blocked by #N`) is linked so the rule that lifts `blocked` on its blockers lifts it. One that names no story the board can link (none, or a number that is no story) is held for a hand as a `hand.md` is, since nothing would lift that `blocked`; one that names a story already landed is linked and `Walled`, and goes to Analyze by that rule. A red story's wall goes the way of its question, with no hold. A `hand.md` (only a person can move the story on: its first line says what they do) ends as `Held`, with a PR open or none and on a red story too: its words go up with `harness:hand-held`, the story takes `stalled` and goes to Analyze, and no analysis or voyage takes it until a hand lifts the label; it counts no dead voyage. An `elsewhere.md` (the change has to land in another repository first) ends as `Reanalyze`: the story goes to the analyst, which splits it into that repository's half and blocks the rest, so no hand rules it. An `elsewhere.md` never counts as a dead voyage; with a PR of the story open it also marks the story `stalled` (the only label through which the analysis reads a story with a PR open) and says `harness:elsewhere-asked` (a product's red says it with no PR too, so its two hours revert nothing before the analysis answers), so the analysis reads it as a first analysis (it may answer `split`, and one death is not two) until a voyage or an analysis dies after it or `stalled` is labeled again after it (the reviewer's fourth reading, QA's second bug or doubt, a job broken twice: each a real stall); the `elsewhere` verdict lifts the label before it says its own marker, so the once-per-story window stays whole. A `done.md` (another story's merge already put this one's work on main) is the builder's claim, not a landing: its words go up and it ends as `Reanalyze` with no hold, where the analyst's `done` checks main holds the commits it names; it never counts as a dead voyage, open PR or not, and a `close-pr.md` beside it closes the PR it names. With a PR of the story still open it is routed as an `elsewhere.md` is (`stalled`, `harness:elsewhere-asked`), and read as a first analysis. A `handoff.md` with work pushed ends as `HandedOff` and the next voyage takes it. One with nothing pushed moved nothing: if it names a blocker it ends as `Walled`, and otherwise it counts as a voyage, so a second in a row goes to the analyst instead of a third builder reading the same note, unless the machine gave it no build turn (`NoBuildTurn`, below). A `pr.md` with commits to push is judged first by its repository's `Guards`, where it names any (above), and a red there goes back to the same seat before anything is pushed. A `pr.md` with nothing pushed on an open PR counts as one too (`HarnessTexts.NothingPushed`), unless the round's order was its reviewer's findings at the PR's head and that head is not red at its gate: then the words are its answer, which needs no commit. They go on the PR signed by the seat with `<review marker>:answered:<sha>`, which takes the reviewer's `findings` off that head, so the same head is read again with them on the thread; the story is told so with no voyage marker (`HarnessTexts.AnsweredInWords`), and the round ends as `Answered`, which moves the story to Review as `Pushed` does. The review's cap counts that read like any other, a head once for each answer before it, so answers that keep drawing findings stall on the fourth read. A `pr.md`, a `handoff.md` or a death with nothing pushed does not count on an open PR whose head is red at its gate only with failures main's gate found at the main that gate merged (its red verdict names them, `harness:gate:failed:<sha>:<main>:<set>`), unless the story is the red-main story's own: main's red was not yet known when the gate judged, so the harness takes the red back (`harness:gate:lapsed:<sha>:<main>`), marks the head waiting with a pending status, and says so on the PR and the story with no voyage marker (`HarnessTexts.RoundOnMainsRed`); the head is gated again once main moves. A `pr.md` with nothing pushed on an open PR whose head is red at its gate with failures of its own (any red of the red-main story's own PR) buys that head one more gate, once: the round's words go on the PR, the harness takes the red back (`harness:gate:lapsed:<sha>:<main>` beside `harness:gate:rerun:<sha>`), the status reads pending, and the story is told with no voyage marker (`HarnessTexts.GatedOnceMore`); the next pass gates that same head on today's main. That gate's verdict (`Markers.RerunDue`: the first green or red after the take-back) is said on the story too: a green goes on to review and names each test red at the first gate (`RerunGreen`, on the PR and the story); a red labels the story `stalled` with both reds named (`RerunRed`, no voyage and no `harness:dead-stalled` marker) and fires `Stalled` (Verify's default moves it to Analyze), so no round is planned on it. The gate's reds of a PR's own are capped as the reviewer's reads are (`ReviewJob.RoundsMost`): each says so (`harness:gate:own:<sha>`), and at the fourth red head since a hand last lifted a hold, with no green between, the story is labeled `stalled` and told (`GateFourthRed`, `harness:reds-stalled:<pr>`), and `Stalled` fires. The analysis's send-back starts nothing over: any own red after that comment, still with no green and no hand's lift, holds the story for a hand (`GateStillRed`, `harness:hand-held`, event `Held`, Verify's default moves it to Analyze). A red that is main's, a conflict and a run out of time neither count nor start the count over, and a green taken back before its selected run said green was none: a red one is the head's red. Only the Harness's own gate is counted, never a repository's CI. A clean read that ends after its gate's red stalled the story lifts nothing. A head already gated again so buys nothing more: a later round that pushes nothing on its red counts as a dead voyage, as a hand-off or a death with nothing pushed on an own red always does. In a repository the harness does not gate (any, with no PR `Verify` worker), a `pr.md` or a `handoff.md` with nothing pushed on an open PR whose head is red at the repository's own CI buys that head's failed jobs one more run, once (`IRepository.RerunFailed`, which sends none once any red run at the head was run again or never started; a head that conflicts, or a run the code host refuses, buys none): the round's words go on the PR and the story with no voyage marker (`HarnessTexts.CiOnceMore`), and the CI's next verdict is the head's; a round that pushes nothing on a second red there counts as a voyage. None of these, nor a voyage that died, counts when it pushed nothing on an open PR whose head on the code host is neither the one the round was planned on nor the one it checked out: another hand moved it, so the round says so with no voyage marker (`HarnessTexts.HeadMoved`, after a hand-off's own words) and the gate judges the new head.
  A voyage that pushed nothing and whose last request for a build turn was never granted is the machine's failure, no dead voyage, whether it wrote a `handoff.md` or was cut, and however long before its end it stopped asking: the story is told so with no voyage marker and with the wait, from the first request since its last grant to its end (`HarnessTexts.NoBuildTurn`), it goes back to Ready (`HandedOff`, or `Unfinished` for a cut), and this machine leaves it to the others for two hours (`DevJob.TurnlessHold`), which a restart forgets. It is none of the story's tries: neither its `DailyCap` nor its voyages count it. Any other ending file, a hand-off that names a blocker and an ending that already counts no voyage end as they do with their turns granted; so does a second silent seat in a row, a dead voyage.
  A round whose seat its agent's API ended, with no ending file, is no dead voyage: it ends on the provider (`VoyageProviderEnded`, above). Dead voyages count in a row since a hand last lifted a hold, or since the story was last stalled: the later of `stalled`'s label and the comment that stalled it for its dead voyages (`harness:dead-stalled`, beside its voyage marker), because the lift's events lag the clear that follows the stall. A stall said before that marker is known by its notice, the voyage comment at or after the label that does not say when its voyage started, and is no voyage. A job that finds such a stall since the last lift, the harness's own included, or two deaths, reads the labels again after the thread, and on a story wearing `stalled` it only lets go of its claim: the story is not stamped, told or sailed again. Each one's comment carries the voyage marker and, beside it, when the voyage started (`harness:voyage-from:<epoch seconds>`); a branch of the story that moved while a voyage ran (`PushTimes`, read in the repository the story is routed to) is its progress, and the count starts over, while one that moved before it started, after the last dead voyage's comment, ends the run before it, so that voyage is the first of a new one. A push before that forgives nothing. A comment that does not say when its voyage started spans from the last one. The comment says what the count will do: a second dead voyage in a row goes to `stalled` (`HarnessTexts.NextDeadStalls`), or this one is that second (`ThisDeadStalls`), filled into `NothingPushed` and `DeadVoyage` as `{next}`.
  A voyage that ended on its own, however it ended (any ending file, a death, a PR opened, a round pushed, a landing), says so on the story once: its first comment there carries `harness:sailed`, or, where it says nothing else there, one short comment does (`HarnessTexts.VoyageEnded`, beside `harness:sailed-only`, so it is no word between two breaks: a voyage that said nothing on the story never was). One the quota wall, the agent's API or the machine cut short, one given no build turn included, leaves none; one whose seat wrote its ending before it met the wall ended on its own. It is never the voyage marker, which decides the stall.
- **The story's counts** (`StoryCounts`). A builder's `story.md`, under its stage line, and an analyst's `thread.md`, as its first line, say how many tries the story used: `Voyages so far: 11 · dead in a row: 1 · stalls since a person last moved it: 2 · builds today on dev1: 3 of 6`. Voyages are the thread's `harness:sailed` comments, and the dead ones' that say when they started (`harness:voyage-from`); a PR closed unmerged takes none back. Dead in a row is the builder's own count (above); an analyst of a story wearing `stalled` reads the run that ran up to that stall instead of the nothing after it. Stalls are each time the board saw `stalled` put on since a hand last lifted a hold (`Lifts.LastLift`), whatever caused it; the harness's own lifts start nothing over, and the `stalled` that only routes a builder's `elsewhere`, `done` or red's question with a PR open is none: the last put on within minutes before its `harness:elsewhere-asked` (`StoryCounts.RoutedWithin`), since the builder labels just before it says, and an older one is a stall the story already wore. These three read the same on every machine. The last is this machine's jobs of the seat's kind on the story, as `DailyCap` counts them, `of` the cap where it applies (none set, a job sent by hand or a red's story: the number alone). The reviewer's and the walker's dossiers carry none. The line decides nothing; stalls and the cap keep their own reads.
- **The rehearsal** (`ReleaseJob.Rehearse`). A Release worker whose `Rehearse` names a schedule (its
  `Start`, `TimeZone`, no End) also runs its suite on main's head at each firing, exactly as its cut would,
  and stops at the verdict: it writes the suite's status on the head (`harness/suite/{product}`) and its own
  mark (`harness/rehearsal/{product}`), and opens no branch, computes no version, builds and pushes no
  image, writes no tag or page, presses no workflow and leaves no cut mark, so the day's cut stays due. The
  start refuses a malformed one, one on a check (it judges main at each firing already), on a `Packages`
  worker (it cuts main's head with no branch), on a release of another repository, on one with no `Suite`,
  `Command` or `Integration` (it cuts its head as it is), or on any other type. A
  rehearsal is due from its schedule's newest firing until one is tried after it, on any harness: a missed
  firing is not made up. It is skipped, and the plan's notes say so, while a run of the product's suite (a
  cut, a rehearsal or a red under way) holds its claim anywhere in the fleet, when the suite already judged
  the head, and when nothing under the product's `Paths` changed since the suite's newest verdict. It takes its turn after the release cuts
  and before main's gate; a due cut of the product goes in its place. It takes the cut's lock (`HarnessLoop.CutOf`),
  so any harness may run one and two never run on one product. The job list reads `rehearsal {product}`
  beside a cut's `release {product} (the day's cut)`.
  Its red is the product's one red story, born and taken as a cut's is (above), and commented when open. Its
  fix ships by a carry only when a release branch holds the commit it was found at; else it closes on main's green.
  A cut on a head a rehearsal found green runs no suite again and ships it.
- **The release issue** (`ReleaseIssues`, `ReleasePairs`, `ReleaseJob.Asked.cs`). A person does three
  things, and the rest happens by itself:
  1. Creates the version's milestone (`shop/v1.3`), with its date. It is open, and being filled.
  2. Adds stories to it. They are planned, built and merged as any story, first where the milestone asks
     the highest pace; nothing is cut.
  3. Creates the release issue — any issue wearing `Board:ReleaseLabel` and that milestone — which sends it.

  From there the harness gives the issue its product's label, puts it in Analyze and analyzes it; armed in
  Ready, it waits for its stories to land, goes back to its analysis by itself when a story joins after
  it, takes its turn among the releases of every product, cuts, mends its own reds, publishes, is walked in
  QA and closes with its milestone. A hold (`hand`, `ruling`) or Backlog is how a person stops it; closing the issue before it
  published gives the version back to being filled.

  Beside the day's cut, then, a release is asked
  for by an issue: an open issue wearing `Board:ReleaseLabel` and the label of exactly one product
  (`Products[*].Labels`). The milestone is the plan and the membership, the release issue is the act and its
  state: a person creates it to send the milestone — the harness files none — and the harness keeps the pair
  in step. A product's versions run in lines (`X.Y`): the version that
  opens a line (`X.Y.0`) is cut from the default branch and leaves the line's branch (`release/{product}/{X.Y}`)
  where it published; a fix of the line (`X.Y.z`, third number above 0) is the same pair, whose stories are
  built on that branch and carried to the default one, and which is cut from that branch's tip. With the option
  unset no issue is one, no milestone is read into anything and nothing here applies. A deployment may
  run by release issues alone: its Release workers, and the check they `Need`, then name no `When.Schedule`,
  nothing is ever due on its own, and the start refuses a schedule-less Release only where the label is unset too.
  - **Its life.** It is no story: no builder, walk, keeper or chore takes it, it counts in
    no WIP, and nothing that closes or moves an epic touches it until it has published. Its life: Analyze,
    where the pass puts one created in no column (Backlog is a person's way of parking one), Ready (armed), In-Progress (its cut runs), QA once it published — open while its version is
    walked, no worker's, never cut again — and Closed once the version is walked: the walk of its tag stamped
    it (*The stamp*) — until then what shipped is not in its milestone yet —, every other issue that wears its
    milestone is closed, the stories the default branch carried into the cut with no milestone among them
    since the stamp gave them this one, and nothing open hangs from it. A preview wears no milestone: it is
    walked once the walk of its tag stamped it and every story that wears that tag's milestone is closed, with
    whatever hangs from it. A story that shipped wearing another open milestone holds neither. The keeper
    that closes an epic whose children are all closed (`Filter.EpicDone`) closes it and says the version is
    walked, and its milestone closes with it. What says a release published is the job's
    comment on it, not its state: published and still open, it holds no release it blocks and no later version.
    What hangs from it is the reds its own cut files, and whatever a walk hangs there: never its scope by
    hanging there. A fix's red, and what QA finds in a fix, are its scope by the milestone they wear (*The issue
    is the release's log*).
  - **Version.** The title of the milestone it wears, under the product's tag prefix: `shop/v1.3.0`, or
    `shop/v1.3` for its `.0` (`ReleaseVersion.Titled`) — the tag it publishes. With no milestone the release
    is a preview: it cuts the default branch as it is, numbered as the day's cut is, and its only scope is its
    blockers. Among a product's open release issues that open a line the lower version publishes first, wherever
    it stands (`release #N waits for #M (1.3.0) to publish`), and a fix is ordered within its line alone: it
    waits for the line's first version and its earlier fixes, and holds only its later ones. A preview is out
    of that order, and so is an issue whose version is published or passed already, which will never publish:
    at or under the product's newest version for one that opens a line, at or under its own line's newest for
    a fix whose line is there — `1.3.2` is still to be made while `1.4.0` is out. A release that opens a line
    is cut from the default branch, so it waits while a story owes that branch a fix merged into an earlier
    line's branch of the product (`release #N waits for #S: main lacks the fix of 1.3`): the story's carry
    lands, or it wears `no-carry` (*A fix's stories*). The job asks the code host the same under its lock, for
    real and whatever this machine has seen of lines: before anything is cut, where it waits the same way, and
    again right before the release leaves the machine — its publication, or the press of its workflow. The
    commit it is cut at must hold the carry of every such fix, too: where the check its cut needs stands green
    on a commit from before a carry landed, the check is asked for on the default branch's head; a day branch
    opened before one landed takes no fix of a red and is not cut — the red closes on the default branch's
    green and the release is cut there. A fix that entered an earlier line since the cut began is not in it,
    and neither is one whose carry landed while the suite ran: nothing is published from that cut, the
    issue says so once (`ReleaseOvertaken`, `harness:release-overtaken:<sha>`, once per merge) and stays armed, and once the
    default branch holds the carry the release is cut again from it, its suite run there. While an open
    milestone of a product names a version past its newest tag — with a release issue or without — no automatic
    number — the day's cut's, a preview's, a
    red's cut's — takes that version or passes it: the cut is the newest tag's next patch, which the workflow is
    told as `version` where the code host publishes; where that patch is the version asked, the cut is not
    numbered until that release publishes. The job says once on the
    issue, puts `hand` on it and cuts nothing when: the pair is one a person must fix (*The pair*, below); its
    tag exists; the version is under the newest it is measured against (above); the commit it would be cut at
    carries another tag of the product, or is behind the product's newest, and main's head holds nothing new
    for the product since that tag — the workflow publishes nothing there, and the release would be that same
    build under another number (with something new on main's head, the check the cut needs is asked for there
    and the release waits for it; a fix is measured the same way at its line's tip, where one that still
    carries the line's earlier version has nothing to publish); an older open issue of the
    product asks for the same version; it names a version and no issue wears its milestone nor blocks it — a
    milestone whose other issues are all closed is a scope resolved, and is cut —; an open story of its scope, or
    a blocker, stands merged with no merged PR and no commit named for it — no cut can be read as holding it, and
    published so it would lose the milestone as one the cut does not hold —; or it is a fix of a line the
    repository has neither a branch nor a version of, or whose branch does not hold the line's newest version.
  - **Scope and arming.** Ready, where its analysis leaves it, arms it, and a hold (`ruling`, `blocked`, `stalled`, `hand`,
    `unwalkable`) disarms it. Its scope is the open issues that wear its milestone — never itself, another
    release issue or a suite's red story — and every story linked as its blocker. A story keeps its epic and wears its
    milestone: what hangs from the release issue is no scope by hanging there, and a child of it that is no
    red and wears another milestone, or none, holds nothing and is said in the plan's notes
    (`release #N (title): #a hangs from it and wears another milestone or none — no scope of the release ...`).
    A story is resolved once it is closed or has landed (`Stages.Landed`; one merged in a pinned
    repository, once the default branch's pin carries the merge: the release is cut from that branch, and the job
    asks the same under its lock — `release #N waits for #S: main does not hold yet the pin that carries its merge`),
    one with stories of its own when each of them is — but those placed in another open version's milestone,
    which are that version's: an epic that spans two versions holds each release by its own stories, and
    such a story neither keeps the epic in the cut's milestone nor takes it off —, and
    a release that blocks it when that one publishes. A closed issue hides nothing: the milestone a closed
    epic wears places the open stories left under it, which the plan reads with the issues (each comes with
    its parent's milestone) and the job by listing the milestone's issues, open and closed. The plan's notes
    name what an armed one waits for: `release #N (title) waits for #a, #b`.
  - **The release of a story** (`ReleaseIssues.ReleaseOf`) is the release issue of the milestone the story
    wears and, when it wears none, of its nearest ancestor that wears one. Every question of what belongs to
    a release asks it: the `epic` tier, the hold of a release another release blocks, the order of versions, a
    fix's refusal. A story placed by an open milestone
    whose version is still to publish is a release's whether anybody created that release's issue yet or
    not (`ReleaseIssues.OfARelease`): it is tiered, ordered, paced, built and merged the same, a fix's on
    its line's branch. Only a title that reads `{a product's tag prefix}v{version}` is a version: any other
    milestone — a sprint's, a draft titled `1.0`, whatever product is the default one — is no release's,
    holds and tiers nothing, is no earlier line of anything, and a story that wears it is placed as one that
    wears none, by its nearest ancestor that wears a version's. A fix's stories are told the same way
    (`ReleaseIssues.PatchOf`): a story is of the fix whose milestone places it, with a release issue or
    without, and what hangs from a fix's release issue is the fix's only by the milestone it wears. Only
    an open milestone whose version is still to be published is a fix to build: a closed one, or an open one
    whose version is out, is the stamp of a cut made — an automatic cut's number is a patch too — and a story
    that wears it is built on the default branch. A story worked again (Analyze to Review, its carry not merely owed) while it wears the
    milestone of a release that published is said once on that release's issue (`ReleaseReturned`,
    `harness:release-returned:<n>`): a person puts it in a new patch's milestone, where it is built on that
    line, or in the next version's.
  - **The pair** (`ReleasePairs`). The harness files no release issue. An open milestone whose title reads as a
    version of a product a Release worker cuts from the default repository, and that no open release issue
    wears, is still being filled: its stories are planned, built and merged, a fix's on its line, and nothing
    of it is cut. Creating its release issue sends it, and takes the release label and the milestone
    alone. Once a pass, by whichever harness of the fleet gets there first, an open release issue that
    wears no product's label is given the first label of the product its milestone names (one that wears
    another product's is a pair no job can cut, below), and one that stands in no column — a version's, or a
    preview of one product — is put in Analyze, the board asked again before the write: Backlog is a
    person's way of parking one, and the keeper that puts whatever stands in no column in Backlog takes no
    release issue, as no keeper does before it published. The stories of a fix (`X.Y.Z`, Z above 0) are sent with
    it: while its release issue stands in Analyze or Ready under no hold but `blocked`, a story it places that
    stands in Backlog is put in Analyze too (`ReleaseIssues.Unstarted`), unless something holds it — a hold's
    label, an open blocker, parts of its own. So Backlog parks no story of a sent fix: a hold does, or taking it
    off the milestone. A version that opens a line leaves its Backlog alone. A milestone an open release issue recorded at
    its cut (`harness:release-milestone`, with its press, its published word or its walk) has its issue,
    whatever that issue wears since. A build published with a suffix
    (`x.y.z-suffix`, a pre-release) is no release of its product: it is neither its last release nor a line's
    newest, a cut carries what landed since the last plain version, no walk is made for it, no test tenant is
    awaited on it nor read at it (`Live.TagOnly`), and its tag holds no
    commit against a version, which may publish that same build. A milestone of a version the
    product has published or passed (at or under its newest tag) is the stamp of a cut already made: open or
    not, it holds no later line and keeps no number — a pass lists the milestones before it
    reads the releases. A product the newest releases do not name is asked for by its prefix once, and the answer is kept,
    none included, until a release of it shows among the newest; a read the code host fails fails no pass — the
    product reads as having no release, and is asked for again once that is old. A fix is measured within its own line where the line is there — its branch, or a version of it —:
    at or under that line's newest tag, so the milestone of `1.3.2` is still to publish while `1.4.0` is out; a line
    the newest releases do not name is asked of the code host by its tags, then by its branch, and an answer
    that the line is there is kept. A version under the product's newest, of a line it never had, is one no cut
    will make: the plan's notes say so (`milestone ... never had the line 1.2 ...: it is not cut`). A pair no job can cut — two open release
    issues in one milestone (where one of the two stands in Backlog, the refusal names it as the one to close if it is a spare), a release issue whose product is not the milestone's, a milestone whose title
    reads as no version of the issue's product, a milestone a person closed before its cut (a closed one is the
    stamp of a cut already made; one closed while its issue stands In-Progress, in its cut, refuses nothing), however its title names the version — is said in the plan's notes (`release #N (title): ... — no
    release job takes it until a person fixes it`) and planned by no pass; once its issue is armed the pass
    says it once on the issue (`HarnessTexts.ReleaseRefused`) and puts `hand` on it — a person fixes the
    pair and lifts the label. A milestone that reads as a version of a product `Harness:Products` names
    with no label is said in the plan's notes: a release issue of it would be no product's. The harness opens no milestone a person plans with and removes
    none. It closes a milestone with the release issue that published its version — in the pass whose keeper
    closes the issue, or the next one for a published issue a hand closed, under a lock named for the
    milestone, the board asked again under it — and never before; a close the board refused is made again by the next pass. A release issue closed with nothing
    published gives its version back: the milestone stays open and is being filled again, the closed issue
    is no story of its scope, and the release issue a person creates for it next is its one release. An issue is closed before it is moved to
    Closed, by the release job and by a keeper's chores alike: one closed and left in its column is moved by
    the sweep of the closed, so a pass that dies between the two is finished by the next.
  - **Its analysis** takes it in Analyze, whatever
    hangs from it, with the same seat and prompt: the seat reads `release.md` (the product, the version its
    milestone names and whether its tag is free — or that it is a preview —, the milestone with its due date and
    how many issues wear it, the last published version — a fix's, of its line, with the branch it is cut from —, the milestone's issues with each one's stage, whether
    it merged and what hangs from it, what hangs from the release, its blockers, what the branch it is
    cut from — the default one, or a fix's line's — carries beyond both, which ships in the cut too, and is walked too, and the epics the cut would ship
    half done (a fix's ships none); titles fenced; for one that came back, that an earlier analysis stands on the issue and
    which stories joined its scope and left it since that one read it, or that it recorded none) and ends `ready`, which arms it, or `ruling`
    (`hand` as ever). Its comment records what the issue asked for as the seat read it
    (`harness:release-analyzed`: the version, or a preview): a cut whose issue asks for something else by
    then — its milestone changed, or taken off — is not made, and the issue goes back to Analyze, said once
    (`HarnessTexts.ReleaseChanged`). It records the scope it read too (`harness:release-scope`: the stories
    of the milestone as the seat read them, with the ones its own `scope.txt` gave the milestone). The
    analysis, the job and the pass read that scope one way (`ReleaseIssues.Scope`): a story that wears no
    milestone is placed by its nearest ancestor's, a closed one's too — so what a closed release issue or a
    closed red that wears the milestone left under it is scope for the three, the seat's list names it
    (`left open under a closed issue of this milestone`), and the cut holds its merge as any story's of
    the scope: the check a cut needs counts only on a commit that holds it, and a fix is cut only at a tip
    of its line that does (`ReleaseBrief.Scope`). While
    the issue waits armed in Ready, a story its scope holds and that record lacks joined after the analysis:
    nothing is cut (`release #N (title) waits: #a, #b joined its scope after its analysis ...`), whichever
    job reads the issue, and once this harness has read that same set for `ReleasePairs.Still` — a few
    stories added in a row cost one analysis — the pass puts the issue back in Analyze and says it with their numbers
    (`HarnessTexts.ReleaseJoined`, `harness:release-joined:<stories>`),
    under the issue's lock, the board asked again. The stories of that word count as read from then on,
    whatever the analysis that follows records (`ReleaseIssues.Counted`): a release goes back once for a
    set of stories, and neither waits nor goes back for them again. No reason to analyze again: a story that left the
    milestone, a suite's red, a story that shipped already (Released or QA: the walk's stamp placed it),
    the part a story the analysis read leaves under it, and what the analysis itself added — its own word
    never sends it back. An issue whose last analysis recorded no scope is left as it is, and so is one a
    person holds. Once its cut began (In-Progress) nothing is read again: a story that joins then
    holds no red's job, and on publishing one the cut does not hold leaves the milestone
    (*The issue is the release's log*). The cut is of the default branch whole, so an epic of the product is half done when
    some of its stories merged and no release holds them yet — they go in this cut — while others are still
    to merge and are not this release's, whether or not the epic wears the release's milestone
    (`ReleaseBrief.HalfEpics`; one whose merged stories all shipped before is not). `release.md` lists each
    with both sets, and whether it holds the release is the analyst's to say, as a blocker. It may write
    `blockers.txt` (issues to link as blockers) and `scope.txt` (stories to give the release's milestone, each
    keeping what it hangs from), one issue a
    line, `#123`; a line that names no open issue, in `scope.txt` a story that wears another milestone or is another product's — or any
    line of a preview's, which has no milestone to give —, or in
    `blockers.txt` one that is the release's own already (it holds it as its scope), is left out and said in
    the analysis's comment. A story's outputs (`body.md`, `parts/`, `root/`, `tests.txt`,
    `fix.txt`, `triage.txt`, `protected.txt`, `waits.txt`) are ignored with a line in the job's log; any other verdict is refused.
  - **A line's branch.** A product's line of versions (`X.Y`) has a branch of its own, `release/{product}/{X.Y}`,
    beside the day branches and under none of their rules: it is never pruned and never a red's carry goes there.
    It is born where the line's first version (`X.Y.0`) is: the first step after a release issue's published
    word pushes it at the commit of the version's tag, whoever made the tag — this machine (a day's branch tip
    with a red's fix carried, where the cut went that way) or the workflow the issue pressed, once the version
    is out. One already there stands where it is, so a job that stopped between the word and the branch is
    finished by the next one; a push that fails is said on the issue once (`LineNotOpened`,
    `harness:line-not-opened`), the release published all the same. Pressing a workflow opens none — the
    version is not there yet, and may never be. A line with a version and no branch gets one at the line's newest tag
    (`{prefix}vX.Y.*`) when the first story of a fix of that line is taken — its milestone open is enough,
    with a release issue or without —, or when the fix is cut, once
    nothing refuses it: a fix that is refused leaves no branch behind.
  - **A fix's stories.** A story a fix's milestone places (*The release of a story*) is built on its line's branch: its voyage starts from that
    branch's tip and its PR merges into it, gated and read against that branch (no merge queue; its red is its
    own even where main's gate found the same red: neither the gate, nor the builder's guards, nor a round that
    pushed nothing takes it for main's, and nothing of it waits for main to move). A story's branch the remote
    holds from before it took the milestone, born on main, is not continued — its PR would bring into the line
    commits that line never took: the voyage starts from the line's tip and its push replaces the branch, the
    earlier work kept at `rescue/<key>-<n>` and said once on the story (`BornOffItsLine`,
    `harness:born-off-line:<head>`); a seat that then leaves its PR's words and no commit opens no PR from
    that branch. Work a refused voyage left on this machine, born on main the same way, is not delivered into
    the line once the screen is lifted: it goes to that same ref, said the same, and a seat builds on the line.
    While the repository has neither that branch nor a tag of
    the line no builder takes
    the story, said once on it (`LineMissing`, `harness:line-missing`), with a release issue or without. A story routed to another repository is
    built there as ever. A patch of an older line cannot be walked on a test tenant that follows the newest
    version: where its product has no `Ring`, its stories wait for a hand.
    The fix is one story with two PRs. Its PR into the line merged (the reviewer's `Carry` event, said with
    `LineLanded`, which names the PR as `harness:line-merged:<pr>`), the story is back in Ready and owes main the
    same change: its next voyage is the carry. While the code host's list of merged PRs does not show that PR
    yet, the builder's job waits and seats no one: read so, nothing would be owed and the merged work built again. The
    harness cherry-picks (`-x`) the story's merges into the line onto main's tip, on `{prefix}/{key}-{n}-carry`,
    and opens that branch's PR onto the default branch with no seat (`CarryBody`, `harness:carry:<sha>`, said once
    the pick is on the remote under its PR; the PR's number is on the story as `harness:carry-pr:<pr>`, said by
    the carry's review where the job that opened it died before its word): gated
    as any PR, it lands on its green with no read while its head is the one the harness picked (`CarryMerged`),
    and is read as any other once a hand moves it. A pick that does not apply seats the builder on that branch,
    from main, told the files in conflict (`CarryConflict`); a main that already holds the change lands the
    story with nothing opened, and settles those merges (`CarryHeld`). A merge that is not the one squash commit
    a PR merges as — a merge commit, or a commit whose subject does not end with the PR's number, as the last of
    a hand's rebase merge — is never landed unread either: the pick holds that one commit, and the builder is
    seated to bring the PR's whole change (`CarryNotSquashed`). A carry's branch the remote holds from an
    earlier carry of the story, its head committed before the merge now carried, is not gone on with: the push
    replaces it. A carry's PR says whose fix it is, from which merge into which line and which merges it settles
    — kept work delivered once the screen lifts says it too —
    (`CarryOf`), and its reviewer's prompt names that merge beside the story (`__AGAINST__`).
    `CarryRead` (a repository's `Build`; none by default) lists path globs of files that must reach main as the
    line holds them, where a pick that applies in text proves nothing (a generated file git merges at another
    place). A fix that touches one never lands unread: the builder is seated on the pick — or on what an
    earlier voyage left on the carry's branch — and its PR is read as any other (`HarnessTexts.CarryRead`,
    `harness:carry-read:<sha>`). Seated for either reason, the builder is told the listed files of the fix and
    that they are carried under the same names as on the line's branch, never re-created (`CarryListed`), with
    what the deployment adds about them (`CarryListedNote`). The story is Merged when the carry is, and its fix waits for none of it: a story
    whose work is whole on the line's branch — back in Ready or beyond, with no PR of it open but the carry, no
    sub-issue and no pinned repository's label — is resolved for the cut of that line's fix (`Carries.Whole`), which the job asks the
    code host again under its lock. So a fix is published and walked with the carry on its way: the story keeps the
    fix's milestone, which keeps the release open, and once the carry lands the pass puts it in Released, where that
    version's tag holds its merge (`ReleasePairs.Release`) — what walks stories walks it then. Where the product's
    releases are walked build by build (`Ring`) its fixes wait for the carry. Until it lands the merge into
    the line is no landing, whatever a seat says: a builder's "nothing to build" does not land it, and an analysis
    that ends `done`, `closed` or `split` is refused (`DoneOwesMain`). The debt is the merge's, whatever becomes
    of its story: a pass reads every merge into a line's branch that nothing settled (`IRepository.MergedInto`),
    and a story that owes one and that no builder's plan holds — closed, with sub-issues, standing landed — is
    named in the plan's notes (`#N owes main the fix it merged into ...`); a closed one is also said once on
    the release that waits for it (`ReleaseLacks`, `harness:release-lacks:<n>`). Only its carry or `no-carry`
    settles it. A pass the code host fails that read on goes on, and never reads it as nothing owed: the last
    answer stands, no release that opens a line is cut and no story is read as merged or as not on that pass
    (`PrMerged` takes none, either way), and the plan's notes say so; a failed listing of the lines' branches
    alone leaves the last list standing and costs the pass nothing; a story merged in a pinned repository whose pin could not be read awaits it on that
    pass the same way, noted. A fix main must not get wears `no-carry`, a hand's label with
    the reason on the story: its merge into the line is then its landing, and nothing is carried. The label counts
    whenever it is put on: a carry open by then is closed with the reason and never landed (`CarryClosed`) by
    whichever job comes for it — its review, or the builder's round asked for its red or its conflict, which
    mends nothing —, and a
    story back in Ready for its carry goes to Merged with no seat (`CarryWaived`). Taken off a story already
    Merged it brings nothing back: the story stays landed and no carry is opened. On a closed story, which nothing
    lands, the label waives the debt only while it is worn: taken off, or the story reopened without it, the debt
    is owed again. A carry a hand closes with no
    merge is not opened again: the story takes `hand`, said once (`CarryShut`, `harness:carry-shut:<pr>`; the
    carry's PR is on the story as `harness:carry-pr:<pr>`), and lifting `hand` asks for the carry again. A merge
    into the line is owed until something settles it (`harness:carried:<pr>`, one line per merge): a carry merged
    onto the default branch whose description names it, or the harness's word on the story that main takes no
    carry of it. So a merge made while a carry was open is the next carry's, and a story reworked on its line
    is carried again. A story merged into two lines' branches is not told apart: its merges into both are picked
    into one carry, in the order they merged. The
    carry is no new story: an ancestor's blocker and the WIP limit do not hold it.
    None of it costs a repository that has no line's work: until a pass reads an open issue that wears a fix's
    milestone, or whose parent does, or a job's checkout holds a line's branch (`RepositorySet.Lined`), a voyage
    does not read the board for its story's milestone, and a pass asks for the merges into lines only where the
    code host lists a line's branch.
  - **One at a time** (`ReleaseIssues.Turn`). Across products one release cuts at a time — a courtesy,
    never a guarantee: branches, tags and marks are each product's own, so two that cut at once are only
    slower, and in doubt the other one starts. A release is in its cut from its start (In-Progress) to its
    published word, and holds the turn only while a live job's lock is on the issue, or while the board
    moved the issue within the lapse a lock stands unrenewed — one clock for both. A red of its cut
    reserves nothing, by its lock or by its moves, in work or not: builders that take a red and leave it
    without end would hold the turn for good. Past that the release gives the turn up, whatever it waits
    for — its red, a story, a check, a press with no answer, a machine that went off — and where no job
    of its own starts says so (`release #N (title) gives the turn up ...`) in the plan's notes, as the
    standup does (`cedió el turno`); it stands in line as any other. Those clocks are the board's and the
    lock's — when the issue last moved, when its lock was last renewed —, so a restart resets
    none. Of the releases that hold the turn, else of those this machine would start now, the first has
    it, by: a fix of a line
    before a version that opens one and before a preview, then the milestone's date — the furthest past,
    then the nearest, one with no date last —, then the issue's number. A release is one to start here
    when it has nothing left to wait for, its worker runs here and its `When` holds, the job that worker
    would run next is the release's own — not its product's red, which does not hang from it — and that
    job does not rest on this machine: a job that ended with nothing to do rests a while for a reason the
    plan does not see (its suite already red at that head, a pin still to reach the default branch), and
    its release keeps no other from starting meanwhile. Each of the others says whose turn
    it is (`release #N (title) waits its turn behind release #M (title): one release cuts at a time`), in the
    plan's notes and in the standup. One a person holds (`ruling`, `blocked`, `stalled`, `hand`,
    `unwalkable`) holds no turn, and stands in that order once lifted; one that wears no one
    product's label is nobody's to cut and holds none. Where the product has a `Ring`, one whose build is
    out holds it only while a live job runs the release itself, however lately its walk touched it, and
    stands in that order for its next build and for its version. Two machines read the plan
    apart and may choose two releases, so the job takes the turn itself before its cut starts: under the fleet's one lock
    (`releases-turn`) it reads the board and the locks again and moves its issue to In-Progress unless
    another release has the turn; else it cuts nothing and says which. The
    first under the lock stands In-Progress with its job's lock on it, which the second sees. The job's own
    lock on the issue — the job that takes a red to its cut takes the issue's too — holds the turn for its
    release as any job's does, and no lock on a red holds it for anyone: of
    two that hold it the first in that order cuts. The lock is held for that step alone: a job that dies in its
    cut leaves its own lock to lapse and the turn with it, and a lock a job died holding is let go by its
    machine's next sweep, or by any machine's once it
    lapsed. The order among a product's versions (*Version*) stands beside it. Only release issues take turns:
    the day's cut, a rehearsal, a pin's gate and the default branch's gate are no release's turn.
  - **The cut.** An armed issue with its scope resolved, whose turn it is, is due at once, for its product's release worker, on one
    machine: it takes the cut's lock (`HarnessLoop.CutOf`), so it never runs beside the day's cut, a red's or a
    rehearsal, and the issue's own story lock for the job's life. The job is the cut's, with these differences:
    a version is cut even with nothing new under the product's `Paths` (a preview with nothing new says so on
    the issue and closes unpublished, free to be armed again); a red sends no last green; and where the worker
    `Needs` a check, the cut stands where that check's newest verdict does only if that verdict is on main's
    head, or green on a commit that holds every scope story's merge — for a release with no scope, green on a
    commit no older than the one it first asked at, which it says once on the issue. Else (an older green, a red
    behind the head) the job asks for the check on main's head (status `harness/suite/{check}/asked`), which
    makes the check due at once whatever its schedule, and the release waits for its green
    (`release #N (title) waits for its Integration check: ...`); a red on main's head holds it until main moves. A
    commit where the product's own suite went red is never cut again, though the check stands green on it: the
    release waits for the red's fix on main, then asks the check on the head that holds it, at once. A machine that cannot ship
    presses the workflow with `tested_sha` and, for a version, `version` (`1.3.0`). A cut that published or
    pressed its workflow leaves the product's cut mark, so the day's cut of that round cuts nothing again.
    A fix (third number above 0) is cut from its line's branch and never from main: at that branch's tip (the
    branch made at the line's newest tag where the line has none), with no day's branch opened, the whole suite
    run there whatever verdict stands, and no status left by it — the line's verdict is no mark of main's suite,
    and the fix leaves no cut mark, so the day's cut of main is still due. Where the worker `Needs` a check,
    nothing is asked of main and the check's verdict there holds no fix, in the plan or in the job: that check's suite runs on the line's tip inside the job, after the product's own
    (a check no worker of the machine runs is said on the issue, `hand`). The fix follows its line's newest
    version under it: what it carries is counted from that tag, and where this machine publishes the release
    page its notes start there (`previous_tag_name`). A release this machine publishes under the product's highest
    version — a fix of an older line — is sent as not the repository's latest (`make_latest: false`). The workflow is pressed on the default branch as ever,
    with a `tested_sha` that is the line's tip, a commit main does not hold. A cut from main follows the newest
    release that is no fix on a line's branch main does not hold. Nor does a fix ship a red of main's it does
    not hold: a red's fix merged on main is shipped by a release published since only if that release is cut
    from main, or its tag holds the fix. Before anything runs the cut reads
    the stories of its scope, open and closed: one whose work merged and is in no merge into a line's branch the
    tip holds — built on main before it took the milestone, worked again on main since its merge into the line, or in another repository — stops it, said on the issue with
    the story and where its work merged, `hand`; a fix is never published without a story its milestone still holds. A story
    that ended with no PR is read the same way: the tip holds the commits its analysis named, by sha or as the same
    change under another (`git cherry`), or the story is named and the cut stops — this release's own red a hand resolved aside, which the suite judges. An analysis ends such a story
    `done` only where the line's branch holds the commits it names — which may be commits of that branch alone, main holding none of them — or a merge of the story: one whose fix is on main alone
    is refused (`DoneOffItsLine`) and goes to the builder, who brings main's commit to the line by the story's PR; main
    already holds it, and the carry settles as held. A fix is cut only from a branch that holds its
    line's newest version: where a version of the line was published from another commit, the release is said
    and takes `hand`, naming that tag.
    Once a product has a line's branch, only a release issue that names its version publishes it. A cut no
    version was asked for — the day's cut, a red's cut of its day's branch, the last green sent after a red —
    still runs its suite and mends its red, and publishes nothing, numbers nothing and presses no workflow; its
    outcome says so (`nothing is published: {Product} has a line's branch ...`), and the plan's notes say it on
    every pass with the branches, as the code host lists them (`{Product} has a line's branch (...): only a
    release issue that names its version publishes {Product} ...`). An issue with no version, a
    preview, is not cut there either: said once, `hand`. What main holds is released by an issue that names
    its version, which waits for the fixes main still lacks.
  - **The issue is the release's log and its stage says where it is.** When the cut starts the job moves it to
    In-Progress and says the version (or a preview), the commit, what the default branch — for a fix, its
    line's branch (`LineBeyond`) — carries beyond the
    scope since the last release (numbers, and titles fenced) and the epics half done. A red its suite finds, where
    the cut is from the default branch, is hung from it and named on it, and worked at once as any cut's red; the issue stays open and In-Progress,
    and while that red is open the release is planned by no pass on its own (`release #N (title) waits for its
    red #R`): the red's job takes it to its cut, and the suite is not run again beside a red that waits.
    A red left under `hand` or `stalled` puts the same hold on the issue, said once, and the issue keeps its
    stage. While the issue wears `hand` or `ruling` its red is still mended to the default branch's green, but
    nothing is cut, said once; with the hold lifted the release is cut again from the default branch. The same
    where the red's job finds the issue cannot be cut as it asks — a pair it refuses, or one that asks for
    something else than its analysis read, which goes back to Analyze —: the red is mended and nothing is cut,
    so what the default branch holds is never published under an automatic number in the release's place. A
    story that joins the release while its red is being mended is not waited for: the red's job cuts the
    release once its red is green. A red
    whose release another job holds waits for it, and so does one whose release pressed its workflow and
    still waits for the version: nothing is pressed beside a press. The red's job watches that press as the
    issue's own job would: the version out publishes the issue, and none within `PublishMinutes` is said on
    the issue, which takes `hand`.
    A fix's red is found on its line's branch: it is no red of main's and the release job mends nothing. The job
    files a `bug` story for it (`LineRedTitle`, one per commit the suite went red at), born wearing the fix's
    milestone — which is what makes it the fix's: in its scope, built on the line's branch and carried to main
    —, in Analyze, hung from the issue where the board takes the link and named on it (`LineRed`); the release
    — In-Progress, with no hold — is cut again once that story's PR into the line is merged (*A fix's stories*). A cut that comes back red to a commit
    whose red already wears the milestone — the story resolved or closed by a hand, the branch where it was —
    files no second story: said once, `hand`. What QA finds in a fix goes by the same rule: a story hung from
    the fix's release issue is the fix's — built on its line, carried, waited for by its cut — when it wears
    the fix's milestone; hung there with none it is built on the default branch and is no scope, which the
    plan's notes say (*Scope and arming*).
    On publishing — from this machine at once, or once the
    workflow it pressed brought the version out (below) — the job says the tag and the stories it carries; then
    every open story that wears its milestone and whose merge is not in the cut loses the milestone and is named
    (`Not in this version: #a`) — a step the board refuses is logged and leaves the version published as said —,
    and last the issue moves to QA, open;
    a preview whose cut carries no story, with nothing hung from it, has nothing to walk and closes at once.
    An issue that says it published and still stands In-Progress has steps left: the next pass gives it to
    the release job whatever it wears or waits for, which does each step after the word again.
    The published word carries the commit of the cut (`harness:release-cut`), by which the walk of a tag finds
    the preview it is the cut of, the tag, and the milestone the issue wore (`harness:release-tag`,
    `harness:release-milestone`), which the word of a press records too. From its cut on the release goes
    by those, whatever the issue wears and however the milestone is titled since: the version that
    publishes, the stories that leave the milestone, the walk's stamp, and the milestone that closes with
    the issue. A cut this machine made and stopped before saying is finished by the next
    job: where the tag of the issue's version stands on the commit the issue said its cut started at, or on
    one grown from it — for a preview, the product's newest tag on that very commit —, the job publishes the
    release's page where it is missing, says the word and moves the issue; it refuses no tag that is the
    issue's own and numbers no preview twice. A machine of that worker that cannot publish (no registry token)
    leaves it to one that can: it refuses nothing, and its outcome names what the machine lacks (`... stands at
    {sha} with nothing said — its page and its word are left to a machine that publishes {product}'s cut`); past
    the worker's `PublishMinutes` since the cut started with none that can having taken it, the issue says so
    once (`ReleaseStands`, `harness:release-stands:<tag>`). One armed again after it published is never cut again: said once, `hand`.
  - **Where a workflow cuts** (the worker's `Workflow`), pressing it publishes nothing yet. The job says the
    press on the issue before it presses (`HarnessTexts.ReleaseDispatched`; `harness:release-dispatched`
    with the commit, the version asked of the workflow and the release the product stood at), so a job that
    dies between the two never presses twice, and the issue stays In-Progress: its branch is cut, so the
    building of a later version goes on, and a release that waits for it to publish still waits. It publishes
    when the code host shows the version: the release tagged as the version asked for, among the releases
    the pass already reads; for a preview the workflow numbers, the first release of the product since the
    press whose tag holds the commit pressed at, asked of the code host once for each such release. Then the
    release job takes the issue again, whatever holds it, and says it published as above — once, under the
    issue's lock, whichever machine finds it. Until then no job takes it (`release #N (title) waits for
    {workflow} to bring its version out`). When no version is out `PublishMinutes` after the press (the
    Release worker's; an hour with none), the issue says so once, naming the workflow
    (`HarnessTexts.ReleaseOverdue`), and takes `hand`; a press the code host refuses is said at once
    (`ReleaseNotPressed`) and held the same way. A version that comes out later still publishes, and that
    `hand` goes; `hand` taken off with no version out presses the workflow again, its wait counted anew — at the commit
    first pressed, where the product's tag already stands there with no release: that run stopped halfway,
    and the workflow finishes it.
  - **The stamp** (`ShipJob`). While `Board:ReleaseLabel` is set a milestone is a plan as well as a stamp,
    and the walk of a tag writes over none that is open. A story the commits of the range only name is
    stamped when it has landed (closed, or in `Stages.Landed`), is this product's or no product's, and wears
    no milestone: an open story merely named is left where it stands, and another product's waits for its
    own cut. A Merged story the tag holds, which moves to Released, is stamped when it wears no milestone or
    a closed one — another cut's stamp, and it ships now —; one that wears an open milestone keeps it, and
    where that is not this cut's it is named in the walk's outcome and, for an issue's release, on the issue
    (`HarnessTexts.ReleaseKept`). The stamp of a tag an open release issue published — the issue whose
    published word names the tag, or whose press asked for the tag's version where the tag is walked before that
    word, else the one whose milestone names the tag's version — is the milestone
    its cut recorded, else the one it wears, by its number and whatever its title, which stays open until
    the issue closes: what says the tag was walked is the walk's word on the issue
    (`HarnessTexts.ReleaseStamped`, `harness:release-stamped`), said once with the tag and that milestone. Any other cut — the day's, a preview's — stamps the milestone
    titled as its tag, closed once walked; a preview whose cut the tag holds — the commit it published at, or
    pressed its workflow at; for one a machine cuts that died before its word, the tag standing on the commit it
    said its cut started at — is told the walk and
    the tag (`HarnessTexts.ReleasePreviewStamped`, `harness:release-tag`), and waits for the stories that wear
    that milestone. A story fixed on a line wears its fix's milestone, and these rules keep it there: the walk
    of a later version, which names it by its carry, stamps nothing over it; one that holds the carry and is
    walked before the fix moves the story to Released and leaves it in that open milestone, named as kept.
  - **What a blocker holds**, while `Board:ReleaseLabel` is set. A blocker linked to an epic (a parent, a
    grandparent…) and not yet resolved holds the building of everything under it — a release that blocks
    counts for this once its cut started (In-Progress) or it published —; a blocker that itself hangs from
    the blocked epic is part of it and holds none of its stories. A blocker linked to a release issue holds
    its cut alone: the cut is of the default branch whole, so the release waits for it, and its milestone's
    stories are built meanwhile. But a release issue blocked by another release issue goes on that one's
    branch: no builder starts a story of its milestone until that release has started its cut or published
    (`#N waits: its release #R is blocked by the release #B, which has not cut its branch`). And with no
    link at all, a story standing in a version's milestone waits for every open
    milestone of the same product that opens an earlier line (`X.Y.0`) and whose release has neither started its cut nor
    published, the one nobody created a release issue for included: a later
    version is not coded until every earlier line has cut (`#N waits: its release #R is blocked by
    #M (1.3.0 has not cut its branch)`), and the note of an earlier one that was never sent says so (`... is
    blocked by the milestone `shop/v1.3` (1.3.0 has not cut its branch: nobody has created its release issue)`). A fix release (third number above 0) holds no other
    line. Where the product's releases are walked before their version (`Ring`, below) its line's branch is there from the first
    build, and what lands on it goes out in that version: a story of a later patch waits until every lower version of its line with an open
    milestone is published (`#N waits: its release #R is a later patch of a line whose 1.3.0 (#M) is not published yet`). What a
    release with a build out holds waits for none of this. Open issues that wait for each other in a circle, by any of
    these waits together, are one note of the plan (`a ring of waits: #4 waits for #8, #8 waits for #4 — none of them can
    start until a person takes one of these waits off`, `ReleaseIssues.Circles`), and none of them has its own. The
    `blocked` label says nothing here, only the links. Only a story's start is held: its analysis takes it, a
    round on its open PR goes on, and a bug, the andon's own work, a red, what hangs from a red and the carry
    of a fix its line already holds are never held. Under an epic the note names both: `#N waits: its epic #E is blocked by #B`. A release's stories,
    however deep, are ordered and tiered with the epics' (`epic`) from its first one.
  - **A release walked before its version** (a product with a `Ring`; with none, everything above is all there
    is). Its cut publishes a **build** of the version and not the version: `shop/v1.3.0-rc.1`, the next `rc` of
    its tags, on its workflow or its machine as any cut, and as a pre-release, which no reader takes for the
    product's newest version nor for a release of it. The issue says it with its commit (`HarnessTexts.ReleaseBuilt`,
    `harness:release-built {tag} {sha}`) and stays In-Progress; the line's branch is born there when the version
    opens its line, before that word, so what comes later is built on it. A job that stopped between the tag and
    the word is finished by the next one. Only a release issue publishes such a product: the day's cut, a red's
    cut and the last green run their suite and publish nothing, and one whose Release worker cuts packages, or
    another repository, is refused at the start. `Ring.Needs` (`Repository`, `Version`) is the least a build
    carries of a pinned repository to be put on a ring: a commit that pins less is refused before anything is
    published, with `hand`. A story that joins a release whose build is out goes in its next build and sends it back to no
    analysis. An issue closed unpublished leaves its milestone open and its ring goes; another one asked for the same version numbers its
    builds on from there, the first cut from the default branch, and the line's branch the first issue left goes to that build where it is
    a fast-forward, never forced. One that holds a commit the build does not stands where it is, and the release waits for a hand, with
    `hand` and both tips named, before anything more is cut or published.
    - **The rule**: a version is published only at a build in which every open story of the product, read from the commits it
      carries since the last version the product published under it and whatever milestone each wears or none, was walked and closed.
      The build's ship and the version's own job read it the same way (`BuildCarries`), by the prefix of the product's tags: a merged PR of the story the build
      holds, whole or in part — a story's by its title, its branch, or a line of its own in its description, `Story: #N` or `Story: key#N` (in a pinned repository by the key alone), which links it here and nowhere else —, a commit its analysis named, or a commit that says it is of it — titled for it, with its number alone in
      parentheses (`(#N)`, bare where the board's key is the repository's name, else `(key#N)`), in a `* ` line of a squash, or on a line of its own —,
      which counts whatever the last version held of the story. A PR merged into another PR's branch counts by that one's merge, whatever story that one is of. A story
      with stories of its own counts by its own PRs and commits as well as by them. A mention carries only a landed story with none of
      these. A revert takes nothing out: the commits are in the build, nothing says the revert was the whole of it, and the story goes out by being walked or closed.
      A story of another product alone is out, and one of two products or of none is in;
      a red goes by the build's own green suite, and a `walk-on-test` story is walked after the version (below).
    - **What cannot be told holds the version too**: a commit git does not read once it was asked of the remote (only `merge-base`'s 1 is a no), a pin's file that is not there
      or does not match, a pinned repository that does not know the reference or the commit (`IRepository.Reaches`), a PR merged into a branch of
      no story that no PR merged since, a landed story no PR links to and no commit names, one being built that a commit mentions where no PR of it came in since the last version, and a code host that
      does not answer. The issue says it once for the same stories at the same build, a line for each with why and what settles it
      (`HarnessTexts.BuildUnsure`, `harness:build-unsure {tag} {stories}`), nothing is published, and the version's job asks it all again. A landed story no PR links to is held until a person
      names its commit — its merged PR titled `{key}#N: …` — or closes it.
    - **What is of no story is said and holds nothing**: a merged PR of the default repository in the build that no title, branch, line of its description,
      commit nor named fix places on a story is listed on the issue once, at the first build that holds it (`HarnessTexts.BuildStrays`, `harness:build-strays {prs}`),
      so a person sees what goes out unwalked. A pinned repository's are not listed: what comes by the pin is there as the bump. The version's
      job asks last, right before it publishes: a story it finds that no build's ship named is said on the issue
      (`HarnessTexts.BuildHolds`), walked from there on, and the version waits. A story in progress whose first PR is already in the build holds it until it closes. One no worker takes from where it stands (Backlog, no column, a story with stories of its own
      that has not landed) is said on the issue once (`HarnessTexts.BuildWaits`, `harness:build-waits {story}`): a person puts it in Released to have it walked, or closes it.
    - **What it is** is read from the crew's words on its issue and from nothing in memory (`ReleaseRun`): a
      harness that starts goes on from the word the last one left. A build counts for the version it is of: with the
      milestone changed after one, that build is no longer this release's, said once on the issue
      (`HarnessTexts.ReleaseOther`, `harness:release-other {tag}`). Its ring goes, no version is published from it, and
      what the issue asks for now starts with a build of its own, cut from the default branch as any first one. A version
      that was tagged at such a build and not said yet is still said and stamped by the milestone the build was cut under, unless
      another release issue built that version.
    - **Moved by a hand** out of Ready and In-Progress with a build out, no release job takes it: the plan's notes say
      where it stands, its ring stays with its age, and nothing moves it back.
    - **Turning it on**: every machine of the fleet runs a version that knows `Ring` first, and only then is the
      setting written, on all of them. A harness with no `Ring` for the product leaves alone a release whose issue says
      a build (`harness:release-built`, or a press for one), and notes it, since it would publish the version at a commit
      nobody walked: in Ready as in In-Progress, so it holds no place of the product's worker, though a higher version still waits for it to publish; it still walks that release's stories on the test tenant and builds them on the default branch.
      One in Ready whose thread does not read is left alone the same for that pass, with a note, and the pass goes on.
    - **Its ship** (`ShipJob` on the build's tag, by whichever harness takes the `Ship` item while the issue does
      not say it) is the stamp of a version's with these differences: what went in is this release's to walk, so a
      landed story with no milestone is given the release's and a held one that wears a milestone of no version (a
      sprint's, or another version's) keeps it and is this release's by the ship's word, said on the issue
      (`HarnessTexts.BuildKept`) where it is another version's; another product's is neither. One that two releases' builds carry
      is walked with the one its milestone names, and the other waits for that walk. It closes nothing, and says the stories it brought
      (`harness:build-shipped {tag} {stories}`). `ReleaseIssues.ReleaseOf` answers this release for each.
    - **Its ring** (`ReleaseRings`, once a pass, by whichever harness of the fleet takes the issue's lock). `Mode: Own`:
      Ops is asked to make it at the build, with `hotfix` when the version is a patch, whose ring lives beside the
      product's open release: that needs an Ops that reads the field, and one that does not refuses it while the other ring
      lives (`ReleaseRingLives`), which is waited for. `Mode: None`: Ops is asked to update the product's test ring, one release of the
      product at a time; once it is said up there, a hand that moves the test tenant to another build is not noticed. `Ring.Url`: a hand keeps it, and Ops is asked nothing. The ask is said
      (`harness:ring-asked {tag}`), and the ring (`harness:ring {url} {tag}`) on Ops' `Done` alone: a build that runs
      and whose records do not arrive is not up, and the ring still takes the next build and its removal. The issue's words and Ops' answers are read again under the lock
      before anything is asked or said, so a word that was not written is written by the next pass and nothing is
      asked for twice. Any login of the fleet that says the ring is up says it for all: no harness updates it, removes it nor holds it
      as one that is not. The address is another matter, since the walker's user and password go there: a harness goes by its own
      login's word alone, so where only another login said it, it takes no walk of the release until it has read the address
      from Ops and said its own.
    - **What it waits for and what it does not.** Ops silent, a 5xx or a 401: a note in the plan, and that ring
      asked of again later, the others not held by it. A rule of Ops that ends by itself (another ring in its place, a server with no room, another act on
      it) and a test environment where another release is walked: the same. Two hours (`ReleaseRings.Long`) after the
      issue's last word of its builds and its ring, one still not up is said there once, with what it waits for
      (`HarnessTexts.RingWaits`, `harness:ring-waits`) and no `hand`, since it ends by itself; it is said again only once the ring was up in between. The time the release was held counts for none of these waits: they start again when the last hold comes off. A ring not up
      `Harness:Ops:Rings:Minutes` (60) after it was asked for, one that failed twice at a build — the first time it is
      said (`harness:ring-failed`), and a failed make is removed and made anew; a failure at another build counts for none
      of this one —, one Ops says is up at an address the `Ring` does not allow, and one Ops refuses by any other rule: said
      once with Ops' reason (`harness:ring-held`), with `hand`, and asked for again once `hand` is lifted. A ring a
      person took down in Ops, or is taking down, is said the same way (`HarnessTexts.RingTaken`) and made again
      only once `hand` is lifted; taken down while the release already waits for a hand, it is made again with no second
      word. The label goes before the word: where a harness stops between the two, the pass after it is lifted says it.
      A ring that is removed to be made anew — it failed, or runs a version the milestone named before — is said so
      (`harness:ring-anew`) and its removal asked for again every ten minutes where it fails, a hand's past the same `Minutes`. A held release keeps its ring; the plan's note says how long ago each was asked for.
    - **Its removal** is a pass's too, for a ring that no open release wants: whoever closed the issue, or deleted it.
      The ring is on record from before it is asked for until Ops says it is gone, as a lock named
      `ring-{product}-{issue}` that no job holds and no sweep releases. The issue says it is removed
      (`harness:ring-gone`) before Ops is asked, which is what tells it from a person's removal. A removal that fails is asked for again
      after ten minutes, and then as long after as it has been failing, up to four hours (`ReleaseRings.Rarely`); two hours after the ring was said gone the issue,
      closed or not, says once that it stays (`HarnessTexts.RingStays`, `harness:ring-stays`). It waits for a walk that runs there, as an update does, and neither for longer than `ReleaseRings.Long`
      since this harness saw that very walk, of any story a build of the release brought: one that hangs keeps no ring. Taking `Ring` off every product leaves what lives: with nothing configured no pass reads
      the records, so close its releases first, or take the rings down in Ops; a record left behind is let go by
      an analyst's `unlock ring-{product}-{issue}`, on any machine, whose answer names the ring that may still be living in Ops, or by deleting that lock's ref in the repository.
    - **Its next builds.** From its first build on a release is its line's: a story its milestone places is built on
      the line's branch and carried to the default one, as a fix's (*A fix's stories*), a new one and one the walk
      sent back alike. Once everything it holds landed and some of it after the build (it stands Merged), or all of it
      is walked and the branch holds a commit the last build does not, whoever closed the story it is of, the
      release job takes the issue again and publishes the next `rc` at that branch's tip, the whole suite and the
      check it needs run there; its red is a story of the release. Nothing of the default branch holds it, nor does an
      earlier line's fix owed to that branch. A story that landed anywhere else, or a branch that does not hold the build
      before, is refused with `hand`: nothing is left out in silence. The words name the ways out there are: a PR into the line's branch; for a story no build carries, leaving
      the milestone; for one a build carries, whatever milestone it wears, a person closing it. The next build's ship moves and names only what it brings,
      and only that is walked again. The ring goes to it once no walk of the release's stories runs, and
      from the build's word until the ring runs it no walk starts there.
    - **A preview** (an issue with no milestone) is a build of the next version, `shop/v1.4.0-preview.{issue}`,
      whatever lines the product has. It gets a ring, is walked by whoever asked for it, publishes no version and
      brings nothing to the board; closing its issue removes its ring. A product of `Mode: None` has no ring to give one: it is refused.
    - **Its version.** Once every story it holds is walked and closed, the ones its build brought with no milestone
      or a sprint's included, two things follow, neither waiting for the other. Its ring of its own is removed;
      a story that enters the release after that asks for none at a build it is not in: the ring comes with the next
      `rc`. And the release job publishes the version, `shop/v1.3.0`, at the last build's commit, unless the line's
      branch holds one past it, which the next `rc` brings first: no suite runs again,
      and the workflow or the machine **builds that commit once more** under the version's number — the same source as
      what was walked, not the same image. From its word on (`harness:release-published`) all is a version's as above:
      the issue waits in QA, its ship stamps, the pass closes the issue and its milestone. A fix merged into an earlier
      line after the release's first build is in no build of it: said once with `hand` before the version
      (`ReleaseWithout`, `harness:release-without {story}`), which publishes without it once the label is lifted.
    - **What only the test tenant proves**, a story with `walk-on-test` of a product with rings of its own, is walked
      last: it holds neither the ring nor the version, and does hold the close. Its walk waits for the product's test
      tenant to run a build that holds it, or its carry, and that tenant takes no pre-release: that is the version, or
      a later one. One its walk sends back is fixed as any published version's story. A preview has none, and nothing
      of it reaches the test tenant. A product of `Mode: None` makes no difference of the label, and needs a tenant
      that says which build it runs (`Live.Header`): one read at its newest tag would never show a build.
  - **Limits.** A release issue is for a product released from the default repository: one whose Release worker
    names a `Repository`, or that no Release worker of the fleet cuts (a worker's `Product` is the product's
    name in `Harness:Products`), is said in the plan's notes and never cut. A milestone is one repository's: a
    story of another repository is in a release's scope only as its blocker. A parent or a blocker in another
    repository is matched by its number alone, as everywhere in the Harness: the board reads the issues of one
    repository.
- **No state of its own.** A verdict lives on what it judged: the gate, a product's suite, the day's
  cut, a rehearsal tried and the QA drain are commit statuses on main (`harness/gate`, `harness/suite/{product}`, `harness/cut/{product}`, `harness/rehearsal/{product}`, ...); a cut at work is held by `harness/cut/{product}/held`, renewed while it runs and let go with its verdict (or when it throws), and it lapses when a dead harness stops renewing it (`Markers.ClaimLapse`); what makes a cut one harness's across the fleet is a lock taken before it starts, a ref the code host creates atomically (`refs/locks/{key}-release-{product}`, `HarnessLoop.CutOf`; a pin's first gate takes `{key}-pin-{pr}` the same way): a planned cut, a red's and a hand's all take it, so any machine whose Release workers are on may cut, two never cut one product at once, and under the lock a planned cut reads again whether its round was already tried; a lock whose machine no longer runs that cut, or one its harness has not renewed for three beats, is swept;
  a dead voyage, an analysis without a verdict and a broken job are comments with a marker on the
  story. A gate or review marker on a PR, and a voyage, analysis-died, broke, unlinked or QA-bug marker on a story, counts only as a whole HTML comment on its own line, written
  by the login the harness runs as or by one listed in `Harness:MarkerAuthors` (the fleet's logins,
  the same list on every harness, empty by default). A seat's words never carry a marker of their own: every ending file a
  builder writes, the bodies, comments and rulings an analyst writes (its parts' and its root's included, and its `tests.txt`), and the report a walker writes lose any story marker
  (`harness:fix`, `harness:tests`, `harness:root`, `harness:main-red`, `harness:voyage-from`, `harness:turn-from`, `harness:asked`, `harness:dead-stalled`, `harness:sailed`) before they are posted, and the builder's `pr.md` any gate or review marker too.
  A builder's dossier is cut at its last turn. Every comment, and the description of a PR it opens, that
  carries a builder's words says when that turn started (`harness:turn-from:<epoch seconds>`, the harness's
  own, so a foreign author's text that carries it or the builder's signature is no turn); a builder's
  question also says `harness:asked`. A turn said before the mark is known by the builder's signature on a
  line of its own, and dated by its comment; a voyage that died left no words and is no turn. From the newest
  turn's start on, `story.md` and `prs.md` carry every comment in full, and before it too what still binds the
  builder: a person's own words (a trusted author's that neither a seat nor the harness signed or marked, an
  answer relayed from Ops among them), the analyst's, a builder's question, the builder's own last comment on
  each thread, the newest QA bug report while no PR of the story merged after it, and the reviewer's findings
  and the gate's red at the open PR's head. Every other comment is one line (its date, its author and its
  first line with words, cut at 200 characters, fenced as its whole text would be), and a merged PR is its
  title, number, date and files; their whole text is in `earlier.md`, beside them, which the dossier names. A
  builder with no turn on the story reads every comment whole. The reviewer's, the walker's and the analyst's
  dossiers carry every comment whole (`StoryDossier.WriteStory`, `WritePrs`; the builder's, `WriteTurn`).
  The dossier a seat reads lays a comment or PR note by any other login fenced and labelled untrusted; the
  logins whose words reach it as the crew's are the harness's own, `Harness:MarkerAuthors` and `Harness:TrustedAuthors`
  (the owners and the crew, empty by default). A crew post signed by a seat that reads such text (a reviewer, a walker, an analyst) is
  fenced under its own line, `SEAT TEXT`, as a claim to check against the tree. It leaves out a packed failure set (`harness:main-red`,
  `harness:gate:failed`): the words beside it name the failures. Under an open PR it says why its head is not green where no
  gate verdict does: the head does not merge with the default branch, or the CI that runs outside the harness is
  red there — its failed jobs and steps and failed tests (else build errors), the first 30 of each, and the last 40
  non-empty lines of the first three failed jobs' logs, each cut where its failed step closes, fenced as data. A Watch story (its `telemetry` label, or the fingerprint its body carries) is laid in the dossier with its title fenced as data and its body under a line naming the log text it quotes as data (its criteria stay the seat's work; the analyst's `original.md` fences whole a body the watch filed unfenced), and the
  watch files it in Analyze, never Ready.
  Every harness on the board reads the same: main's `harness/gate` mark written `pending` holds that head from
  a second gate on any harness for twice the longest `Minutes` among that harness's own Main
  workers plus an hour (a fleet whose harnesses set different `Minutes` holds as long as the
  shortest of them); past that (a harness
  that died leaves it pending) another harness judges the head again. Its verdict there, green or red, holds the head
  for every harness: a red is judged once for the fleet, and what it found is read off the red-main story; so a red is
  reported before its head is marked, and a report that breaks leaves the head `pending` for another harness to gate past that hold. A red by the clock
  (main's gate out of its time, which may be the machine's own slowness) is reported and not marked: its head stays `pending` and is gated again past that hold. What stays on the machine is its job history
  (`jobs.json`, each job for `JobHistory.Keep`: what a day's cap and a week's reading need), the logs under the work
  root (a job's and the harness's own, swept on the first line of each day, or once `LogDays` changes, when older than it),
  its count of them, the work the protected-paths screen refused (`ProtectedPaths`), and what a hand or
  the provider set (`state.json`: the pause, take-new when a hand set it and when, what each last took from Ops, an unexpired quota wall),
  which a restart keeps. A state file that is zero-length or torn is
  moved aside as `<name>.bad-<time>` with a log line and the state starts empty; every write goes to a
  temp file moved over the original, and a write the disk refuses deletes its temp file and leaves the
  original as it was, while the harness keeps in memory what it meant to write (a job's end still ends) and
  drops a start it released. At the first board read the log names each In-Progress story no job holds.
- **A red says what each failed test said** (`Jobs/GateJob.Detail.cs`). Under its names, the red of a release suite,
  of a PR's gate and of main's gate carries one entry per failed test: its error message (Playwright's call log
  included) and the stack lines inside the checkout, with the checkout's path taken out — at most 20 message lines
  and 5 frames a test, 10 tests (the rest counted on one line, named above) and 12,000 characters, in a fence longer
  than any backtick run inside. A run cut to its tail keeps those of the first tests that failed from the evicted head
  (`GateJob.Keeper`), as it keeps their names. No entry line reads as a runner's `Failed <name>` or opens a
  harness marker, so the names the fix's run, the triage and main's comparison read back stay the names block's.
  The heading is `HarnessTexts.RedDetail`; `{detail}` in `SuiteRed` and `MainRed` places it, and a machine's
  override of either without it carries no entries.
- **A release suite out of time says so** (`HarnessTexts.SuiteOutOfTime`). One that passed its `Minutes` with nothing red
  — no failed test, build error or failed test project — still files the product's red story, once, and leaves the head's
  suite red, so it is not run again there. The story names the test projects that started and did not finish
  (`GateJob.UnfinishedOf`), what was green and the run's last lines; no unfinished project reads as a failed test, so the
  fix's run is the whole suite. With anything red it is told as any red.
- **main's red** files, or comments on, the one open red-main story of its own, its report carrying every failure the
  gate found (`harness:main-red:<sha>:<set>`, packed; none when the set is empty (a run that timed out, or a red
  no failure line names) or too long for a comment, and then a PR's red is its own): titled
  `HarnessTexts.MainRedTitle` then `: `, filed by the harness's login or one of `MarkerAuthors`, and
  not routed by its area labels to another repository. A story merely named like one (a hand's, or
  another repository's) is never commented, moved or closed by the gate; with only such a story open,
  a red files the gate's own in Ready. A red at a head main has left behind, with a later head's gate green
  since (the marks, read again when the run ends), files nothing and says nothing on a story: the head
  is marked red alone, and the job's ending backs off no later gate of main. The merge of its fix on the
  judged head is the only evidence of the fix: a red at a head that does not hold the story's newest
  merge (a gate that started before it) leaves a landed story in its column, and its comment says
  so (`HarnessTexts.MainRedWithoutFix`); while no gate verdict sits on a head that holds it Develop
  does not take it. The first green gate of such a head closes the story: its comment
  (`HarnessTexts.MainRedFixed`), the `Closed` column, the issue closed. A close that breaks partway fails the
  gate's job (`could not close #N`) and the next green gate finishes it, without saying the comment a second time for the same merge; a voyage on a story closed
  under it pushes nothing and says nothing, and keeps the quota wall its seat met.
- **The count** (`Lanes/JobStats.cs`, `stats.json` beside the history): each job that ends adds to its
  role's tally in its hour (kept two days) and its day (ninety, on the machine's clock), its time and
  its wait in a histogram, so the status page and `GET /api/harness/stats?range=24h|7d|30d` read
  small sums and never walk the jobs. A job that found nothing to do, met the quota wall or ended on the
  provider (its limit or a 5xx), or on a failed shared step, is not counted; a PR the reviewer lands closes its story's lead time (first job to merged).
- **Locks** are the board's labels plus a story lock (a git ref per story on GitHub), created
  atomically, so any number of harnesses can share one board. A harness renews its running jobs' locks, a story's and
  a cut's, every `Markers.ClaimBeat` on a timer of its own (`HarnessLoop.KeepLocks`), so a pass the code host or a
  long plan holds never lets a live job's lock lapse; a sweep releases its own machine's locks no job of its run
  holds, and another machine's once it went `Markers.ClaimLapse` (three beats) unrenewed, the lapse a cut's claim
  has (`HarnessLoop.Lapsed`): that machine's harness stopped, crashed or slept, and its story returns to the queue.
  A renewal or a release reads the lock again right before it writes (`RefLock`): one another harness swept and took
  since the first read is left as it is, and the call answers false. A 5xx is the provider's failure: the renewal is
  tried at the next beat and the sweep's release at the next pass.
  A renewal that finds the lock no longer its job's stops that job (`JobContext.Lost`): it pushes nothing, rescue
  ref included, puts nothing back on the board and lets go of no lock, as the story or the cut is another
  harness's now.
- **A slot is kept for what it last built** (`Lanes/Workspace.cs`, `HarnessLoop.SlotOf`). A slot is never wiped, so its
  `bin` and `obj` serve the next build only as far as that build is near the last one there. A builder keeps its
  story's slot, and that story's gate runs in it, going straight to the PR's head (`Workspace.Prepare` with a commit)
  and merging main on top, so only what main brought is new. Main's own builds (its gate, a cut and its suite, the
  integration run) keep a slot that follows main, and a second one when two run at once; a gate of a PR no builder made
  on the machine runs on main's, its branch on top. Anything else is a guest of whichever slot nobody keeps, or the
  one left alone the longest. What each slot is kept for is in `slots.json` under the work root, read again at the start.
- **A job's processes die with the harness** (`Lanes/ProcessGroup.cs`): a restart never leaves a
  build writing in a slot the next job is handed. On Windows that is a job object; off Windows
  there is none, and the guarantee is the service unit's `KillMode=control-group` (systemd's
  default), set in the unit file that runs the harness: the unit's stop kills every process in
  its cgroup. A child whose group join fails is killed at once.
- **A job's processes die with its command** (`Shell.Run`): each runs in a session of its own on Linux
  (`setsid`) and a nested job object on Windows, and what is left there when the command exits or times out
  is killed before the output is drained, so a test host or app host never outlives the job in the slot the
  next one reuses. A seat's sessions are read while it runs and killed as its own user; sessions still alive
  afterwards (a sudoers rule that does not allow `pkill`) raise a `WorkspaceFault`, and the slot is held back until the host restarts.
  `Shell.Git`, `Shell.GitOut` and `JobContext.Prepare` take the job's token; the release's `--delete` push has a timeout.
- **A process's output** goes to the job log line by line as it comes; the caller gets the last
  `Shell.TailChars` characters, preceded by the cut-off lines a caller's `keep` accepts (the gate's
  failure lines, the agent's quota signals). Its stdin is written inside the same timeout window, so a child
  that never reads it is killed with its tree.
  A log that cannot be written (a full disk) costs the log alone: the run goes on with no further write to it, its
  result names the fault (`ShellResult.LogFault`) and the harness's own log says it once for the run.
- **What pauses the harness and what stalls a story**: a step every job shares (the mirror's clone, config and
  fetch, `Workspace.PrepareAt`) fails the same for every job, so its failure is the harness's: the job ends
  as a `SharedStepException`, the harness pauses itself with `<step> failed: <error>` as the status's
  reason, and nothing is said on any story and the stats do not count the job. A work root that refuses the write of
  a job's start (`jobs.json` on a full disk) is such a step too (`HarnessLoop.WorkRootWrite`): the job never sails, its
  locks and slot are given back, the story stays where it was, the pass starts nothing more, and rewriting `jobs.json` is
  the step every pass runs again. Its run's result is `shared` (`/jobs`, the pill, `harness.jobs{outcome=shared}`);
  its lock label and lock come off and a Dev with no PR goes back to Ready. A job that meets it while the host
  stops ends as `stopped`, and pauses nothing. The pause is no hand's: every pass starts by running the step again and the first
  that succeeds lifts it, with nothing to clean; a hand's pause (`POST pause`) is never lifted that way,
  a restart forgets the pause, and one draining for a restart is not lifted. A restart's drain does not stop the line: it lasts as long as the jobs running when it was asked may (each has its own limit), and until then the harness still starts what is due to end before them (a gate, a review), never a job that would outlast them; `Within` (minutes, on the request) is a hand's bound, past which what still runs is cut as on any stop. A restart once asked stands: a resume
  lifts a hand's pause, the shared step's and the quota wall, and the harness still stops when the last job ends. The status names by when it restarts (`restartsBy`: the drain's end, or the bound before it), whoever holds the pause meanwhile, and the status page shows it. A job's own failure (any other exception) still says `harness:broke`
  on its story and the second in a row stalls it.
- **By hand under the work root** (`Harness:WorkRoot`): anything that touches the mirror or a slot runs as the harness's user,
  never as root: a push from a slot writes the mirror's remote-tracking
  refs and reflogs, and root-owned files there make every fetch fail.
- **Modes**: `Debug` reads and plans and starts nothing (the start's `Setup` and browser check still run); `Live` acts. A forced job (`POST runs`) refuses in Debug, while paused, for one that needs an agent inside the quota wall and, for a Develop round, when every free slot fails its browser check, each checked again first.

## How a job ends

Every job ends in one of the endings below (`Jobs/JobEnding.cs`), and `HarnessLoop.Sail` applies what follows from that list alone. *A try* is one of the story's
tries of the day, when the job ran an agent (a worker's `DailyCap`), and one of the crew's jobs in the stats. A hold is the
story's: a job with no story leaves none. *Result* is the word the job history, `/jobs`, the metric and Ops read; the metric says
`ok` for `failed` and `quiet`. A job out of time is one its own clock ended with no failed test; one with a failed test is the story's.

| Ending | Case | Result | What it counts | Until the next try | The hold it leaves |
|---|---|---|---|---|---|
| the story's | done | `ok` | a try, and what its job says on the story: a dead voyage, a death of the analysis, a red of the PR's own | none: the next pass that plans it; a QA walk, the next cut, `QaJob.DoubtRecheck` or its doubt's own hold | what its job put on, and its event's actions (`Worker.On`, else its type's in `WorkerTypes`) |
| the story's | failed | `failed` | a try, and what its job says on the story: a dead voyage, a death of the analysis, a red of the PR's own | none: the next pass that plans it; a QA walk, the next cut, `QaJob.DoubtRecheck` or its doubt's own hold | what its job put on, and its event's actions (`Worker.On`, else its type's in `WorkerTypes`) |
| the story's | broke | `broke` | a try, and a break | `HarnessLoop.Backoff`, its item | `stalled` at the second in a row |
| the machine's | workspace not prepared | `machine` | nothing | `HarnessLoop.Backoff`, every job of its worker on the machine | none |
| the machine's | shared step failed | `shared` | nothing | the harness pauses until a pass runs the step again and it succeeds | none |
| the machine's | gate out of time, machine saturated | `machine` | nothing | `HarnessLoop.Backoff`, its item | none |
| the machine's | no build turn for a voyage | `machine` | nothing | `DevJob.TurnlessHold`, its item | none |
| the machine's | a disk read or write, or a git command, that failed | `machine` | nothing | `HarnessLoop.Backoff`, its item | none |
| the provider's | limit | `provider` | nothing | what it asked, from `HarnessLoop.MinLimitBackoff` to `HarnessLoop.MaxLimitBackoff`, its item and every pass | none |
| the provider's | failure, or a call nobody answered | `provider` | nothing | `HarnessLoop.Backoff`, its item | none |
| the provider's | the agent's quota wall | `quiet` | nothing | the wall's reset, every agent on the machine | none |
| out of time | a PR's gate | `failed`, or `ok` where its outcome is no red | a try | none: the next pass gates it again; a person lifts the hold, at the second in a row | `stalled` held for a person, at the second in a row at the PR's head; none with no story, whose head is red |
| out of time | main's gate | `failed`, or `ok` where its outcome is no red | a try | the head's pending mark lapses, `HarnessLoop.PendingGate` | none |
| out of time | a voyage | `failed`, or `ok` where its outcome is no red | a try, and a dead voyage, unless its PR moved under the round or waits for main | none: the next pass that plans it | `stalled` at the second in a row |
| out of time | an analysis | `failed`, or `ok` where its outcome is no red | a try, and a death of the analysis | none: the next pass that plans it | `stalled` and `ruling` at the second in a row, or the first on a story already stalled |
| out of time | a review | `failed`, or `ok` where its outcome is no red | a try | the analyst's word | `stalled` |
| out of time | a QA walk | `failed`, or `ok` where its outcome is no red | a try | the next cut | none |
| out of time | a release's suite | `failed`, or `ok` where its outcome is no red | a try | a new head, or the red's fix | none |
| nothing to do | nothing to do | `quiet` | nothing | `HarnessLoop.Backoff`, its item | none |
| stopped by a person | stopped by a person | `stopped` | nothing | a person lifts the hold | `hand` |
| stopped with the host | the host's stop | `stopped` | nothing | none: the next pass that plans it | none |
| stopped with the host | its lock went to another harness | `stopped` | nothing | none here: the story is the other harness's | none |

A job that met the quota wall with nothing to do ends as *nothing to do*, and the wall stands. One whose ending breaks as it is applied is
followed as a break and stays recorded as it ended. A shared step that fails while the job is being stopped ends as that stop.

## The live tests

`GitHubLiveTests` (`test/Stack/Harness/NSail.Harness.Tests`) proves on the real GitHub, through the Harness's own classes, the
calls it depends on: a story lock, a label, a commit status, a comment, a sub-issue and its parent, an issue filed with its milestone and labels,
the open milestones and the issues of one, the read of the open issues with each one's milestone and its parent's, a PR's merge and a PR's conflict. It takes
`HARNESS_TEST_GITHUB_TOKEN` and `HARNESS_TEST_GITHUB_REPOSITORY` (`owner/name`, with a file at its root), runs with
`dotnet test test/Stack/Harness/NSail.Harness.Tests --filter "FullyQualifiedName~GitHubLiveTests"`, and is skipped, naming
what is missing, without either. The token needs to read and write that repository's contents, issues, pull requests and commit
statuses. Each test creates its objects under a name of its own (`harness-test-…`) and ends by deleting or closing them, pass or
fail; the commit status, which GitHub never deletes, stays as a `success` under that name. A project's columns stay out: they need
a token with access to the organization's project — and so does the read of the open issues, which asks for each one's project items.

## A host

A host is a plain `WebApplication` that picks its providers and carries its configuration:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddHarness();
builder.Services.AddGitHub(builder.Configuration);
builder.Services.AddClaude(builder.Configuration);
builder.Services.AddOpenObserve(builder.Configuration);
var app = builder.Build();
app.MapHarness();
app.Run();
```

It listens on `127.0.0.1:6190`. Loopback is no boundary (a seat's process reaches it), so
`Api/ControlGate.cs` guards it. A request whose `Host` is not loopback, the host of `PublicUrl` or one of
`Harness:Control:Hosts` is refused (421; the port is not looked at). The routes that drive the harness (`restart`, `pause`, `resume`,
`wake`, `take-new`, `settings`, `runs`) and a job's transcript (`/jobs/{id}`, `/jobs/{id}/log`) need
`Harness:Control:Token` or `TokenFile` (as `Authorization: Bearer` or `X-Harness-Token`; a browser signs in once at `/login`,
which keeps it in a cookie, and refuses an address 429 for the rest of a minute once it has failed five times in it — on loopback every caller is one address, so that minute is everyone's; the token never travels in a URL, which the log would record); with none configured they answer 401. A message route
needs it unless its message carries `[HarnessAccess]` (the Sdk marks the build-turn routes `Lease` and the
reads `Open`), and a page needs it only if it is mapped `ControlOnly`. The token and the lease token must
differ (the start fails otherwise). Like `GH_TOKEN`, a token passed as an environment variable is readable
by a seat's process (`/proc/<pid>/environ`): a deployment uses `TokenFile`, which is worth its permissions. The build-turn routes (`POST leases`, `DELETE leases/{id}`) take the lease
token (`Harness:Control:LeaseToken`, random per process when unset), which opens nothing else and is the
only credential a lane's environment holds (`HARNESS_LEASE_TOKEN`, sent by the `dotnet` shim). The status
pages and the `status`, `jobs` and `stats` reads stay open. The
GitHub token is `GitHub:Token`, `GitHub:TokenFile` or `GH_TOKEN`, the workstation's `gh` login
otherwise; a child never inherits it (see above), but a variable
exported to the harness process stays in that process's initial environment, which a PR's code
running as the same user can read (`/proc/<pid>/environ`). `GH_TOKEN` is a workstation convenience;
a deployment passes `GitHub:TokenFile`. A step's `GH_TOKEN` in `Variables` is a switch, not a value: it always
gets the harness's token. The read door (`Api/ReadDoors.cs`, `Api/ReadHandler.cs`) is how an Analyze seat reads
what a hand reads to unstick the line, with no token of its own: each analysis opens a door for its job, and its
seat's run names one MCP server, `harness` (the `harness-read` shim beside `dotnet`, run under `Harness:Bash`),
whose one credential is that door's random token (`HARNESS_READ_TOKEN`, with `HARNESS_URL`, `PublicUrl`, which
must then be loopback: a start that has an Analyze worker and a `PublicUrl` that is not loopback says so in its log); the door shuts when the seat ends. Its routes (`/api/harness/read/*`, `[HarnessAccess(Read)]`)
answer that token alone, from a loopback address to a loopback `Host` — not the control token, not the lease token
every lane holds, not a proxy's name — and write each call, and each refusal, in the job's log (`[read HH:mm:ss] …`).
An answer of any size reaches the seat, and a call whose reply the shim cannot build is that call's error, with the reason.
The tools: `status` (the harness status); `job_log` (a job of this machine by id or by its log's file name, or a story's newest, 200 lines
a page from the end, a line past 1,000 characters cut with a note of how many, with the story's job ids; a job it does not hold is answered with the newest ids of the same holder); `telemetry` (the host's `ITelemetry`, OpenObserve's
`OpenObserve:Readable` streams whole and its `Production` streams only for their error lines' fingerprint, with
no filter there; a filter is one condition, never a statement, and an unlisted stream is refused, its refusal naming both lists); `cloudflare`
(`Reading/CloudflareReader.cs`: `GET` alone, on its fixed list — zones and DNS records, Access apps and
policies, tunnels, Workers scripts with their deployments and tails —, with the harness's read-only token, the
systemd credential `Harness:Cloudflare:Credential` names, `cloudflare-harness-read` by default, read under
`CREDENTIALS_DIRECTORY`, else `TokenFile`: never a variable, so no lane or seat inherits it); `runs` (a story's
PRs, open and merged, each head's CI and, red, what failed with its log's tail). Machine-local settings go in `appsettings.Local.json` beside the binary (ignored); it
is read last, so it outranks the command line. The settings Ops and a hand hold here (`ops-settings.json`, `hand-settings.json`, below) go
over it, for the options Ops may change.

The API is the Sdk's messages, under `/api/harness/` — browsable at `/scalar`, described at
`/openapi/v1.json`: the status and last pass, the jobs and build turns, pause/resume/wake,
new stories on or off, one setting set by hand (`POST settings {"path":"Builds","value":2,"by":"…"}`, `by` optional: *The settings Ops may change*, below) (`status` also says what runs: `Version`, the harness's build, and `HostVersion`, its host's), a job sent by hand (`POST runs {"kind":"Dev","story":N}`), one running job stopped by hand (`POST runs/{id}/stop {"by":"…","why":"…"}`, both optional: cancelled as the host's stop cancels it, result `stopped`, outcome `stopped by <by> at HH:mm UTC[: <why>]` with `by` `a hand` when empty, its story back as a break puts it with no `stalled` and no round counted but wearing `hand` and one comment saying who, when and why (`HarnessTexts.HandStopped`), its lock released, what it committed pushed; a job with no story touches no board; an id not running is a 404 and nothing else is touched), the build
turns the lanes' shim takes and gives back, and the crew's count (`stats?range=`). For a browser:
`GET /` is the status page (`?range=24h|7d|30d`: the crew's jobs by role as plain SVG, their
outcomes and times, the agent's quota and the rework, then what runs, ten rows of the plan and of
what it holds, and the last ten jobs; a list that can grow shows a few rows and a link to its own
page), `GET /plan` the whole plan and every held story (searched, filtered by tier, 25 a page each),
`GET /jobs` every job this machine remembers (searched, filtered by role, result and story, 25 a page),
`GET /jobs/{id}` one job and its log, and `GET /jobs/{id}/log?tail=` its log as plain text, read backwards from its end up to a cap, a log cut says so on its first line (both need the control token: a header, or the `/login` cookie).

The rings of the releases (`Rings.OpsRings`, `Harness:Ops:Rings`: `Url`, `Token` or `TokenFile`) are asked of the
Ops that keeps the products' **test** rings, since a release's ring is a clone of its product's: where that is not
the Ops this Harness reports to, name it here with a token that Ops issued (for any of its boxes). With no
`Rings:Url` it is `Harness:Ops`' own `Url` and token; a `Rings:Url` with no token of its own is refused at the
start, since a token of one Ops is sent to no other. Its doors are `release-rings` and `test-rings` under
`api/ops/node/`. An ask answers at once with where the act stands, or with the rule that refuses it, and is
safe to repeat: asking again is how it is followed. An Ops that is down, answers a 5xx or a page that is not
its own, or does not know the token (said once in the log, as a warning) fails nothing: what asked waits and
says why, and nothing is asked again for two minutes. `Minutes` is how long a ring asked for is waited for
before a hand is.

The report to Ops (`OpsReporter`, `Harness:Ops`: `Url`, `Token` or `TokenFile`, every `Minutes`): a
`HarnessReport` POSTed to `api/ops/node/harness` — the machine, its version, its status and its stats,
and the ended jobs Ops has not accepted yet. Of the status's last pass the report keeps the board, `WouldTake` and `Plan.Andon`, and sends the plan with no items, chores, notes or stuck stories: they grow with the queue past Ops' ceiling and Ops reads none of them. The jobs (`EndedJob`: id, work, story, started, ended, outcome and
result, the outcome cut to `OpsReporter.OutcomeChars`; never the log nor its path; a job is its
machine, id and start). Which ones Ops accepted lives
in `ops.json` beside `jobs.json`, moved only by a 2xx whose body reads as Ops' reply (empty, `null` or a JSON
object), so a refused post, a page something in front of Ops answers 2xx with, or a restart sends them again
and Ops keeps each once. Never accepted, every ended job the list holds is owed; one trimmed off the
list no longer is. The jobs go oldest first, as many as keep the body under `MaxBytes` (its default in
`OpsOptions`, under Ops' own ceiling, never below `OpsReporter.MinBytes`); the rest go with the next
reports, and a report that owes jobs and fits none costs a warning. The token travels only in the header. Ops
down or refusing costs one warning per report and never touches a pass.

The report also carries `releases`, where `Board:ReleaseLabel` is set: per product (`ProductReleases`: its tag's lowercase
segment, and when it was read), every version a release issue's milestone names, with that issue and whether it was walked —
the issue is closed, and not as not planned. It is what Ops asks before a version is promoted: one the report does not name
is one nobody judged. A product whose entry does not fit what the rest of the report leaves goes out whole, with a warning;
with no version judged, or a board that cannot be read, `releases` is null.

The report also carries `rulings`: each story the last pass saw open on `ruling` and holding a
comment (`RulingAsk`: story, title, and the id and body of its newest comment, the body cut to
`OpsReporter.QuestionChars` and stripped of story markers), read from the pass's own board plus a
read of each story's comments; a board that cannot be read costs the report its rulings. A custom
`IBoard` must fill `StoryComment.Id`, or the stale check below has nothing to compare. The outcomes
and the rulings each have a budget of a quarter of `MaxBytes` of their own, whatever the status
weighs, so they never crowd the owed jobs out; a ruling that does not fit goes behind the ones
that did the next time, so every one is carried in turn. The posted body loses every `harness:` marker
(`Markers.StripStory`), like every outsider's word the Harness repeats. The reply may carry `answers` (`HarnessReply`:
`RulingAnswer` id, `repository`, story, `commentId`, the `comment` Ops composed, `by` (who answered there) and a `signature`
by `signer`); an
empty reply carries none and is still a success. An answer for another repository than this
Harness's (`HarnessStatus.Repository`) is `failed` and posts nothing. For each other, the Harness
re-reads the story: still on `ruling` and its newest comment still `commentId`, or the answer is
`stale`; otherwise it posts the comment and lifts `ruling`. A lift the board refuses is tried again (`OpsReporter.LiftTries`);
one that stays refused is `failed`, its reason saying the answer was posted and `ruling` was not lifted, and the same
answer handed again, finding its own comment the story's newest, only lifts. The comment reads as the crew's only
when `signature` is a valid base64 ECDSA P-256 signature (IEEE P1363 `r||s`, not DER) of the UTF-8
`RulingAnswer.SignedText` by a `Harness:Ops:Signers` key (key id to base64 public key): it is then
posted under "Answered in Ops by <by> (signed <signer>):". Any other answer is posted under
"Answered in Ops (not signed by an allowed signer):" with `By <by>` and the comment both inside the
untrusted fence, since the Harness's own login is trusted and an Ops login is not. `by` is never
shown outside the fence unless the signature covers it. Its outcome (`AnswerOutcome`:
id, `posted`, `stale` or `failed`, and the reason) goes in the next reports' `answered` until Ops
accepts one, and an answer whose outcome is still waiting is not handled again. Ops reaches no
GitHub and no Harness; the token never leaves the machine.

**The settings Ops may change** (`OpsSettings`). Ops goes over the machine's files, setting by setting,
for every option but the ones that decide what the Harness trusts, runs, publishes or holds as a secret.
Each option says which it is in code, beside itself: `[FromOps]`, with a number's floor and ceiling, or
`[MachineOwn("why")]`; `OptionClassTests` fails naming one that says neither. What the report names is read
off those marks, so Ops keeps no list of its own.

- *The report's `settings`* (`HarnessSettings`; `All()` reads it flat): a table for the Harness's own, one
  for its workers (the ones that are off too) and one for its named conditions, each naming its columns
  once (type, floor, ceiling, whether null clears it, an object's fields) with a row per worker or
  condition: the value in force, the type's default where the worker sets none, and which columns hold
  Ops' value. They have a quarter of `MaxBytes`, after an ended job's room; the rows and refusals that do
  not fit are counted (`missing`, `missingRefused`). `refused` names each setting not applied, and why.
- *The reply's `settings`*: every setting Ops holds here, by its path under `Harness`
  (`Builds`, `Workers.release-shop.Enabled`, `Workers.verify-pr.When.Use`, `Conditions.night.Schedule`).
  One left out returns to the machine's value, `{}` returns them all, and null, an unreadable reply or a
  failed report changes nothing. A list or a condition (`Schedule`, `Cpu`, `Memory`, `Usage`, `Rehearse`)
  replaces the machine's whole.
- *Each is judged alone*: one of the machine's own, one this machine does not have, one outside its bounds
  or one `HarnessOptions.Validate` refuses beside the others is not applied and keeps the value in force;
  the rest apply. The bounds judge what Ops sends, not the machine's own file.
- *Kept* in `ops-settings.json` under the work root, so a restart with Ops down holds them, and judged
  again at every start: a seat may run as the user that writes there. It is no configuration source,
  since those merge a list by index.
- *In force on the next pass*, with no restart. What runs goes on: a job keeps the worker it started with
  to its ending, a build turn held stays held, and the slots only grow. A worker turned on runs its `Setup`
  first, and one that fails holds that worker alone. The log says each change once, with both values.
- *A hand sets one too*: `POST settings` with its path, its JSON value (`null` clears one that may be unset)
  and who asked. The same code judges it, beside the settings in force: the answer is the path and the value
  in force, or a 422 with the reason and nothing changed. It is kept in `hand-settings.json` under the work
  root and judged again at every start; one that cannot stand then is said in the log and waits. One set to
  what the machine's file says leaves the file deciding.
- *Between a hand and Ops the later act holds.* The reply's `settingsAt` says when each setting was set in
  Ops, by its path; a path there and not in `settings` was returned to the machine's then. A setting with no
  time goes over the hand's only when its value is not the one Ops was sending; one left out with no time, or
  refused, leaves the hand's. The times are two clocks', the machine's for a hand and Ops' for Ops. The report
  carries the hand's value as not Ops', and names Ops' older one in `refused`, as it does a setting Ops let go
  that a hand's cannot stand without.
- *Taking new stories and pausing* go by the last act, wherever made. `TakeNew` set by `POST settings` is the
  switch `POST take-new` flips, by the same rule against Ops. The reply's `act`
  (`HarnessAct`: id, `pause` or `resume`, why) is applied once, by its id, over whatever the machine did
  before; `state.json` keeps the last one taken, so neither a restart nor the reply that repeats it applies
  it again. The status says who holds a pause (`pausedBy`: `ops` or `machine`).
- *The machine's way out*: `Harness:Ops:TakeSettings` false in its own file, read again at every report.
  Every setting of Ops' returns to the machine's and a hand's stay, no act is taken, the report says it `refuses` and names none;
  `ops-settings.json` stays, and applies again once it is back on. With no `Ops:Url` that file is not read, and a hand's settings apply.
- *Another Ops*: `ops-settings.json` and `state.json` name the Ops that set what they keep (`Ops:Url`, with no
  trailing slash and its host in lower case). A start that reports to another drops the kept settings, lifts a pause
  that Ops made and forgets its last act and its word on `TakeNew`, saying so once in the log with both addresses: the
  new Ops holds none of it and would never let it go. A file that names no Ops is the configured one's, and names it
  from that start; a hand's settings and a hand's pause stay.

The last pass (`Pass`, in the status, and in the report to Ops with its plan cut as above) carries the board it planned from
(`Pass.Board`, a `BoardView`, from the pass's own read, never a second one): the repository, when it
was read, the open stories in each stage of `Stages.Open` (a stage with none reads 0), and the held
ones, an entry per hold — each hold a person owns (`Labels.Held`: `ruling`, `blocked`, `stalled`, `hand`,
`unwalkable`, the list the standup's mail reads too), or `gate` when the PR's gate is red at its
head. A held story whose lock a job holds, on this machine or another, reads first a `lock` entry
(`HeldStory.Lock`: the machine, the job and its last renewal), then its holds, which wait for that
job to end: a pass skips a locked story before any rule that lifts a hold. The status page's held
lines name the lock the same way, then one line per hold a person owns naming its stories (a story
another line already names for that hold is not named again), ahead of the plan's notes; only `ruling`
asks Ops for an answer. A pass whose read failed carries none,
and neither does a status before the first pass.

A running job (`RunningJob`, in the status, the jobs and the report to Ops) says what it is doing
and when its log last moved, read off the log at each look (`JobActivity`): an agent's job (dev,
analyze, review, QA by seat or by script) its last words — the last text it said itself in its
stream, never a command or a tool's input or output, its first line cut to `JobActivity.LineCap`
with «…» — and a gate its step (`RunningJob.WaitingForTurn`, `Building`, `Testing`). `Doing` is the
agent's own word, not a verified state. `LastWrote` is an instant, not an age, beside
`SilenceLimit`, the limit the job already runs under: an agent's longest foreground command
(`IAgent.LongestCommand`), a QA script's step minutes (the script runs outside that ceiling), a
gate's build timeout once it holds its turn, any other job's step minutes; a gate waiting for its
turn has none and is never stale. A reader measures `StaleAt` against its own moment. A log that
cannot be read leaves `Doing` and `LastWrote` empty; the Running table draws a dash.
