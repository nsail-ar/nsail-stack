// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using NSail.Harness.Claude;
using NSail.Harness.GitHub;
using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

public class ConfigurationTests
{
    static IConfigurationRoot Host()
    {
        return new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "harness-settings.json")).Build();
    }

    [Fact]
    public void ASampleCrewsConfigurationBindsAndValidates()
    {
        var config = Host();
        var o = config.GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;

        o.Validate();
        Assert.Equal("acme/app", o.DefaultRepository.Name);
        Assert.Equal("app", o.Key);
        // The releases run on one machine, which turns them on in its Local.
        Assert.Empty(o.Releases);
        Assert.Equal(["Admin", "Clinic", "Shop"], o.Workers.Values.Where(w => w.Type == "Release").Select(w => w.Product!).Order());
        Assert.Equal("release-shop.yml", o.Workers["release-shop"].Workflow);
        Assert.True(o.Gate);
        Assert.Equal(".github/builder-prompt.md", o.Seats[o.Workers["develop"].Seat!].PromptFile);
        Assert.Equal("${vars:QA_USER}", o.Workers["test"].Variables["QA_USER"]);
        Assert.Equal(["crew", "github-actions[bot]", "ana"], o.MarkerAuthors);
        Assert.Single(config.GetSection(ClaudeOptions.Section).Get<ClaudeOptions>()!.Plugins);

        var board = config.GetSection("Harness:Board").Get<GitHubBoardOptions>()!;
        Assert.Equal(("acme/app", 1, "Status"), (board.Repository, board.Project, board.StatusField));
    }

    [Fact]
    public void TheOldListOfBoardsFailsTheStartInsteadOfRunningOnNoBoard()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Harness:Boards:0:Provider"] = "GitHub" }).Build();

        var e = Assert.Throws<InvalidOperationException>(() => new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddHarness(config));
        Assert.Contains("Harness:Board", e.Message);
    }

    [Fact]
    public void ARepositoryWithoutALabelIsTheDefaultAndThereIsExactlyOne()
    {
        var o = new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = "o/a", Label = "area:a" }, new RepositoryOptions { Name = "o/b", Label = "area:b" }],
        };

        Assert.Throws<InvalidOperationException>(o.Validate);
    }

    [Fact]
    public void ASeatTakesAPromptOrAPromptFileNotBoth()
    {
        var o = new HarnessOptions
        {
            Repositories = [new RepositoryOptions { Name = "o/a" }],
            Seats = { ["builder"] = new AgentOptions { Prompt = "build it", PromptFile = "p.md" } },
            Workers = { ["dev"] = new WorkerOptions { Type = "Develop", Seat = "builder" } },
        };

        Assert.Contains("Seats:builder", Assert.Throws<InvalidOperationException>(o.Validate).Message);
    }

    // A product that names no header would be walked at its newest cut, which a tenant may not serve yet.
    [Fact]
    public void AProductWithNoHeaderNorTagOnlyFailsTheStartNamingIt()
    {
        var o = Valid(new LiveOptions { Tag = "shop/v" });

        var e = Assert.Throws<InvalidOperationException>(o.Validate);
        Assert.Contains("Shop", e.Message);
        Assert.Contains("Live.TagOnly", e.Message);
    }

    [Fact]
    public void AProductWithAHeaderThatAlsoDeclaresTagOnlyFailsTheStartNamingIt()
    {
        var o = Valid(new LiveOptions { Tag = "shop/v", Header = "X-App-Version", TagOnly = true });

        Assert.Contains("Shop", Assert.Throws<InvalidOperationException>(o.Validate).Message);
    }

    [Fact]
    public void AProductReadFromItsHeaderOrDeclaredTagOnlyPassesTheStart()
    {
        Valid(new LiveOptions { Tag = "shop/v", Header = "X-App-Version" }).Validate();
        Valid(new LiveOptions { Tag = "shop/v", TagOnly = true }).Validate();
    }

    // The walker's user and password go to no address but one a ring of the product answers at.
    [Theory]
    [InlineData("https://r7.shop.test", true)]
    [InlineData("https://R7.SHOP.Test/x", true)]
    [InlineData("https://r7.shop.test:443", true)]
    [InlineData("https://r7.shop.test:8443", false)]
    [InlineData("https://r7.shop.test:8443", true, "shop.test:8443")]
    [InlineData("https://r7.shop.test", false, "shop.test:8443")]
    [InlineData("https://shop.test", false)]
    [InlineData("https://evil-shop.test", false)]
    [InlineData("https://r7.shop.test.", false)]
    [InlineData("https://r7.shop.test.evil.net", false)]
    [InlineData("https://r7.shop.test@evil.net", false)]
    [InlineData("https://u:p@r7.shop.test", false)]
    [InlineData("https://evil.net/.shop.test", false)]
    [InlineData("https://evil.net#.shop.test", false)]
    [InlineData("https://evil.net\\.shop.test", false)]
    [InlineData("https://evil.net%2F.shop.test", false)]
    [InlineData("https://evil.net\uFF0F.shop.test", false)]
    [InlineData("https://evil.net\uFF03.shop.test", false)]
    [InlineData("https://evil.net\uFF1F.shop.test", false)]
    [InlineData("https://r7\u3002shop.test", false)]
    [InlineData("http://r7.shop.test", false)]
    [InlineData("//r7.shop.test", false)]
    [InlineData("https://ring.web.test", true, null, "https://ring.web.test")]
    [InlineData("https://ring.web.test:8443", false, null, "https://ring.web.test")]
    [InlineData("https://ring.web.test:8443", true, null, "https://ring.web.test:8443")]
    public void ARingAnswersOnlyUnderItsDomainOrAtItsUrl(string address, bool allowed, string? domain = "shop.test", string? url = null)
    {
        Assert.Equal(allowed, new RingOptions { Domain = domain, Url = url }.Allows(address));
    }

    static HarnessOptions Ringed(RingOptions ring, string? domain = "shop.test")
    {
        ring.Domain = domain;
        var o = Valid(new LiveOptions { Tag = "shop/v", Header = "X-App-Version" });
        o.Board.ReleaseLabel = "release";
        o.Products["shop"].Ring = ring;
        o.Ops.Rings = new RingDoorOptions { Url = "https://rings.ops.test", TokenFile = "/run/rings" };
        return o;
    }

    [Fact]
    public void AProductsRingIsUnsetOwnOrNone()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Products:shop:Name"] = "Shop",
            ["Products:web:Ring:Mode"] = "Own",
            ["Products:web:Ring:Url"] = "https://ring.web.test",
            ["Products:web:Ring:Domain"] = "web.test",
            ["Products:ops:Ring:Mode"] = "None",
        };
        var o = new HarnessOptions();
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build().Bind(o);

        Assert.Null(o.Products["shop"].Ring);
        Assert.Equal((RingMode.Own, "https://ring.web.test", "web.test"), (o.Products["web"].Ring!.Mode, o.Products["web"].Ring!.Url, o.Products["web"].Ring!.Domain));
        Assert.Equal(RingMode.None, o.Products["ops"].Ring!.Mode);
        Ringed(new RingOptions()).Validate();
        Ringed(new RingOptions { Url = "https://ring.shop.test" }, domain: null).Validate();
        var none = Ringed(new RingOptions { Mode = RingMode.None }, domain: null);
        none.Products["shop"].Tenant = "https://test.shop.test";
        none.Validate();
        // A ring a hand keeps is asked of no Ops.
        var kept = Ringed(new RingOptions { Url = "https://ring.shop.test" });
        kept.Ops.Rings = new RingDoorOptions();
        kept.Validate();
    }

    [Fact]
    public void ARingNothingCouldUseFailsTheStartNamingItsProduct()
    {
        var unlabelled = Ringed(new RingOptions());
        unlabelled.Board.ReleaseLabel = null;
        var unasked = Ringed(new RingOptions());
        unasked.Ops.Rings = new RingDoorOptions();
        var packed = Ringed(new RingOptions());
        var silent = Ringed(new RingOptions { Mode = RingMode.None });
        silent.Products["shop"].Tenant = "https://test.shop.test";
        silent.Products["shop"].Live = new LiveOptions { Tag = "shop/v", TagOnly = true };
        packed.Workers["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop", Packages = new PackagesOptions { Pack = "Shop.sln", Feed = "https://feed.example/index.json" } };
        var dashed = Ringed(new RingOptions());
        dashed.Workers["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop", Workflow = "release-shop.yml", TagPrefix = "shop-" };

        foreach (var (o, why) in new[]
        {
            (dashed, "its tags start with `shop-`"),
            (unlabelled, "ReleaseLabel"),
            (unasked, "neither Harness:Ops:Rings nor Harness:Ops names a Url"),
            (Ringed(new RingOptions { Mode = RingMode.None, Url = "https://ring.shop.test" }), "Ring.Mode is None"),
            (Ringed(new RingOptions { Url = "ring.shop.test" }), "no https address"),
            (Ringed(new RingOptions { Url = "http://ring.shop.test" }), "no https address"),
            (Ringed(new RingOptions(), domain: null), "nor the Domain"),
            (Ringed(new RingOptions(), domain: "https://shop.test"), "nor the Domain"),
            (Ringed(new RingOptions(), domain: "shop.test:none"), "nor the Domain"),
            (Ringed(new RingOptions(), domain: "sh\u00F6p.test"), "nor the Domain"),
            (Ringed(new RingOptions { Mode = RingMode.None }), "names no Tenant"),
            (Ringed(new RingOptions { Needs = new RingNeedsOptions { Repository = "acme/lib", Version = "1.0.0" } }), "Ring.Needs"),
            (packed, "cuts packages"),
            (silent, "Live.TagOnly"),
        })
        {
            var said = Assert.Throws<InvalidOperationException>(o.Validate).Message;
            Assert.Contains("Shop", said);
            Assert.Contains(why, said);
        }
    }

    static HarnessOptions Valid(LiveOptions live)
    {
        return new HarnessOptions
        {
            Board = new BoardOptions { Provider = "GitHub" },
            Repositories = [new RepositoryOptions { Name = "o/a" }],
            Seats = { ["qa"] = new AgentOptions { Prompt = "walk" } },
            Workers = { ["test"] = new WorkerOptions { Type = "Test", Seat = "qa" } },
            Products = { ["shop"] = new ProductOptions { Name = "Shop", Live = live } },
        };
    }

    [Fact]
    public void TheStoryKeyIsTheDefaultRepositorysNameUnlessTheBoardNamesOne()
    {
        var o = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/shop" }] };

        Assert.Equal("shop", o.Key);
    }

    [Fact]
    public void ANewStoryIsBuiltWhereItsOnlyAreaLabelRoutesIt()
    {
        var names = new StoryNames("app", ["story", "stack"]);
        var home = new GitHubRepository(null!, new RepositoryOptions { Name = "acme/app" }, names, "t");
        var stack = new GitHubRepository(null!, new RepositoryOptions { Name = "acme/framework", BranchPrefix = "stack" }, names, "t");
        var repos = new RepositorySet([(home, new RepositoryOptions { Name = home.Name }), (stack, new RepositoryOptions { Name = stack.Name, BranchPrefix = "stack", Label = "area:stack" })]);

        Assert.Same(stack, repos.RoutedBy(["area:stack", "p1"]));
        Assert.Same(stack, repos.RoutedBy(["area:stack", "p1"], new HashSet<string> { stack.Name }));
        Assert.Same(home, repos.RoutedBy(["area:shop"]));
        Assert.Same(home, repos.RoutedBy([]));
        Assert.Same(home, repos.Of("someone/else"));
    }

    [Fact]
    public void ATwoHalfStoryBuildsItsRoutedHalfFirstThenTheDefault()
    {
        var names = new StoryNames("app", ["story", "stack"]);
        var home = new GitHubRepository(null!, new RepositoryOptions { Name = "acme/app" }, names, "t");
        var stack = new GitHubRepository(null!, new RepositoryOptions { Name = "acme/framework", BranchPrefix = "stack" }, names, "t");
        var repos = new RepositorySet([(home, new RepositoryOptions { Name = home.Name }), (stack, new RepositoryOptions { Name = stack.Name, BranchPrefix = "stack", Label = "area:stack" })]);

        Assert.Same(stack, repos.RoutedBy(["area:stack", "area:shop"], new HashSet<string>()));
        Assert.Same(home, repos.RoutedBy(["area:stack", "area:shop"], new HashSet<string> { stack.Name }));
    }

    [Theory]
    [InlineData(".github/gate.sh", "bash", ".github/gate.sh base")]
    [InlineData("tools/gate.ps1", "pwsh", "-NoProfile -NonInteractive -File tools/gate.ps1 base")]
    [InlineData("dotnet", "dotnet", "test base")]
    public void AScriptRunsUnderItsInterpreterAndAnythingElseAsItIs(string run, string file, string args)
    {
        var command = new CommandOptions { Run = run, Args = run == "dotnet" ? ["test"] : [] };

        var line = Commands.Line(command, ["base"], "bash", "pwsh");

        Assert.Equal((file, args), (line.File, string.Join(' ', line.Args)));
    }

    [Fact]
    public async Task AReferenceResolvesAndOneThatResolvesToNothingLeavesItsVariableOut()
    {
        var file = Path.GetTempFileName();
        await File.WriteAllTextAsync(file, "secret\n");
        Environment.SetEnvironmentVariable("HARNESS_TEST_VAR", "from-env");
        try
        {
            var vars = await VariableReferences.Resolve(new Dictionary<string, string>
            {
                ["PLAIN"] = "5434",
                ["REPO"] = "${vars:QA_USER}",
                ["ENV"] = "x-${env:HARNESS_TEST_VAR}",
                ["FILE"] = $"${{file:{file}}}",
                ["MISSING"] = "${vars:NOPE}",
            }, (name, _) => Task.FromResult(name == "QA_USER" ? "qa@x" : null));

            Assert.Equal("5434", vars["PLAIN"]);
            Assert.Equal("qa@x", vars["REPO"]);
            Assert.Equal("x-from-env", vars["ENV"]);
            Assert.Equal("secret", vars["FILE"]);
            Assert.False(vars.ContainsKey("MISSING"));
        }
        finally
        {
            File.Delete(file);
            Environment.SetEnvironmentVariable("HARNESS_TEST_VAR", null);
        }
    }
}
