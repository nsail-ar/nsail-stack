// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

public class BoardReaderTests
{
    static readonly StoryNames Names = new("app", ["story", "stack"]);

    static List<JsonElement> Runs(string json)
    {
        return JsonDocument.Parse(json).RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    [Theory]
    [InlineData("app#123: fix(x): y", "whatever", 123)]
    [InlineData("chore: no story", "story/app-45", 45)]
    [InlineData("chore: no story", "story/app-45-half", 45)]
    [InlineData("chore: no story", "stack/app-7", 7)]
    [InlineData("chore: no story", "story/app-45x", null)]
    [InlineData("chore: no story", "rigging/dev2", null)]
    [InlineData("chore: no story", "other/app-45", null)]
    public void AStoryIsReadOffTheTitleFirstThenTheHead(string title, string head, int? story)
    {
        Assert.Equal(story, Names.StoryOf(title, head));
    }

    [Fact]
    public void AStoryIsNamedByItsProjectsKey()
    {
        var names = new StoryNames("oz", ["story"]);

        Assert.Equal("oz#5: fix it", names.PrTitle(5, "oz#5: fix it"));
        Assert.Equal("story/oz-5", names.Branch("story", 5));
        Assert.Null(names.StoryOf("app#5: x", "story/app-5"));
    }

    [Fact]
    public void TheNewestRunPerWorkflowDecides()
    {
        var runs = Runs("""
            [
              {"workflow_id":1,"run_started_at":"2026-10-25T10:00:00Z","status":"completed","conclusion":"failure"},
              {"workflow_id":1,"run_started_at":"2026-10-25T11:00:00Z","status":"completed","conclusion":"success"},
              {"workflow_id":2,"run_started_at":"2026-10-25T11:00:00Z","status":"completed","conclusion":"skipped"}
            ]
            """);

        Assert.Equal(CiState.Green, GitHubRepository.CiOf(runs));
    }

    [Fact]
    public void AGreenHeadIsGreenSinceItsLastWorkflowFinished()
    {
        var runs = Runs("""
            [
              {"workflow_id":1,"run_started_at":"2026-10-25T10:00:00Z","updated_at":"2026-10-25T12:00:00Z","status":"completed","conclusion":"failure"},
              {"workflow_id":1,"run_started_at":"2026-10-25T11:00:00Z","updated_at":"2026-10-25T11:20:00Z","status":"completed","conclusion":"success"},
              {"workflow_id":2,"run_started_at":"2026-10-25T11:00:00Z","updated_at":"2026-10-25T11:05:00Z","status":"completed","conclusion":"success"}
            ]
            """);

        Assert.Equal(DateTimeOffset.Parse("2026-10-25T11:20:00Z"), GitHubRepository.GreenAtOf(runs));
    }

    [Fact]
    public void ARunsFailedJobsAreReadWithTheirFirstFailedStep()
    {
        var jobs = Runs("""
            [
              {"id":11,"name":"build","conclusion":"failure","steps":[
                {"name":"Set up job","conclusion":"success"},
                {"name":"Test","conclusion":"failure"},
                {"name":"Pack","conclusion":"skipped"}]},
              {"id":12,"name":"docs","conclusion":"success","steps":[{"name":"Lint","conclusion":"success"}]},
              {"id":13,"name":"e2e","conclusion":"timed_out","steps":[]}
            ]
            """);

        Assert.Equal([(11L, "build", "Test"), (13L, "e2e", "timed_out")], GitHubRepository.FailedJobs(jobs).ToList());
    }

    [Fact]
    public void OneRedWorkflowMakesItRedAndOneInFlightMakesItPending()
    {
        Assert.Equal(CiState.Red, GitHubRepository.CiOf(Runs("""[{"workflow_id":1,"run_started_at":"a","status":"completed","conclusion":"cancelled"}]""")));
        Assert.Equal(CiState.Pending, GitHubRepository.CiOf(Runs("""
            [{"workflow_id":1,"run_started_at":"a","status":"completed","conclusion":"failure"},
             {"workflow_id":2,"run_started_at":"a","status":"in_progress","conclusion":null}]
            """)));
        Assert.Equal(CiState.Pending, GitHubRepository.CiOf([]));
    }

    [Fact]
    public void TheReviewersWordIsTheLastMarkAtThatSha()
    {
        var markers = new Markers("reviewer");
        var bodies = new[] { "x\n<!-- reviewer:findings:aaa -->", "y\n<!-- reviewer:clean:bbb -->", "z\n<!-- reviewer:findings:bbb -->" };

        Assert.Equal("findings", markers.ReviewAt(bodies, "bbb"));
        Assert.Equal("findings", markers.ReviewAt(bodies, "aaa"));
        Assert.Null(markers.ReviewAt(bodies, "ccc"));
        Assert.Equal(["aaa", "bbb"], markers.Findings(bodies));
        Assert.Null(new Markers("harness:review").ReviewAt(bodies, "bbb"));
    }

    [Fact]
    public void AnIssueParsesWithItsStageBlockersAndParent()
    {
        var node = JsonDocument.Parse("""
            {"number":5,"title":"t","milestone":null,
             "labels":{"nodes":[{"name":"p1"},{"name":"area:shop"}]},
             "subIssuesSummary":{"total":0,"percentCompleted":0},
             "parent":{"number":9,"subIssuesSummary":{"percentCompleted":40}},
             "blockedBy":{"nodes":[{"number":3,"state":"OPEN"},{"number":4,"state":"CLOSED"}]},
             "assignees":{"nodes":[{"login":"ana"},{"login":"bo"}]},
             "projectItems":{"nodes":[{"id":"i1","project":{"number":1},"fieldValueByName":{"name":"Ready"}}]}}
            """).RootElement;

        var issue = GitHubBoard.ParseIssue(node, 1);

        Assert.Equal("Ready", issue.Stage);
        Assert.Equal([3], issue.OpenBlockers);
        Assert.Equal(40, issue.ParentPercent);
        Assert.Equal(9, issue.Parent);
        Assert.True(issue.Has("p1"));
        Assert.Equal(["ana", "bo"], issue.Assignees);
        Assert.False(issue.InVersion);
    }

    // An issue holds as many blockers as the code host links to one: a release blocked by more than a page
    // of the read would be cut over the ones left out.
    [Fact]
    public void TheReadAsksForEveryBlockerAnIssueMayHave()
    {
        Assert.Contains("blockedBy(first:50)", GitHubBoard.IssuesQuery);
    }

    // The milestone comes with the issue in the one query of the open issues — its number, title, due
    // date, state and how many issues wear it — and so does its parent's, which places it where the
    // parent is closed. No field of the project names a version.
    [Fact]
    public void TheReadAsksForEachIssuesMilestoneAndItsParentsInTheOneQuery()
    {
        Assert.Contains("milestone{number title dueOn state issues{totalCount}}", GitHubBoard.IssuesQuery);
        Assert.Contains("parent{number milestone{number title state} subIssuesSummary{percentCompleted}}", GitHubBoard.IssuesQuery);
        Assert.StartsWith("query($o:String!,$n:String!,$c:String,$sf:String!){", GitHubBoard.IssuesQuery);
        Assert.DoesNotContain("version", GitHubBoard.IssuesQuery);
    }

    // Of an issue's sub-issues the summary says how many are still open.
    [Fact]
    public void AnIssueParsesWithTheMilestoneItWearsItsParentsAndItsOpenSubIssues()
    {
        static Issue Parse(string milestone, string parent = "null")
        {
            return GitHubBoard.ParseIssue(JsonDocument.Parse($$$"""
                {"number":5,"title":"t","milestone":{{{milestone}}},
                 "labels":{"nodes":[]},"subIssuesSummary":{"total":5,"completed":3,"percentCompleted":60},"parent":{{{parent}}},"blockedBy":{"nodes":[]},
                 "projectItems":{"nodes":[{"id":"i1","project":{"number":1},"fieldValueByName":{"name":"Ready"}}]}}
                """).RootElement, 1);
        }

        var worn = Parse("""{"number":12,"title":"shop/v1.3","dueOn":"2027-01-15T08:00:00Z","state":"OPEN","issues":{"totalCount":7}}""",
            """{"number":9,"milestone":{"number":4,"title":"shop/v1.2","state":"CLOSED"},"subIssuesSummary":{"percentCompleted":40}}""");
        var bare = Parse("""{"number":13,"title":"Sprint 12","dueOn":null,"state":"CLOSED","issues":{"totalCount":0}}""", """{"number":9,"milestone":null,"subIssuesSummary":{"percentCompleted":40}}""");

        Assert.Equal(new Milestone(12, "shop/v1.3", true, new DateTimeOffset(2027, 1, 15, 8, 0, 0, TimeSpan.Zero), 7), worn.Milestone);
        Assert.True(worn.InVersion);
        Assert.Equal(new Milestone(4, "shop/v1.2", false), worn.ParentMilestone);
        Assert.Equal(2, worn.OpenSubIssues);
        Assert.Equal(new Milestone(13, "Sprint 12", false), bare.Milestone);
        // The board's own list says when each was opened: its time is counted from there.
        Assert.Contains("nodes{number title createdAt dueOn", GitHubBoard.MilestonesQuery);
        using var listed = System.Text.Json.JsonDocument.Parse("""{"number":14,"title":"shop/v1.4","createdAt":"2026-12-29T20:17:00Z","dueOn":null,"state":"OPEN","issues":{"totalCount":2}}""");
        Assert.Equal(new Milestone(14, "shop/v1.4", true, null, 2, new DateTimeOffset(2026, 12, 29, 20, 17, 0, TimeSpan.Zero)), GitHubBoard.MilestoneIn(listed.RootElement));
        Assert.Null(bare.ParentMilestone);
        Assert.Null(Parse("null").Milestone);
        Assert.False(Parse("null").InVersion);
        Assert.Null(Parse("null").ParentMilestone);
    }

    // A comment or a label moves the issue's updatedAt; a column move moves only its project item's.
    [Fact]
    public void AStoryWasTouchedAtTheLatestOfItsIssueAndItsItemOnTheProject()
    {
        static Issue Parse(string issueAt, string itemAt)
        {
            return GitHubBoard.ParseIssue(JsonDocument.Parse($$$"""
                {"number":5,"title":"t","milestone":null,"updatedAt":"{{{issueAt}}}",
                 "labels":{"nodes":[]},"subIssuesSummary":{"total":0,"percentCompleted":0},"parent":null,"blockedBy":{"nodes":[]},
                 "projectItems":{"nodes":[{"id":"i7","updatedAt":"2026-11-08T09:00:00Z","project":{"number":7},"fieldValueByName":null},
                                          {"id":"i1","updatedAt":"{{{itemAt}}}","project":{"number":1},"fieldValueByName":{"name":"In-Progress"}}]}}
                """).RootElement, 1);
        }

        Assert.Equal(DateTimeOffset.Parse("2026-11-08T07:48:00Z"), Parse("2026-11-08T07:48:00Z", "2026-11-08T07:30:00Z").TouchedAt);
        Assert.Equal(DateTimeOffset.Parse("2026-11-08T07:47:30Z"), Parse("2026-11-08T07:30:00Z", "2026-11-08T07:47:30Z").TouchedAt);
    }

    // A blocker the token cannot read comes back null: it counts as a blocker, and is not read as open.
    [Fact]
    public void AnIssueWithABlockerNobodyCanReadParsesWithTheOnesItCanRead()
    {
        var node = JsonDocument.Parse("""
            {"number":5,"title":"t","milestone":null,
             "labels":{"nodes":[]},"subIssuesSummary":{"total":0,"percentCompleted":0},"parent":null,
             "blockedBy":{"nodes":[null,{"number":3,"state":"OPEN"},{"number":4,"state":"CLOSED"}]},
             "projectItems":{"nodes":[{"id":"i1","project":{"number":1},"fieldValueByName":{"name":"Ready"}}]}}
            """).RootElement;

        var issue = GitHubBoard.ParseIssue(node, 1);

        Assert.Equal([3], issue.OpenBlockers);
        Assert.Equal(3, issue.Blockers);
    }

    // An item the token cannot read comes back null, or with no project: it is not the board's.
    [Fact]
    public void AnIssueWithAnItemNobodyCanReadParsesOffItsItemOnTheProject()
    {
        static Issue Parse(string items)
        {
            return GitHubBoard.ParseIssue(JsonDocument.Parse($$$"""
                {"number":5,"title":"t","milestone":null,"updatedAt":"2026-11-08T07:30:00Z",
                 "labels":{"nodes":[]},"subIssuesSummary":{"total":0,"percentCompleted":0},"parent":null,"blockedBy":{"nodes":[]},
                 "projectItems":{{{items}}}}
                """).RootElement, 1);
        }
        const string unreadable = """null,{"id":"i9","updatedAt":"2026-11-08T09:00:00Z","project":null,"fieldValueByName":null}""";

        var onBoard = Parse($$$"""{"nodes":[{{{unreadable}}},{"id":"i1","updatedAt":"2026-11-08T07:47:30Z","project":{"number":1},"fieldValueByName":{"name":"Ready"}}]}""");
        var offBoard = Parse($$$"""{"nodes":[{{{unreadable}}}]}""");
        var noItems = Parse("null");

        Assert.Equal("Ready", onBoard.Stage);
        Assert.Equal(DateTimeOffset.Parse("2026-11-08T07:47:30Z"), onBoard.TouchedAt);
        Assert.Equal("-", offBoard.Stage);
        Assert.Equal(DateTimeOffset.Parse("2026-11-08T07:30:00Z"), offBoard.TouchedAt);
        Assert.Equal("-", noItems.Stage);
        Assert.Equal(DateTimeOffset.Parse("2026-11-08T07:30:00Z"), noItems.TouchedAt);
    }
}
