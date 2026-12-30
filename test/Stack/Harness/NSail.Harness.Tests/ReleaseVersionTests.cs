// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Tests;

// The version a cut ships: read from the product's tags and the commits that reach it, never typed.
public class ReleaseVersionTests
{
    static Task<string> Next(string[] tags, string[] subjects, params string[] onBoard)
    {
        return ReleaseVersion.Next("web/", tags, subjects, "app", tag => Task.FromResult(onBoard.Contains(tag)));
    }

    [Fact]
    public async Task TheFirstReleaseIsZeroOneZero()
    {
        Assert.Equal("0.1.0", await Next([], ["feat: a shop"]));
        // Another product's tags are not this one's.
        Assert.Equal("0.1.0", await Next(["api/v3.2.0", "webhooks/v1.0.0"], ["fix: a typo"]));
    }

    [Fact]
    public async Task OnlyRepairsIsAPatch()
    {
        Assert.Equal("1.2.4", await Next(["web/v1.2.3"], ["fix: the total rounds", "chore: bump", "docs: feat: not a type"]));
        Assert.Equal("1.2.4", await Next(["web/v1.2.3"], []));
    }

    [Fact]
    public async Task AFeatIsAMinor()
    {
        Assert.Equal("1.3.0", await Next(["web/v1.2.3"], ["fix: the total rounds", "feat: a cart"]));
        Assert.Equal("1.3.0", await Next(["web/v1.2.3"], ["feat(cart): coupons"]));
        Assert.Equal("1.3.0", await Next(["web/v1.2.3"], ["feat!: prices in cents"]));
        // The type is the whole word.
        Assert.Equal("1.2.4", await Next(["web/v1.2.3"], ["feature flags tidied", "features: a list"]));
    }

    // A story's commit is titled `{key}#{n}: {type}: ...`: the type is read past the story's name.
    [Fact]
    public async Task TheStorysNameComesOffBeforeTheTypeIsRead()
    {
        Assert.Equal("1.3.0", await Next(["web/v1.2.3"], ["app#412: feat: a cart"]));
        Assert.Equal("1.2.4", await Next(["web/v1.2.3"], ["app#412: fix: the total rounds"]));
        // Only this board's stories are named so.
        Assert.Equal("1.2.4", await Next(["web/v1.2.3"], ["other#412: feat: a cart", "app#x: feat: a cart"]));
    }

    [Fact]
    public async Task TheNewestTagIsTheHighestNumberNotTheLastString()
    {
        string[] tags = ["web/v0.9.0", "web/v0.10.0", "web/v0.2.11", "web/latest", "web/v0.11", "api/v7.0.0"];

        Assert.Equal("web/v0.10.0", ReleaseVersion.Last("web/", tags));
        Assert.Equal("0.10.1", await Next(tags, ["fix: the total rounds"]));
        Assert.Equal("0.11.0", await Next(tags, ["feat: a cart"]));
        Assert.Null(ReleaseVersion.Last("web/", ["api/v7.0.0"]));
    }

    // A repository that releases one thing tags the version alone: its line goes on from its newest
    // `v` tag, and a product's tags are not its own.
    [Fact]
    public async Task AnEmptyPrefixTagsTheVersionAlone()
    {
        string[] tags = ["v0.1.1698", "v0.1.1699", "v0.1.99", "optical/v0.130.0", "vnext"];

        Assert.Equal("v0.1.1699", ReleaseVersion.Last("", tags));
        Assert.Equal("v0.1.1700", ReleaseVersion.TagOf("", "0.1.1700"));
        Assert.Equal("0.1.1700", await ReleaseVersion.Next("", tags, ["fix: a lookup's width"], "app", _ => Task.FromResult(false)));
        Assert.Equal("0.2.0", await ReleaseVersion.Next("", tags, ["app#4940: feat: a pinned header"], "app", _ => Task.FromResult(false)));
    }

    // A packages cut keeps the line its pins read: a patch whatever the commits, the claimed number walked past.
    [Fact]
    public async Task APackagesCutIsAlwaysThePatch()
    {
        string[] tags = ["v0.1.1774", "v0.1.1775", "optical/v0.130.0"];

        Assert.Equal("0.1.1776", await ReleaseVersion.Next("", tags, ["app#4940: feat: a pinned header", "feat!: prices in cents"], "app", _ => Task.FromResult(false), patches: true));
        Assert.Equal("0.1.1777", await ReleaseVersion.Next("", tags, ["feat: a cart"], "app", tag => Task.FromResult(tag == "v0.1.1776"), patches: true));
        Assert.Equal("0.1.1777", await ReleaseVersion.Next("", [.. tags, "v0.1.1776"], ["feat: a cart"], "app", _ => Task.FromResult(false), patches: true));
        Assert.Equal("0.1.0", await ReleaseVersion.Next("", [], ["feat: a cart"], "app", _ => Task.FromResult(false), patches: true));
    }

    // A number a tag holds or the board's version names is never cut again: the patch walks past it.
    [Fact]
    public async Task AClaimedNumberIsWalkedPast()
    {
        Assert.Equal("1.2.6", await Next(["web/v1.2.3"], ["fix: the total rounds"], "web/v1.2.4", "web/v1.2.5"));
        Assert.Equal("1.3.1", await Next(["web/v1.2.3"], ["feat: a cart"], "web/v1.3.0"));
        // The first release too, when the board already named it.
        Assert.Equal("0.1.1", await Next([], [], "web/v0.1.0"));
        // Another product's version of the same number claims nothing here.
        Assert.Equal("1.2.4", await Next(["web/v1.2.3"], [], "api/v1.2.4"));

        var unclaimed = await ReleaseVersion.Unclaimed("web/", "1.2.4", ["web/v1.2.4", "web/v1.2.5"], tag => Task.FromResult(tag == "web/v1.2.6"));

        Assert.Equal("1.2.7", unclaimed);
    }

    // A build published with a suffix claims no number and is no version: neither the newest nor what the next follows.
    [Fact]
    public async Task ABuildWithASuffixIsNoVersionAndClaimsNone()
    {
        string[] tags = ["web/v1.2.3", "web/v1.3.0-rc.1", "web/v1.3.0-rc.2"];

        Assert.Equal("web/v1.2.3", ReleaseVersion.Last("web/", tags));
        Assert.Equal("1.3.0", await Next(tags, ["feat: a cart"]));
        Assert.All(["web/v1.3.0-rc.1", "v1.3.0-preview.12", "1.3.0-rc.1"], t => Assert.True(ReleaseVersion.PreRelease(t)));
        Assert.All(["web/v1.3.0", "1.3.0", "latest", "web/latest-rc.1"], t => Assert.False(ReleaseVersion.PreRelease(t)));
    }

    // An automatic number stays under the version a release issue asks for: the newest tag's next patch
    // where the one that follows would take or pass it, and none when that patch is the asked version.
    [Theory]
    [InlineData("feat: a cart", "1.4.0", "1.3.0")]
    [InlineData("feat: a cart", "1.3.0", "1.2.4")]
    [InlineData("feat: a cart", "1.2.9", "1.2.4")]
    [InlineData("fix: the total", "1.3.0", "1.2.4")]
    [InlineData("fix: the total", "1.2.4", null)]
    [InlineData("feat: a cart", "1.2.5", null)]
    public async Task AnAutomaticNumberStaysUnderTheVersionAsked(string subject, string asked, string? expected)
    {
        var next = await ReleaseVersion.NextUnder("web/", ["web/v1.2.3"], [subject], "app", tag => Task.FromResult(tag == "web/v1.2.4" && asked == "1.2.5"), asked);

        Assert.Equal(expected, next);
    }
}
