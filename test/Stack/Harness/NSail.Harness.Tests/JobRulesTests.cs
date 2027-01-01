// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Agents;
using NSail.Harness.Claude;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

public class JobRulesTests
{
    static readonly DateTimeOffset T0 = new(2026, 10, 26, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TwoVoyageCommentsWithNoPushBetweenAreTwoDeadVoyages()
    {
        Assert.Equal(2, DevJob.Count([(null, T0.AddHours(1)), (null, T0.AddHours(2))], [], T0));
    }

    [Fact]
    public void APushWhileAVoyageRanForgivesTheVoyagesBeforeIt()
    {
        // The voyage that ran from 2h to 3h saw a push at 2.5h: it is alive, the count starts over.
        Assert.Equal(0, DevJob.Count([(T0, T0.AddHours(1)), (T0.AddHours(2), T0.AddHours(3))], [T0.AddHours(2.5)], T0));
        // One that does not say when it started spans from the last voyage's comment, as before.
        Assert.Equal(0, DevJob.Count([(null, T0.AddHours(1)), (null, T0.AddHours(3))], [T0.AddHours(2)], T0));
    }

    // The #5000 timeline: d93914e6 pushed by an earlier voyage, then two voyages dead with nothing pushed.
    [Fact]
    public void APushBeforeAVoyageStartedForgivesNothing()
    {
        var pushed = T0.AddMinutes(-30);
        Assert.Equal(2, DevJob.Count([(T0.AddMinutes(-13), T0.AddMinutes(6)), (T0.AddMinutes(7), T0.AddMinutes(20))], [pushed], null));
        Assert.Equal(2, DevJob.Count([(T0.AddMinutes(-13), T0.AddMinutes(6)), (T0.AddMinutes(7), T0.AddMinutes(20))], [pushed], T0.AddHours(-1)));
    }

    // A push between one voyage's comment and the next one's start is another hand's progress: the run
    // breaks there, and the next dead voyage is the first of a new one.
    [Fact]
    public void APushBetweenTwoVoyagesBreaksTheRun()
    {
        Assert.Equal(1, DevJob.Count([(T0, T0.AddHours(1)), (T0.AddHours(2), T0.AddHours(3))], [T0.AddHours(1.5)], null));
        Assert.Equal(2, DevJob.Count([(T0, T0.AddHours(1)), (T0.AddHours(2), T0.AddHours(3)), (T0.AddHours(4), T0.AddHours(5))], [T0.AddHours(1.5)], null));
    }

    [Theory]
    [InlineData("claude:opus", "opus")]
    [InlineData("claude:fable", "fable")]
    [InlineData("codex:gpt-5", "sonnet")]
    [InlineData("area:shop", "sonnet")]
    public void TheDriversLabelPicksTheModelElseTheSeatsOwn(string label, string model)
    {
        Assert.Equal(model, JobContext.ModelOf(new HashSet<string> { label }, "claude", "sonnet"));
    }

    [Fact]
    public void AModelNameTheCliLacksIsMappedAndAnAliasPassesThrough()
    {
        var claude = new ClaudeOptions { Models = { ["fable"] = "claude-fable-5-1" } };

        Assert.Equal("claude-fable-5-1", claude.ModelOf("fable"));
        Assert.Equal("opus", claude.ModelOf("opus"));
    }

    [Fact]
    public void TheUsageWallReadsFromTheStreamNotFromProse()
    {
        var wall = """
            {"type":"assistant","message":"the thread says you hit your weekly limit"}
            {"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":1792950000}}
            {"type":"result","result":"stopped","is_error":true}
            """;
        var prose = """{"type":"result","result":"I read that someone hit your weekly limit, carrying on"}""";

        var signals = StreamSignals.Read(wall);
        Assert.True(signals.QuotaRefused);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1792950000), signals.QuotaUntil);
        Assert.False(StreamSignals.Read(prose).QuotaRefused);
        Assert.True(StreamSignals.Read("""{"api_error":"usage_limit_reached"}""").QuotaRefused);
        Assert.True(StreamSignals.Read("""{"type":"result","api_error_status":429}""").QuotaRefused);
    }

    // As Claude Code ends a run whose API stopped answering: a synthetic assistant line, then the result.
    [Fact]
    public void TheApisFailureReadsFromTheResultNotFromProse()
    {
        var unanswered = """
            {"type":"assistant","message":{"model":"<synthetic>","content":[{"type":"text","text":"API Error: Can't reach the API server (EAI_AGAIN)"}]},"error":"server_error","is_api_error_message":true}
            {"type":"result","subtype":"success","is_error":true,"terminal_reason":"api_error","api_error_status":null,"result":"API Error: Can't reach the API server (EAI_AGAIN)"}
            """;

        Assert.Equal(new AgentApiFailure(null), StreamSignals.Read(unanswered).ApiFailure);
        Assert.Equal(new AgentApiFailure(529), StreamSignals.Read("""{"type":"result","is_error":true,"terminal_reason":"api_error","api_error_status":529}""").ApiFailure);
        Assert.Equal(new AgentApiFailure(500), StreamSignals.Read("""{"type":"result","is_error":true,"api_error_status":500}""").ApiFailure);
        // An answer is no failure of the API: a refusal of the request, the quota wall, a run that ended on its own.
        Assert.Null(StreamSignals.Read("""{"type":"result","is_error":true,"terminal_reason":"api_error","api_error_status":400}""").ApiFailure);
        Assert.Null(StreamSignals.Read("""{"type":"result","is_error":true,"terminal_reason":"api_error","api_error_status":429}""").ApiFailure);
        Assert.Null(StreamSignals.Read("""{"type":"result","terminal_reason":"completed","api_error_status":null,"result":"API Error: 500, the thread says"}""").ApiFailure);
        Assert.Null(StreamSignals.Read("""{"type":"result","terminal_reason":"max_turns","api_error_status":null}""").ApiFailure);
    }

    // As Claude Code ends a run at its last turn: the result line names it, by its subtype or by why it stopped.
    [Theory]
    [InlineData("""{"type":"result","subtype":"error_max_turns","is_error":true,"num_turns":200}""", true)]
    [InlineData("""{"type":"result","is_error":true,"terminal_reason":"max_turns"}""", true)]
    [InlineData("""{"type":"result","subtype":"success","terminal_reason":"completed","result":"error_max_turns"}""", false)]
    [InlineData("""{"type":"result","subtype":"error_during_execution","is_error":true}""", false)]
    [InlineData("""{"type":"assistant","subtype":"error_max_turns"}""", false)]
    public void ARunThatUsedAllItsTurnsIsReadOffItsResultLine(string line, bool spent)
    {
        Assert.Equal(spent, StreamSignals.Read(line).TurnsSpent);
    }

    // A run that ends by itself writes its result line, whatever ended it: a process with none and a failing exit was
    // killed or crashed. The wall and the harness's own time-out keep their endings.
    [Fact]
    public void ASeatWhoseProcessEndedWithNoResultLineNeverAnswered()
    {
        var killed = StreamSignals.Read("""{"type":"assistant","message":{"content":[{"type":"text","text":"reading the story"}]}}""");
        var answered = StreamSignals.Read("""{"type":"result","is_error":true,"terminal_reason":"max_turns","api_error_status":null}""");
        var walled = StreamSignals.Read("""{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":1792950000}}""");

        Assert.False(killed.Ended);
        Assert.True(answered.Ended);
        Assert.Equal(new AgentApiFailure(null, 137), ClaudeAgent.Died(killed, new Lanes.ShellResult(137, "", false)));
        Assert.Equal("gave no result: the agent's process ended first (exit 137)", new AgentApiFailure(null, 137).Said);
        Assert.Null(ClaudeAgent.Died(answered, new Lanes.ShellResult(1, "", false)));
        Assert.Null(ClaudeAgent.Died(walled, new Lanes.ShellResult(1, "", false)));
        Assert.Null(ClaudeAgent.Died(killed, new Lanes.ShellResult(-1, "", true)));
        Assert.Null(ClaudeAgent.Died(killed, new Lanes.ShellResult(0, "", false)));
    }

    [Fact]
    public void ALockHolderReadsBackFromItsTag()
    {
        var holder = RefLock.Parse("""{"Machine":"box1","Job":"x","Kind":"Dev","At":"2026-10-26T10:00:00+00:00"}""");

        Assert.Equal("box1", holder.Machine);
        Assert.Equal("?", RefLock.Parse("not json").Machine);
    }

    [Fact]
    public void TextsFillTheirSlotsByName()
    {
        Assert.Equal("PR #5 — t", HarnessTexts.Fill(new HarnessTexts().Merged, ("pr", 5), ("title", "t")).Replace("Merged: ", ""));
    }
}
