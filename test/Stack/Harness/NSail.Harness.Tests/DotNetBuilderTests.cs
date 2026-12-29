// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Builds;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// What a change affects: the owning projects and every project that references them, transitively,
// or the whole solution when nothing narrower can be proven.
public class DotNetBuilderTests
{
    static readonly string[] Solution = ["src/Kit/Kit.csproj", "src/App/App.csproj", "test/Kit.Tests/Kit.Tests.csproj", "test/App.E2E/App.E2E.csproj"];

    static readonly Dictionary<string, string[]> Refs = new()
    {
        ["src/App/App.csproj"] = ["src/Kit/Kit.csproj"],
        ["test/Kit.Tests/Kit.Tests.csproj"] = ["src/Kit/Kit.csproj"],
        ["test/App.E2E/App.E2E.csproj"] = ["src/App/App.csproj"],
    };

    static IReadOnlyList<string>? Affected(params string[] changed)
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln", Roots = ["src", "test"] }, 4);
        var onDisk = Solution.Append("src/Orphan/Orphan.csproj").ToHashSet();
        return builder.Closure(changed, Solution, onDisk.Contains, p => Refs.GetValueOrDefault(p) ?? []);
    }

    // A test project is an integration one by what it references, itself or through a project it
    // references: the gate builds it and leaves its run to the integration suite.
    [Fact]
    public void ATestProjectThatReferencesWhatIntegrationNamesIsLeftOutOfTheGate()
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln", Integration = ["Acme.Data.Testing"] }, 4);
        var named = new Dictionary<string, (IReadOnlyList<string>, IReadOnlyList<string>)>
        {
            ["test/Kit.Tests/Kit.Tests.csproj"] = (["xunit", "Kit"], ["src/Kit/Kit.csproj"]),
            ["test/Kit.WebApi.Tests/Kit.WebApi.Tests.csproj"] = (["xunit", "acme.data.testing"], []),
            ["test/App.Web.Tests/App.Web.Tests.csproj"] = (["xunit", "Support"], ["test/Support/Support.csproj"]),
            ["test/Support/Support.csproj"] = (["Acme.Data.Testing"], []),
            ["src/Kit/Kit.csproj"] = ([], []),
        };
        string[] tests = ["test/Kit.Tests/Kit.Tests.csproj", "test/Kit.WebApi.Tests/Kit.WebApi.Tests.csproj", "test/App.Web.Tests/App.Web.Tests.csproj"];

        Assert.Equal(["test/Kit.WebApi.Tests/Kit.WebApi.Tests.csproj", "test/App.Web.Tests/App.Web.Tests.csproj"], builder.IntegrationOf(tests, p => named[p]));
        Assert.Empty(new DotNetBuilder(new BuildOptions { Solution = "S.sln" }, 4).IntegrationOf(tests, p => named[p]));
    }

    [Fact]
    public void AChangeAffectsItsProjectAndEveryoneAboveIt()
    {
        Assert.Equal(["src/App/App.csproj", "src/Kit/Kit.csproj", "test/App.E2E/App.E2E.csproj", "test/Kit.Tests/Kit.Tests.csproj"], Affected("src/Kit/Parts/Thing.cs"));
        Assert.Equal(["src/App/App.csproj", "test/App.E2E/App.E2E.csproj"], Affected("src/App/Page.razor"));
    }

    [Fact]
    public void ProseOutsideTheRootsOrOwnedByNoProjectBuildsNothing()
    {
        Assert.Empty(Affected("docs/guide.md", "src/App/docs/notes.md".Replace("src/App/", "src/Docs/"))!);
    }

    [Fact]
    public void BuildConfigurationOrAnUnprovableFileBuildsEverything()
    {
        Assert.Null(Affected("Directory.Build.props"));
        Assert.Null(Affected("S.sln"));
        Assert.Null(Affected("NuGet.Config"));
        Assert.Null(Affected(".editorconfig"));
        Assert.Null(Affected("src/Kit/.editorconfig"));
        Assert.Null(Affected("Directory.Build.rsp"));
        Assert.Null(Affected("eng/Rules.globalconfig"));
        Assert.Null(Affected(".github/workflows/x.yml"));
        Assert.Null(Affected("src/Loose/file.cs"));
        Assert.Null(Affected("src/Orphan/Orphan.cs"));
    }

    const string LinkedFile = "test/Shared/Ui/KnownReds.cs";

    static CompileLinks Links(params (string At, string Xml)[] files)
    {
        var texts = files.ToDictionary(f => f.At, f => f.Xml);
        return new CompileLinks([.. texts.Keys.Where(f => f.EndsWith(".csproj", StringComparison.Ordinal))], [.. texts.Keys.Where(f => !f.EndsWith(".csproj", StringComparison.Ordinal))], f => texts.GetValueOrDefault(f));
    }

    static string Item(string include, string kind = "Compile")
    {
        return $"<Project><ItemGroup><{kind} Include=\"{include}\" /></ItemGroup></Project>";
    }

    // A file no project sits above touches the projects that compile it by link, and what builds on them.
    [Fact]
    public void ALinkedFileTouchesTheProjectsThatLinkIt()
    {
        var links = Links(
            ("test/App.E2E/App.E2E.csproj", Item(@"..\Shared\Ui\KnownReds.cs")),
            ("test/Kit.Tests/Kit.Tests.csproj", Item(@"..\Shared\**\*.cs")),
            ("src/Kit/Kit.csproj", Item(@"..\Shared\Other.cs")),
            ("Directory.Build.targets", Item(@"$(MSBuildThisFileDirectory)test\Shared\Culture.cs")));
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln", Roots = ["src", "test"] }, 4);

        Assert.Equal(["test/App.E2E/App.E2E.csproj", "test/Kit.Tests/Kit.Tests.csproj"],
            builder.Closure([LinkedFile], Solution, Solution.ToHashSet().Contains, p => Refs.GetValueOrDefault(p) ?? [], linked: links.Of));
        Assert.Null(builder.Closure(["test/Shared/Culture.cs"], Solution, Solution.ToHashSet().Contains, p => Refs.GetValueOrDefault(p) ?? [], linked: links.Of));
        Assert.Null(builder.Closure(["test/Loose/Nobody.cs"], Solution, Solution.ToHashSet().Contains, p => Refs.GetValueOrDefault(p) ?? [], linked: links.Of));
    }

    // What is not proven to be all that uses the file is no answer: a shared file's link, whatever its
    // path is written from, a path with a property, or a file nobody compiles.
    [Fact]
    public void ALinkThatMayReachMoreProjectsProvesNothing()
    {
        var own = ("test/App.E2E/App.E2E.csproj", Item(@"..\Shared\Ui\KnownReds.cs"));

        Assert.Equal(["test/App.E2E/App.E2E.csproj"], Links(own).Of(LinkedFile));
        Assert.Empty(Links(own, ("Directory.Build.props", Item(@"$(MSBuildThisFileDirectory)test\Shared\Ui\*.cs"))).Of(LinkedFile));
        Assert.Empty(Links(own, ("test/Directory.Build.targets", Item(@"..\Shared\Ui\KnownReds.cs"))).Of(LinkedFile));
        Assert.Empty(Links(own, ("src/Kit/Kit.csproj", Item(@"$(Shared)\KnownReds.cs"))).Of(LinkedFile));
        Assert.Empty(Links(("src/Kit/Kit.csproj", Item(@"..\..\test\Shared\Ui\KnownReds.cs", "None"))).Of(LinkedFile));
    }

    // A run plans no more than the clock holds past one hang cut, so the cut is never shortened to fit.
    [Theory]
    [InlineData(45, 2100)]
    [InlineData(17, 420)]
    [InlineData(10, 0)]
    [InlineData(8, -120)]
    public void ASelectedRunLeavesTheClockRoomToCutAHungTest(int left, double seconds)
    {
        Assert.Equal(seconds, DotNetBuilder.RoomFor(TimeSpan.FromMinutes(left)));
    }

    [Fact]
    public void EveryTestRunningWhenItsHostWasCutIsNamed()
    {
        Assert.Equal(["A.Tests.One", "A.Tests.Two"], DotNetBuilder.Unended("x\nThe test running when the crash occurred: \nA.Tests.One\nA.Tests.Two\n\nThis test may, or may not be the source of the crash.\n"));
        Assert.Empty(DotNetBuilder.Unended("  Failed A.Tests.One [1 s]\n"));
    }

    static IReadOnlyList<string>? Owned(BuildOptions options, params string[] changed)
    {
        var builder = new DotNetBuilder(options, 4);
        return builder.Closure(changed, Solution, Solution.ToHashSet().Contains, p => Refs.GetValueOrDefault(p) ?? []);
    }

    [Fact]
    public void AFileUnderAnOwnersFolderSeedsItsProject()
    {
        var options = new BuildOptions { Solution = "S.sln", Roots = ["src", "test"], Owners = new() { ["web/client"] = "src/App/App.csproj", ["web/client/kit"] = "src/Kit/Kit.csproj" } };

        Assert.Equal(["src/App/App.csproj", "test/App.E2E/App.E2E.csproj"], Owned(options, "web/client/page.ts"));
        Assert.Equal(["src/App/App.csproj", "src/Kit/Kit.csproj", "test/App.E2E/App.E2E.csproj", "test/Kit.Tests/Kit.Tests.csproj"], Owned(options, "web/client/kit/x.ts"));
        Assert.Null(Owned(options, "web/other/page.ts"));
        Assert.Null(Owned(new BuildOptions { Solution = "S.sln", Owners = new() { ["web"] = "src/Gone/Gone.csproj" } }, "web/a.ts"));
    }

    [Fact]
    public void AnUnbuiltPathBuildsNothingAndEverythingStillWins()
    {
        var options = new BuildOptions { Solution = "S.sln", Roots = ["src", "test"], Unbuilt = [".github/**", "assets", "src/App/*.png"], Owners = new() { ["src/App/static"] = "src/App/App.csproj" } };

        Assert.Empty(Owned(options, ".github/workflows/x.yml", ".github/CODEOWNERS", "assets/logo.svg", "src/App/icon.png")!);
        Assert.Equal(["src/App/App.csproj", "src/Kit/Kit.csproj", "test/App.E2E/App.E2E.csproj", "test/Kit.Tests/Kit.Tests.csproj"], Owned(options, ".github/x.yml", "src/Kit/A.cs"));
        Assert.Null(Owned(new BuildOptions { Solution = "S.sln", Unbuilt = ["config/**"], Everything = ["*.props", "config/build.json"] }, "config/build.json"));
        Assert.Null(Owned(options, "Directory.Build.props", ".github/x.yml"));
    }

    // What the Npm scripts judge builds the whole solution, so they run: a folder, a glob, a name anywhere,
    // even over Unbuilt, Owners and Markdown.
    [Fact]
    public void AnEverythingFolderOrGlobBuildsTheWholeSolution()
    {
        var options = new BuildOptions
        {
            Solution = "S.sln",
            Roots = ["src", "test"],
            Unbuilt = [".claude-plugin"],
            Owners = new() { ["web/client"] = "src/App/App.csproj" },
            Everything = ["package.json", ".claude-plugin", "web/client", "plugins/kit/skills/*/SKILL.md"],
        };

        Assert.Null(Owned(options, ".claude-plugin/marketplace.json"));
        Assert.Null(Owned(options, "web/client/page.ts"));
        Assert.Null(Owned(options, "plugins/kit/skills/new/SKILL.md"));
        Assert.Null(Owned(options, "src/App/package.json"));
        Assert.Empty(Owned(options, "plugins/kit/doctrine/page.md", ".claude-plugin.md")!);
        Assert.Equal(["src/App/App.csproj", "test/App.E2E/App.E2E.csproj"], Owned(options, "src/App/Page.razor"));
    }

    [Fact]
    public void TheSolutionNamesItsProjectsInEitherFormat()
    {
        var sln = "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Kit\", \"src\\Kit\\Kit.csproj\", \"{1}\"\nProject(\"{2150E333-8FDC-42A3-9474-1A3956D46DE8}\") = \"src\", \"src\", \"{2}\"\n";
        var slnx = "<Solution><Folder Name=\"/src/\"><Project Path=\"src/Kit/Kit.csproj\" /></Folder></Solution>";

        Assert.Equal(["src/Kit/Kit.csproj"], DotNetBuilder.ProjectsIn(sln, ""));
        Assert.Equal(["src/Kit/Kit.csproj"], DotNetBuilder.ProjectsIn(slnx, ""));
    }

    const string Before = "﻿\r\nMicrosoft Visual Studio Solution File, Format Version 12.00\r\n# Visual Studio Version 17\r\nVisualStudioVersion = 17.0.1\r\n"
        + "Project(\"{2150E333-8FDC-42A3-9474-1A3956D46DE8}\") = \"src\", \"src\", \"{00000000-0000-0000-0000-000000000001}\"\r\nEndProject\r\n"
        + "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Kit\", \"src\\Kit\\Kit.csproj\", \"{00000000-0000-0000-0000-00000000000A}\"\r\nEndProject\r\n"
        + "Global\r\n\tGlobalSection(ProjectConfigurationPlatforms) = postSolution\r\n"
        + "\t\t{00000000-0000-0000-0000-00000000000A}.Debug|Any CPU.ActiveCfg = Debug|Any CPU\r\n"
        + "\tEndGlobalSection\r\n\tGlobalSection(NestedProjects) = preSolution\r\n"
        + "\t\t{00000000-0000-0000-0000-00000000000A} = {00000000-0000-0000-0000-000000000001}\r\n"
        + "\tEndGlobalSection\r\nEndGlobal\r\n";

    // A new kit as Visual Studio writes it: a folder, two projects (one with a section of its own), their configurations and nesting.
    static string WithBooks(string text)
    {
        return text
            .Replace("VisualStudioVersion = 17.0.1", "VisualStudioVersion = 18.0.2", StringComparison.Ordinal)
            .Replace("EndProject\r\nGlobal\r\n", "EndProject\r\nProject(\"{2150E333-8FDC-42A3-9474-1A3956D46DE8}\") = \"Books\", \"Books\", \"{00000000-0000-0000-0000-000000000002}\"\r\n"
                + "\tProjectSection(SolutionItems) = preProject\r\n\t\tsrc\\Kits\\Books\\README.md = src\\Kits\\Books\\README.md\r\n\tEndProjectSection\r\nEndProject\r\n"
                + "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Books.Data\", \"src\\Kits\\Books\\Books.Data\\Books.Data.csproj\", \"{00000000-0000-0000-0000-00000000000B}\"\r\nEndProject\r\n"
                + "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Books.Tests\", \"test\\Books.Tests\\Books.Tests.csproj\", \"{00000000-0000-0000-0000-00000000000C}\"\r\nEndProject\r\n"
                + "Global\r\n", StringComparison.Ordinal)
            .Replace("\tEndGlobalSection\r\n\tGlobalSection(NestedProjects)", "\t\t{00000000-0000-0000-0000-00000000000B}.Debug|Any CPU.ActiveCfg = Debug|Any CPU\r\n"
                + "\t\t{00000000-0000-0000-0000-00000000000c}.Debug|Any CPU.ActiveCfg = Debug|Any CPU\r\n\tEndGlobalSection\r\n\tGlobalSection(NestedProjects)", StringComparison.Ordinal)
            .Replace("\tEndGlobalSection\r\nEndGlobal", "\t\t{00000000-0000-0000-0000-000000000002} = {00000000-0000-0000-0000-000000000001}\r\n"
                + "\t\t{00000000-0000-0000-0000-00000000000B} = {00000000-0000-0000-0000-000000000002}\r\n\tEndGlobalSection\r\nEndGlobal", StringComparison.Ordinal);
    }

    [Fact]
    public void ASolutionThatOnlyAddsAKitNamesTheKitsProjects()
    {
        Assert.Equal(["src/Kits/Books/Books.Data/Books.Data.csproj", "test/Books.Tests/Books.Tests.csproj"], DotNetBuilder.AddedOnly(Before, WithBooks(Before), ""));
    }

    [Fact]
    public void ASolutionThatChangesMoreThanItAddsIsUnprovable()
    {
        var reconfigured = WithBooks(Before).Replace("{00000000-0000-0000-0000-00000000000A}.Debug|Any CPU.ActiveCfg = Debug|Any CPU", "{00000000-0000-0000-0000-00000000000A}.Debug|Any CPU.ActiveCfg = Release|Any CPU", StringComparison.Ordinal);
        var removed = WithBooks(Before).Replace("Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Kit\", \"src\\Kit\\Kit.csproj\", \"{00000000-0000-0000-0000-00000000000A}\"\r\nEndProject\r\n", "", StringComparison.Ordinal);
        var moved = WithBooks(Before).Replace("{00000000-0000-0000-0000-00000000000A} = {00000000-0000-0000-0000-000000000001}", "{00000000-0000-0000-0000-00000000000A} = {00000000-0000-0000-0000-000000000002}", StringComparison.Ordinal);

        Assert.Null(DotNetBuilder.AddedOnly(Before, reconfigured, ""));
        Assert.Null(DotNetBuilder.AddedOnly(Before, removed, ""));
        Assert.Null(DotNetBuilder.AddedOnly(Before, moved, ""));
        Assert.Null(DotNetBuilder.AddedOnly(Before, WithBooks(Before).Replace("Format Version 12.00", "Format Version 12.00\r\n# a note", StringComparison.Ordinal), ""));
        Assert.Null(DotNetBuilder.AddedOnly(Before, Before, ""));
    }

    [Fact]
    public void AnSlnxThatOnlyAddsAKitNamesTheKitsProjects()
    {
        var before = "<Solution><Folder Name=\"/src/\"><Project Path=\"src/Kit/Kit.csproj\" /></Folder></Solution>";
        var after = "<Solution><Folder Name=\"/src/\"><Project Path=\"src/Kit/Kit.csproj\" /><Project Path=\"src/Books/Books.csproj\" /></Folder><Folder Name=\"/test/\"><Project Path=\"test/Books.Tests/Books.Tests.csproj\" /></Folder></Solution>";

        Assert.Equal(["src/Books/Books.csproj", "test/Books.Tests/Books.Tests.csproj"], DotNetBuilder.AddedOnly(before, after, ""));
        Assert.Null(DotNetBuilder.AddedOnly(before, after.Replace("<Project Path=\"src/Kit/Kit.csproj\" />", "", StringComparison.Ordinal), ""));
    }

    [Fact]
    public void ASolutionThatOnlyAddsAKitSeedsItsProjectsAndTheirDependents()
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln", Roots = ["src", "test"] }, 4);
        string[] solution = [.. Solution, "src/Books/Books.csproj", "test/Books.Tests/Books.Tests.csproj"];
        var refs = new Dictionary<string, string[]>(Refs) { ["test/Books.Tests/Books.Tests.csproj"] = ["src/Books/Books.csproj"] };

        var affected = builder.Closure(["S.sln", "src/Books/Books.csproj", "src/Books/Ledger.cs", "test/Books.Tests/Books.Tests.csproj"], solution,
            solution.ToHashSet().Contains, p => refs.GetValueOrDefault(p) ?? [], added: ["src/Books/Books.csproj", "test/Books.Tests/Books.Tests.csproj"]);

        Assert.Equal(["src/Books/Books.csproj", "test/Books.Tests/Books.Tests.csproj"], affected);
        Assert.Null(builder.Closure(["S.sln"], solution, solution.ToHashSet().Contains, p => refs.GetValueOrDefault(p) ?? []));
    }

    [Fact]
    public async Task AKitAddedToTheSolutionInGitBuildsOnlyTheKit()
    {
        var dir = Path.Combine(Path.GetTempPath(), "harness-affected-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            const string project = "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>";
            Write(dir, "S.sln", Before);
            Write(dir, "src/Kit/Kit.csproj", project);
            await Lanes.Shell.Git(dir, "init", "-q", "-b", "main");
            await Lanes.Shell.Git(dir, "add", ".");
            await Lanes.Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "base");
            var baseSha = (await Lanes.Shell.Git(dir, "rev-parse", "HEAD")).Trim();

            Write(dir, "S.sln", WithBooks(Before));
            Write(dir, "src/Kits/Books/Books.Data/Books.Data.csproj", project);
            Write(dir, "src/Kits/Books/README.md", "# Books");
            Write(dir, "test/Books.Tests/Books.Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"..\\..\\src\\Kits\\Books\\Books.Data\\Books.Data.csproj\" /></ItemGroup></Project>");
            await Lanes.Shell.Git(dir, "add", ".");
            await Lanes.Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "a kit");

            var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln", Roots = ["src", "test"] }, 4);

            Assert.Equal(["src/Kits/Books/Books.Data/Books.Data.csproj", "test/Books.Tests/Books.Tests.csproj"], await builder.Affected(dir, baseSha));
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
    }

    static void Write(string dir, string path, string text)
    {
        var full = Path.Combine(dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    // A release's publish is told its version as properties, which outrank the project's own.
    [Fact]
    public void APublishCarriesTheVersionItShips()
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln" }, 4);

        Assert.Equal(["publish", "src/App/App.csproj", "--configuration", "Release", "--output", "/work/publish/app", "--no-restore", "-p:Version=1.4.0", "-p:InformationalVersion=1.4.0", "-maxcpucount:4"],
            builder.PublishArgs("src/App/App.csproj", "1.4.0", "/work/publish/app"));
    }

    // A hung or starved unit test is cut and named inside the gate's default clock, the repository's
    // filter still applied.
    [Fact]
    public void TheGateCutsAHungUnitTestInsideItsClock()
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln", TestFilter = "Category!=Slow" }, 4);

        Assert.Equal(["test", "S.tests.slnf", "--configuration", "Release", "--no-build", "--verbosity", "minimal", "--blame-hang-timeout", "20m", "--blame-hang-dump-type", "none", "--filter", "Category!=Slow"],
            builder.UnitTestArgs("S.tests.slnf"));
        Assert.True(DotNetBuilder.HangMinutes < WorkerTypes.All["Verify"].Minutes);
    }

    [Fact]
    public void AGateWithNoTestFilterRunsEveryUnitTest()
    {
        var builder = new DotNetBuilder(new BuildOptions { Solution = "S.sln" }, 4);

        Assert.DoesNotContain("--filter", builder.UnitTestArgs("S.tests.slnf"));
    }

    [Fact]
    public void APathIsNormalized()
    {
        Assert.Equal("src/Kit/Kit.csproj", DotNetBuilder.Normalize("src/App/../Kit/./Kit.csproj"));
    }
}
