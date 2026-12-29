// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text.Json;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// One live test's own corner of the real GitHub. All it creates carries its name, and is noted before it is
// created: a create whose answer was lost is cleaned too. A status has no delete: it ends as a success.
// A milestone is the run's to open and to remove: the Harness does neither.
sealed class GitHubLiveRun
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    readonly HashSet<string> _refs = [];
    readonly HashSet<int> _numbers = [];
    readonly HashSet<int> _milestones = [];
    string? _status;

    public string Name { get; } = $"harness-test-{Guid.NewGuid():N}";

    public string Repo { get; } = FactWithGitHubAttribute.Repository!.Trim();

    // Its commits start no workflow run.
    public string Message => $"{Name} [skip ci]";

    public GitHubClient Client { get; }

    GitHubLiveRun()
    {
        Client = NewClient();
    }

    // The run's cleanup follows it, green or red, and neither's failure hides the other's.
    public static async Task Do(Func<GitHubLiveRun, Task> test)
    {
        var run = new GitHubLiveRun();
        var failures = new List<Exception>();
        await Try(failures, () => test(run));
        await run.Clean(failures);
        if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failures[0]);
        if (failures.Count > 1) throw new AggregateException(failures);
    }

    public GitHubClient NewClient()
    {
        var token = new GitHubToken(FactWithGitHubAttribute.Token!.Trim(), FactWithGitHubAttribute.TokenVariable);
        var http = new HttpClient(GitHubClient.Handler());
        GitHubClient.Configure(http, token.Value);
        return new GitHubClient(http, token);
    }

    public GitHubBoard Board()
    {
        return new GitHubBoard(Client, Repo, new GitHubBoardOptions { Repository = Repo, Project = 1 });
    }

    // A key and a prefix of the run's own: none of its PRs is a story's.
    public GitHubRepository Repository(string defaultBranch)
    {
        return new GitHubRepository(Client, new RepositoryOptions { Name = Repo, DefaultBranch = defaultBranch, BranchPrefix = Name }, new StoryNames(Name, [Name]), Client.Token!.Value);
    }

    public async Task<string> DefaultBranch()
    {
        return (await Client.Get($"repos/{Repo}")).GetProperty("default_branch").GetString()!;
    }

    // A file at the repository's root: a commit of the Harness rewrites one that is there.
    public async Task<string> File()
    {
        return (await Client.Get($"repos/{Repo}/contents/")).EnumerateArray().First(f => f.GetProperty("type").GetString() == "file").GetProperty("name").GetString()!;
    }

    public void Ref(string name)
    {
        _refs.Add(name);
    }

    public string Branch(string what)
    {
        Ref($"heads/{Name}-{what}");
        return $"{Name}-{what}";
    }

    public void Status(string sha)
    {
        _status = sha;
    }

    public async Task<int> Issue(GitHubBoard board)
    {
        var number = await board.CreateStory(Name, "A live test of the Harness: it closes by itself.", []);
        _numbers.Add(number);
        return number;
    }

    // An issue filed wearing the milestone and the labels, in the one call the Harness files a release issue with.
    public async Task<int> Issue(GitHubBoard board, int milestone, params string[] labels)
    {
        var number = await board.CreateStory(Name, "A live test of the Harness: it closes by itself.", labels, milestone);
        _numbers.Add(number);
        return number;
    }

    // A milestone titled as the run, by its number.
    public async Task<int> Milestone(DateTimeOffset due)
    {
        var created = await Client.Send(HttpMethod.Post, $"repos/{Repo}/milestones", new { title = Name, due_on = due.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) });
        var number = created.GetProperty("number").GetInt32();
        _milestones.Add(number);
        return number;
    }

    public async Task<int> Pr(GitHubRepository repo, string branch, string? onto = null)
    {
        var number = await repo.CreatePr(branch, Name, "A live test of the Harness: it closes by itself.", onto: onto);
        _numbers.Add(number);
        return number;
    }

    // GitHub works a PR's mergeability out after it is asked, and refuses a merge until it has.
    public Task Mergeable(int pr)
    {
        return Until(async () => (await Client.Get($"repos/{Repo}/pulls/{pr}")).GetProperty("mergeable").ValueKind == JsonValueKind.True, "the PR is mergeable");
    }

    // GitHub's reads may lag its writes.
    public async Task Until(Func<Task<bool>> holds, string what)
    {
        var until = DateTimeOffset.UtcNow + Patience;
        while (!await holds())
        {
            if (DateTimeOffset.UtcNow > until) throw new TimeoutException($"{Name}: not within {Patience.TotalSeconds} s: {what}");
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
    }

    async Task Clean(List<Exception> failures)
    {
        // The listing finds one whose create lost its answer, and may miss one just created: both are closed.
        await Try(failures, async () => _numbers.UnionWith(await Listed()));
        foreach (var number in _numbers) await Try(failures, () => Close(number));
        foreach (var name in _refs) await Try(failures, () => Delete($"git/refs/{name}"));
        await Try(failures, async () => _milestones.UnionWith(await Milestones()));
        foreach (var milestone in _milestones) await Try(failures, () => Delete($"milestones/{milestone}"));
        await Try(failures, () => Delete($"labels/{Name}"));
        if (_status is { } sha) await Try(failures, () => Repository("").SetStatus(sha, Name, "success", "a harness live test, over"));

        await Try(failures, () => Until(async () => (await Listed()).Count == 0, "none of its issues and PRs is listed open"));
        foreach (var number in _numbers) await Try(failures, () => Until(() => Closed(number), $"#{number} is closed"));
        foreach (var name in _refs) await Try(failures, () => Until(() => Gone($"git/ref/{name}"), $"{name} is gone"));
        await Try(failures, () => Until(() => Gone($"labels/{Name}"), "its label is gone"));
        foreach (var milestone in _milestones) await Try(failures, () => Until(() => Gone($"milestones/{milestone}"), $"milestone {milestone} is gone"));
    }

    // The run's milestones, open or closed.
    async Task<List<int>> Milestones()
    {
        return (await Client.Get($"repos/{Repo}/milestones?state=all&sort=due_on&direction=desc&per_page=100")).EnumerateArray()
            .Where(m => m.GetProperty("title").GetString() == Name).Select(m => m.GetProperty("number").GetInt32()).ToList();
    }

    static async Task Try(List<Exception> failures, Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception e)
        {
            failures.Add(e);
        }
    }

    // The issues API lists the PRs too, newest first.
    async Task<List<int>> Listed()
    {
        return (await Client.Get($"repos/{Repo}/issues?state=open&per_page=100")).EnumerateArray()
            .Where(i => i.GetProperty("title").GetString() == Name).Select(i => i.GetProperty("number").GetInt32()).ToList();
    }

    async Task Close(int number)
    {
        if (!await Closed(number)) await Client.Send(HttpMethod.Patch, $"repos/{Repo}/issues/{number}", new { state = "closed" });
    }

    async Task<bool> Closed(int number)
    {
        return (await Client.Get($"repos/{Repo}/issues/{number}")).GetProperty("state").GetString() == "closed";
    }

    // What the test already removed, or never created, answers 404 or, a ref, 422.
    async Task Delete(string path)
    {
        try
        {
            await Client.Send(HttpMethod.Delete, $"repos/{Repo}/{path}");
        }
        catch (GitHubException e) when (e.HttpStatus is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
        {
        }
    }

    async Task<bool> Gone(string path)
    {
        try
        {
            await Client.Get($"repos/{Repo}/{path}");
            return false;
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return true;
        }
    }
}
