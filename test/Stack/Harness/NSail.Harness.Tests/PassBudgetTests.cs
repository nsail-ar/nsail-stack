// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text.RegularExpressions;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// An idle harness passes every IdlePollSeconds, and every pass reads the whole board: what a pass bills
// on GitHub's REST quota, times about 120 passes an hour, is the token's hourly spend. A read whose
// answer has not moved since the last pass is sent with its ETag and answered 304, which GitHub does
// not count; only what changed is billed.
[Collection(nameof(PassFailureTests))]
public sealed partial class PassBudgetTests
{
    const int Prs = 10;
    static readonly int[] Locked = [21, 22, 23, 24, 25, 26];

    [Fact]
    public async Task APassOverAnUnchangedBoardBillsNoRestCall()
    {
        var hub = new FakeGitHub { Prs = Prs, Locked = Locked };
        using var harness = new FakeGitHub.Harness(hub);
        var first = await harness.Start();
        Assert.Null(first.Error);
        var warm = hub.Count;

        harness.Loop.Wake();
        var second = await harness.NextPass(first);

        Assert.Null(second.Error);
        Assert.Empty(hub.Billed(warm));
    }

    // K7: stories wait for a build their tenant does not run, and its sign-in is a variable of the code host.
    [Fact]
    public async Task APassWithStoriesWaitingForABuildBillsNoRestCall()
    {
        var root = Directory.CreateTempSubdirectory("pass-budget").FullName;
        try
        {
            await Shell.Git(root, "init", "-q", "-b", "main");
            await Commit("first");
            await Shell.Git(root, "tag", "shop/v1.0.0");
            await Commit("story");
            await Shell.Git(root, "tag", "shop/v1.1.0");
            var merge = await Shell.GitOut(root, "rev-parse", "HEAD");
            var hub = new FakeGitHub { Prs = Prs, Locked = Locked, Shipped = { [30] = merge, [31] = merge } };
            var tenant = new Behind();
            using var harness = new FakeGitHub.Harness(hub, new HarnessOptions
            {
                Machine = "box", Mode = HarnessMode.Live, WorkRoot = Path.Combine(root, "work"),
                Repositories = [new RepositoryOptions { Name = FakeGitHub.Repo }],
                Variables = { ["QA_USER"] = "${vars:QA_USER}" },
                Seats = { ["qa"] = new AgentOptions { Signature = "— QA", Model = "m", Prompt = "walk" } },
                Workers = { ["test"] = new WorkerOptions { Type = "Test", Seat = "qa" } },
                Products =
                {
                    ["shop"] = new ProductOptions
                    {
                        Name = "Shop", Default = true, Tenant = "https://shop.test", UserVariable = "QA_USER",
                        Live = new LiveOptions
                        {
                            Tag = "shop/v", Header = "X-App-Version", Url = "https://shop.test/",
                            SignIn = new LiveSignInOptions { Url = "https://shop.test/sign-in", Body = "{\"user\":\"{user}\"}" },
                        },
                    },
                },
            }, remote: root, tenants: tenant);
            var first = await harness.Start();
            Assert.Null(first.Error);
            Assert.Contains(hub.Billed(), c => c.EndsWith("actions/variables/QA_USER", StringComparison.Ordinal));
            var warm = hub.Count;

            harness.Loop.Wake();
            var second = await harness.NextPass(first);

            Assert.Null(second.Error);
            Assert.Contains("Shop: 2 stories wait, `shop.test` runs `shop/v1.0.0`, they need `shop/v1.1.0`", second.Plan!.Notes);
            Assert.Empty(second.Started);
            Assert.Equal(2, tenant.Reads);
            Assert.Empty(hub.Billed(warm));
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }

        Task Commit(string message)
        {
            return Shell.Git(root, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", message);
        }
    }

    // A tenant on the build before the stories', which it tells to the user the variable names.
    sealed class Behind : HttpMessageHandler
    {
        public int Reads { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (request.Method == HttpMethod.Post)
            {
                Assert.Contains("QA_USER", await request.Content!.ReadAsStringAsync(ct));
                response.Headers.Add("Set-Cookie", "session=abc; path=/");
                return response;
            }
            Reads++;
            response.Headers.Add("X-App-Version", "1.0.0");
            return response;
        }
    }

    // The pass keeps the pins offered over the pin PRs it read: with none open it asks the pinned repository for
    // its newest version, once however many passes follow; with one open and no story's red on it, nothing.
    [Theory]
    [InlineData(null, 1)]
    [InlineData("0.1.5", 0)]
    public async Task APassKeepsThePinsOfferedOverThePinPrsItRead(string? open, int asked)
    {
        var hub = new FakeGitHub { Pin = open };
        var stack = new PinBumpTests.Released(null);
        using var harness = new FakeGitHub.Harness(hub, new HarnessOptions
        {
            Machine = "box", Mode = HarnessMode.Live,
            Repositories =
            [
                new RepositoryOptions { Name = FakeGitHub.Repo },
                new RepositoryOptions
                {
                    Name = "acme/stack", Label = "area:stack",
                    Pin = new PinOptions { File = "Directory.Build.props", Pattern = "<StackVersion>(.*)</StackVersion>", Ref = "v{version}", Branch = "stack/v{version}" },
                },
            ],
            Workers = { ["verify-pr"] = new WorkerOptions { Type = "Verify", Enabled = false } },
        }, pinned: stack);

        var first = await harness.Start();
        harness.Loop.Wake();
        var second = await harness.NextPass(first);

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Empty(second.Started);
        Assert.Equal(asked, stack.Asked);
    }

    // What the memory narrows is said in the pass's notes with both numbers: the turns, then the width.
    // A machine that holds a build at BuildNodes, or reports no memory, says nothing of the width.
    [Theory]
    [InlineData(7944.0, "memory holds 1 of 3 build turns here", "memory holds 1 of 4 build nodes here")]
    [InlineData(16384.0, "memory holds 1 of 3 build turns here")]
    [InlineData(null)]
    public async Task APassSaysWhatTheMemoryNarrows(double? totalMb, params string[] said)
    {
        var reading = totalMb is { } total ? new PressureReading(0, 0, total, total) : null;
        using var harness = new FakeGitHub.Harness(new FakeGitHub(), pressure: new FixedPressure(reading));

        var pass = await harness.Start();

        Assert.Null(pass.Error);
        Assert.Equal(said, pass.Plan!.Notes.Where(n => n.StartsWith("memory holds", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task APassBillsOnlyTheReadWhoseAnswerMoved()
    {
        var hub = new FakeGitHub { Prs = Prs, Locked = Locked };
        using var harness = new FakeGitHub.Harness(hub);
        var first = await harness.Start();
        var warm = hub.Count;

        hub.Main = "m2";
        harness.Loop.Wake();
        await harness.NextPass(first);

        Assert.Equal([$"GET /repos/{FakeGitHub.Repo}/commits/main"], hub.Billed(warm));
    }

    // The first pass reads everything once, and each call site is pinned by its count: a read added to
    // the pass turns this red, even one whose ETag would leave the passes after it unbilled.
    [Fact]
    public async Task TheFirstPassReadsEachCallSiteOnce()
    {
        var hub = new FakeGitHub { Prs = Prs, Locked = Locked };
        using var harness = new FakeGitHub.Harness(hub);

        await harness.Start();

        var sites = hub.Billed().Select(c => Number().Replace(c[(c.IndexOf(' ', StringComparison.Ordinal) + 1)..], "#")).GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
        var api = $"/repos/{FakeGitHub.Repo}/";
        Assert.Equal(new Dictionary<string, int>
        {
            [$"{api}actions/runs?status=queued&per_page=#"] = 1,
            [$"{api}actions/runs?status=in_progress&per_page=#"] = 1,
            [$"{api}actions/runs?status=waiting&per_page=#"] = 1,
            [$"{api}actions/runs?status=pending&per_page=#"] = 1,
            [$"{api}commits/main"] = 1,
            // The start's, before the pass.
            [$"{api}labels?per_page=#"] = 1,
            [$"{api}actions/runs?event=pull_request&per_page=#"] = 1,
            [$"{api}actions/runs?head_sha=head#&event=pull_request&per_page=#"] = Prs,
            [$"{api}pulls/#/reviews?per_page=#"] = Prs,
            [$"{api}issues/#/comments?per_page=#"] = Prs,
            ["/user"] = 1,
            [$"{api}releases?per_page=#"] = 1,
            [$"{api}issues/#/events?per_page=#"] = Locked.Length,
            [$"{api}git/matching-refs/locks/app-"] = 1,
            [$"{api}git/tags/tag#x#"] = Locked.Length,
            [$"{api}git/ref/locks/app-#"] = Locked.Length,
        }, sites);
    }

    [GeneratedRegex("[0-9]+")]
    private static partial Regex Number();
}
