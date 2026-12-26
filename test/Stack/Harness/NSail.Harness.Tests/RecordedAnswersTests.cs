// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;

namespace NSail.Harness.Tests;

public partial class RecordedAnswersTests
{
    public static TheoryData<string> Names => [.. Answers.Select(f => f.Name)];

    static IEnumerable<FieldInfo> Answers => typeof(RecordedAnswers).GetFields(BindingFlags.Public | BindingFlags.Static);

    [Theory]
    [MemberData(nameof(Names))]
    public void ARecordedAnswerHoldsNoTokenAndNobodysAddress(string name)
    {
        var text = (string)Answers.Single(f => f.Name == name).GetRawConstantValue()!;

        Assert.Empty(Private(text));
    }

    [Theory]
    [InlineData("ghs_16C7e42F292c6912E7710c838347Ae178B4a")]
    [InlineData("github_pat_11AAAAAAA0")]
    [InlineData("someone@example.com")]
    [InlineData("192.0.2.17")]
    [InlineData("2001:db8::8a2e:370:7334")]
    public void AnAnswerThatHoldsOneIsCaught(string held)
    {
        Assert.Equal([held], Private($$"""{"message":"API rate limit exceeded for {{held}}. (But here's the good news)"}"""));
    }

    static List<string> Private(string text)
    {
        return Secret().Matches(text).Select(m => m.Value)
            .Concat(Numbers().Matches(text).Select(m => m.Value.Trim('.'))
                .Where(n => (n.Count(c => c == '.') == 3 || n.Count(c => c == ':') > 1) && IPAddress.TryParse(n, out _)))
            .ToList();
    }

    [GeneratedRegex(@"\bgh[a-z]_\w+|\bgithub_pat_\w+|[\w.+-]+@[\w-]+\.\w+")]
    private static partial Regex Secret();

    [GeneratedRegex("[0-9a-fA-F:.]+")]
    private static partial Regex Numbers();
}
