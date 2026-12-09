// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Components.Tests.Fixtures;
using Xunit;

namespace NSail.Components.Tests;

public sealed class FieldLabelWrapTests
{
    const string Label = @"\.mud-input-control > \.mud-input-control-input-container > label\.mud-input-label\.mud-input-label-inputcontrol";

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
        Assert.Matches(@"margin-bottom:\s*calc\(2\.5rem - 1lh\);", label);
        var box = @"\.mud-input-control > \.mud-input-control-input-container:has\(> label\.mud-input-label-outlined\) > \.mud-input";

        Assert.Matches(@"grid-area:\s*1 / 1;", Body(css, box));
        Assert.DoesNotContain("align-items", Body(css, box));
        Assert.Matches(@"align-self:\s*flex-end;", Body(css, box + @" > \.mud-input-slot"));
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
