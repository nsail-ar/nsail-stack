// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Components.Tests.Fixtures;
using Xunit;

namespace NSail.Components.Tests;

public sealed class FieldLabelWrapTests
{
    const string Label = @"\.mud-input-control > \.mud-input-control-input-container > label\.mud-input-label\.mud-input-label-inputcontrol";
    const string Container = @"\.mud-input-control > \.mud-input-control-input-container:has\(> label\.mud-input-label-outlined\)";

    [Fact]
    public void AFieldLabelWrapsAndNeverEndsInAnEllipsis()
    {
        var body = Body(Css(), Label);

        Assert.Matches(@"white-space:\s*normal;", body);
        Assert.Matches(@"overflow:\s*visible;", body);
        Assert.Matches(@"text-overflow:\s*clip;", body);
        Assert.DoesNotContain("nowrap", body);
        Assert.DoesNotContain("ellipsis", body);
    }

    [Fact]
    public void TheOutlinedLabelTakesItsLinesInTheFieldsBoxFloatedAndResting()
    {
        var css = Css();
        var label = Body(css, Label + @"\.mud-input-label-outlined");

        Assert.Matches(@"position:\s*static;", label);
        Assert.Matches(@"margin-bottom:\s*-1lh;", label);
        var box = Container + @" > \.mud-input";

        Assert.Matches(@"display:\s*flex;", Body(css, box));
        Assert.Matches(@"position:\s*static;", Body(css, box));
        Assert.DoesNotContain("align-items", Body(css, box));
    }

    [Fact]
    public void AnOutlinedFieldsBaselineIsItsValuesLineWhateverLinesItsLabelTakes()
    {
        var css = Css();
        var container = Body(css, Container);
        var label = Body(css, Label + @"\.mud-input-label-outlined");

        Assert.Matches(@"display:\s*table;", container);
        Assert.Matches(@"table-layout:\s*fixed;", container);
        Assert.Matches(@"display:\s*table-caption;", label);
        Assert.Matches(@"caption-side:\s*top;", label);

        foreach (var placement in new[] { "grid", "order", "float" })
        {
            Assert.DoesNotMatch(@"(?:^|[\s;])" + placement + @"[a-z-]*\s*:", container + label + Body(css, Container + @" > \.mud-input"));
        }

        var floatedOrResting = Regex.Matches(css, @"(?<selector>[^{}]*label-outlined[^{}]*)\{(?<body>[^}]*)\}")
            .Where(rule => !rule.Groups["selector"].Value.Trim().StartsWith(".mud-input-control > .mud-input-control-input-container", StringComparison.Ordinal));

        foreach (var rule in floatedOrResting)
        {
            Assert.DoesNotMatch(@"(?:^|[\s;])(?:display|position|caption-side)\s*:", rule.Groups["body"].Value);
        }
    }

    [Fact]
    public void TheOutlinedBoxFillsItsFieldByAKeywordNeverAPercentage()
    {
        var container = Body(Css(), Container);

        Assert.DoesNotMatch(@"width:\s*[\d.]+%", container);
        Assert.Matches(@"width:\s*stretch;", container);
        Assert.Matches(@"width:\s*-webkit-fill-available;", container);
        Assert.Matches(@"table-layout:\s*fixed;", container);
        Assert.Matches(@"border-spacing:\s*0;", container);
    }

    [Fact]
    public void TheWrapSetsNothingAFittingLabelReads()
    {
        var css = Css();
        var bodies = Body(css, Label) + Body(css, Label + @"\.mud-input-label-outlined");

        foreach (var property in new[] { "font", "padding", "transform", "top", "left", "color", "line-height", "max-width" })
        {
            Assert.DoesNotMatch(@"(?:^|[\s;])" + property + @"\s*:", bodies);
        }
    }

    static string Css()
    {
        return Regex.Replace(HouseStylesheet.Read(), @"/\*.*?\*/", "", RegexOptions.Singleline);
    }

    static string Body(string css, string selector)
    {
        var rule = Regex.Match(css, @"(?:^|\})\s*" + selector + @"\s*\{(?<body>[^}]*)\}");

        Assert.True(rule.Success, $"ns-mud.css carries no rule for '{selector}'.");

        return rule.Groups["body"].Value;
    }
}
