// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>The sign-in page's «or continue with» line is an NsText wearing
/// <c>ns-sign-in-divider</c>: its words centred on one line between two rules that run out to
/// the block's edges. bUnit lays nothing out, so the look is read off the shipped stylesheet and
/// where it lands is the sign-in page's walk.</summary>
public sealed class SignInDividerTests
{
    /// <summary>AC1: the text is a row on one line, and a rule on each side grows to the edge.
    /// </summary>
    [Fact]
    public void TheWordsSitOnOneLineBetweenTwoRulesThatReachTheEdges()
    {
        var css = Uncommented(HouseStylesheet.Read());

        var divider = Body(css, @"\.ns-sign-in-divider");
        Assert.Matches(@"display:\s*flex;", divider);
        Assert.Matches(@"align-items:\s*center;", divider);
        Assert.Matches(@"width:\s*100%;", divider);
        Assert.Matches(@"white-space:\s*nowrap;", divider);

        var rule = Body(css, @"\.ns-sign-in-divider::before,\s*\.ns-sign-in-divider::after");
        Assert.Matches(@"content:\s*"""";", rule);
        Assert.Matches(@"flex:\s*1 1 0;", rule);
        Assert.Matches(@"border-top:\s*1px solid", rule);
    }

    /// <summary>AC2: the rules are the providers' outline colour and the words the muted rank.
    /// </summary>
    [Fact]
    public void TheRulesWearTheProvidersOutlineAndTheWordsTheMutedRank()
    {
        var css = Uncommented(HouseStylesheet.Read());

        var outline = Regex.Match(
            Body(css, @"\.ns-sign-in-providers \.mud-button-root\.mud-button-filled"),
            @"border:\s*1px solid (?<colour>var\([^)]*\));");
        Assert.True(outline.Success, "the providers' buttons are no longer outlined.");

        var rule = Body(css, @"\.ns-sign-in-divider::before,\s*\.ns-sign-in-divider::after");
        Assert.Contains($"border-top: 1px solid {outline.Groups["colour"].Value};", rule, StringComparison.Ordinal);

        Assert.Matches(@"color:\s*var\(--mud-palette-text-secondary\);", Body(css, @"\.ns-sign-in-divider"));
    }

    /// <summary>K2: the class is the sign-in block's alone — every selector naming it names only
    /// it, and nothing in the Stack wears it.</summary>
    [Fact]
    public void OnlyTheSignInPageWearsTheClass()
    {
        var css = Uncommented(HouseStylesheet.Read());

        var selectors = Regex.Matches(css, @"(?:^|\})\s*(?<selectors>[^{}]*\.ns-sign-in-divider[^{}]*)\{")
            .SelectMany(x => x.Groups["selectors"].Value.Split(','))
            .Select(x => x.Trim())
            .ToList();

        Assert.NotEmpty(selectors);
        Assert.All(selectors, x => Assert.Matches(@"^\.ns-sign-in-divider(::before|::after)?$", x));

        var wearers = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "src"), "*.razor", SearchOption.AllDirectories)
            .Where(x => File.ReadAllText(x).Contains("ns-sign-in-divider", StringComparison.Ordinal));

        Assert.Empty(wearers);
    }

    static string Body(string css, string selector)
    {
        var rule = Regex.Match(css, @"(?:^|\})\s*" + selector + @"\s*\{(?<body>[^}]*)\}");

        Assert.True(rule.Success, $"ns-mud.css no longer carries a rule for '{selector}'.");

        return rule.Groups["body"].Value;
    }

    static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "NSail.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("NSail.sln was not found.");
    }

    static string Uncommented(string css)
    {
        return Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
    }
}
