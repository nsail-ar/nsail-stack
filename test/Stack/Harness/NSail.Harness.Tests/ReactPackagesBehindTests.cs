// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Text.Json;

namespace NSail.Harness.Tests;

// nsail-stack's publish.yml opens the monorepo's story with .github/react-packages-behind.sh: these run
// it with a `gh` and an `npm` of their own first on the PATH, which answer from files and keep every
// call that writes.
public sealed class ReactPackagesBehindTests : IDisposable
{
    const string Url = "https://github.com/nsail-ar/nsail/issues/7200";
    const string OwnTitle = "chore(site): the Site takes the Stack's React packages at 0.1.2377";

    readonly string _root = Directory.CreateTempSubdirectory("react-packages-behind").FullName;

    public ReactPackagesBehindTests()
    {
        Executable.Write(Path.Combine(_root, "npm"), """
            #!/usr/bin/env bash
            here=$(dirname "$0")
            [ ! -e "$here/refused" ] || [[ "npm $*" != *"$(cat "$here/refused")"* ]] || { echo "npm: no answer" >&2; exit 1; }
            [ "$*" = "view @nsail/ui versions time --json" ] || { echo "npm: unexpected $*" >&2; exit 2; }
            cat "$here/npm.json"
            """);
        Executable.Write(Path.Combine(_root, "gh"), $$"""
            #!/usr/bin/env bash
            here=$(dirname "$0")
            case "$1 $2" in "issue "*|"project item-"*) printf '%s\0' "$@" > "$here/$1-$2" ;; esac
            [ ! -e "$here/refused" ] || [[ "gh $*" != *"$(cat "$here/refused")"* ]] || { echo "gh: no answer" >&2; exit 1; }
            case "$*" in
              "api repos/nsail-ar/nsail/contents/src/Apps/Site/NSail.Site.Astro/package.json?ref=main "*) cat "$here/site.json" ;;
              "api repos/nsail-ar/nsail/contents/Directory.Build.props?ref=main "*) cat "$here/props" ;;
              "api --paginate repos/nsail-ar/nsail/issues?state=open"*) cat "$here/issues.json" ;;
              "project view 1 "*) echo '{"id":"PROJECT"}' ;;
              "project field-list 1 "*) echo '{"fields":[{"id":"TITLE","name":"Title"},{"id":"STATUS","name":"Status","options":[{"id":"BACKLOG","name":"Backlog"},{"id":"READY","name":"Ready"}]}]}' ;;
              "project item-add 1 "*) echo '{"id":"ITEM"}' ;;
              "project item-edit "*|"issue close "*) ;;
              "issue create "*) echo {{Url}} ;;
              *) echo "gh: unexpected $*" >&2; exit 2 ;;
            esac
            """);
        SiteNames("0.1.2315", "0.1.2315");
        Pin("0.1.2582");
        NpmHolds(("0.1.999", 60), ("0.1.2315", 8), ("0.1.2445", 4));
        OpenIssues();
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    [FactOn("unix")]
    public void ASiteBehindNpmForMoreThanAWeekGetsOneStoryInReady()
    {
        var (code, output) = Run();

        Assert.True(code == 0, output);
        Assert.Contains($"opened {Url}", output);
        Assert.EndsWith(" 0.1.2445", After(Call("issue-create"), "--title").Single());
        Assert.Equal([Url], After(Call("project-item-add"), "--url"));
        var stage = Call("project-item-edit");
        Assert.Equal(["PROJECT"], After(stage, "--project-id"));
        Assert.Equal(["ITEM"], After(stage, "--id"));
        Assert.Equal(["STATUS"], After(stage, "--field-id"));
        Assert.Equal(["READY"], After(stage, "--single-select-option-id"));
        Assert.False(Called("issue-close"));
    }

    [FactOn("unix")]
    public void TheVersionNamedIsTheNewestUpToThePin()
    {
        NpmHolds(("0.1.2315", 8), ("0.1.2445", 4), ("0.1.2582", 2), ("0.1.2601", 1));
        Pin("0.1.2600");

        var (code, output) = Run();

        Assert.True(code == 0, output);
        Assert.EndsWith(" 0.1.2582", After(Call("issue-create"), "--title").Single());
    }

    [FactOn("unix")]
    public void AVersionNpmNoLongerServesIsNotNamed()
    {
        NpmHolds(["0.1.2315", "0.1.2445"], ("0.1.2315", 8), ("0.1.2445", 4), ("0.1.2522", 3));

        var (code, output) = Run();

        Assert.True(code == 0, output);
        Assert.EndsWith(" 0.1.2445", After(Call("issue-create"), "--title").Single());
    }

    [FactOn("unix")]
    public void TheStoryCanBeBuiltAsItIsWritten()
    {
        var (code, output) = Run();

        Assert.True(code == 0, output);
        var create = Call("issue-create");
        Assert.Equal(["nsail-ar/nsail"], After(create, "-R"));
        Assert.Equal(["area:site", "claude:sonnet", "size:s", "no-walk"], After(create, "--label"));
        var body = After(create, "--body").Single();
        Assert.Equal(["## Summary", "## Acceptance Criteria", "## Notes"], body.Split('\n').Where(line => line.StartsWith('#')));
        Assert.Contains("`@nsail/stack` and `@nsail/ui` are both at exactly 0.1.2445, in `src/Apps/Site/NSail.Site.Astro/package.json` and in the root `package-lock.json`", body);
        Assert.Contains("the ceiling is set again to the page's new weight in the same PR", body);
        Assert.Contains("Keeps: the Site builds", body);
    }

    [TheoryOn("unix")]
    [InlineData("0.1.2445", "0.1.2582")]
    [InlineData("0.1.2315", "0.1.2400")]
    public void ASiteAtTheNewestVersionGetsNoStory(string site, string pin)
    {
        SiteNames(site, site);
        Pin(pin);
        NpmHolds(("0.1.2315", 30), ("0.1.2445", 20));

        NoStory("the Site is at the newest version already");
    }

    [FactOn("unix")]
    public void AVersionNpmTookWithinTheWeekGetsNoStory()
    {
        NpmHolds(("0.1.2315", 6.99), ("0.1.2445", 1));

        NoStory("has been on npm for 7 days or less");
    }

    [TheoryOn("unix")]
    [InlineData(OwnTitle, "reworded")]
    [InlineData("reworded", "text\n\n<!-- react-packages-behind -->")]
    public void AStoryStillOpenGetsNoSecondOne(string title, string body)
    {
        OpenIssues(new { title = "another", body = (string?)null, html_url = "other" }, new { title, body = (string?)body, html_url = Url });

        NoStory($"one this run opened before is still open ({Url})");
    }

    [FactOn("unix")]
    public void APullRequestIsNotTheOpenStory()
    {
        OpenIssues(new { title = OwnTitle, body = "", html_url = "pr", pull_request = new { url = "pr" } });

        var (code, output) = Run();

        Assert.True(code == 0, output);
        Assert.True(Called("issue-create"));
    }

    [TheoryOn("unix")]
    [InlineData("npm view")]
    [InlineData("package.json")]
    [InlineData("Directory.Build.props")]
    [InlineData("issues?state=open")]
    [InlineData("project view")]
    [InlineData("project field-list")]
    public void ASilentNpmOrGitHubIsRedAndOpensNothing(string refused)
    {
        Refuse(refused);

        RedWithNoStory("no answer");
    }

    [TheoryOn("unix")]
    [InlineData("^0.1.2315", "^0.1.2315")]
    [InlineData("0.1.2315", "0.1.2377")]
    [InlineData("0.1.2315", null)]
    [InlineData(null, null)]
    public void ASiteWithNoOneExactVersionIsRedAndOpensNothing(string? stack, string? ui)
    {
        SiteNames(stack, ui);

        RedWithNoStory("::error::the Site names no one exact version");
    }

    [FactOn("unix")]
    public void ANamedVersionNpmNeverTookIsRedAndOpensNothing()
    {
        SiteNames("0.1.2316", "0.1.2316");

        RedWithNoStory("::error::npm does not say when it took 0.1.2316");
    }

    [TheoryOn("unix")]
    [InlineData("project item-add")]
    [InlineData("project item-edit")]
    public void AStoryTheBoardRefusesIsClosedAndRed(string refused)
    {
        Refuse(refused);

        var (code, output) = Run();

        Assert.NotEqual(0, code);
        Assert.Contains($"::error::the board did not take {Url} into Ready", output);
        Assert.Equal(Url, Call("issue-close")[2]);
    }

    void NoStory(string reason)
    {
        var (code, output) = Run();

        Assert.True(code == 0, output);
        Assert.Contains(reason, output);
        Assert.False(Called("issue-create"));
    }

    void RedWithNoStory(string reason)
    {
        var (code, output) = Run();

        Assert.NotEqual(0, code);
        Assert.Contains(reason, output);
        Assert.False(Called("issue-create"));
    }

    void SiteNames(string? stack, string? ui)
    {
        var dependencies = new Dictionary<string, string?> { ["@nsail/iam"] = "*", ["@nsail/stack"] = stack, ["@nsail/ui"] = ui };
        Write("site.json", JsonSerializer.Serialize(new { dependencies = dependencies.Where(d => d.Value is not null).ToDictionary() }));
    }

    void Pin(string version)
    {
        Write("props", $"<Project>\n  <PropertyGroup>\n    <NSailStackVersion>{version}</NSailStackVersion>\n  </PropertyGroup>\n</Project>\n");
    }

    void NpmHolds(params (string Version, double Days)[] taken)
    {
        NpmHolds([.. taken.Select(t => t.Version)], taken);
    }

    void NpmHolds(string[] versions, params (string Version, double Days)[] taken)
    {
        var time = taken.ToDictionary(t => t.Version, t => DateTime.UtcNow.AddDays(-t.Days).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"));
        time["created"] = time["modified"] = "2026-10-15T21:19:16.068Z";
        Write("npm.json", JsonSerializer.Serialize(new { versions, time }));
    }

    void OpenIssues(params object[] issues)
    {
        Write("issues.json", JsonSerializer.Serialize(issues));
    }

    // The call whose words hold these gets no answer.
    void Refuse(string words)
    {
        Write("refused", words);
    }

    void Write(string name, string text)
    {
        File.WriteAllText(Path.Combine(_root, name), text);
    }

    bool Called(string call)
    {
        return File.Exists(Path.Combine(_root, call));
    }

    string[] Call(string call)
    {
        return File.ReadAllText(Path.Combine(_root, call)).Split('\0')[..^1];
    }

    static string[] After(string[] call, string option)
    {
        return [.. call.Zip(call.Skip(1)).Where(pair => pair.First == option).Select(pair => pair.Second)];
    }

    (int Code, string Output) Run()
    {
        var start = new ProcessStartInfo("bash", [Path.Combine(AppContext.BaseDirectory, "react-packages-behind.sh")]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.Environment["PATH"] = _root + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }
}
