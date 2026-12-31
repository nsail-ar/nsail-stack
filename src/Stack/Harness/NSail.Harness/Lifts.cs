// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;

namespace NSail.Harness;

// Who lifted a hold (Labels.Lifts). The harness's login lifts them for people too (an answer in Ops,
// `allow-protected`, a seat on the crew's account), so the login alone does not tell: the harness says
// its own lift first, with a marker for each label (Markers.Lifting), and a lift nobody announced is a hand's.
public static class Lifts
{
    // How long after its announcement a removal is still the announced one: a job says it on its last
    // comment and lifts moments later. It bounds what a harness killed between the two can hide.
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    // The last time a hand lifted a hold of the story: what the machine counts, it counts from there.
    public static async Task<DateTimeOffset?> LastLift(this IBoard board, int story, Markers markers, string login, CancellationToken ct = default)
    {
        var events = await board.LabelEvents(story, Labels.Lifts, ct);
        return events.Any(e => !e.On) ? ByHand(events, await board.Comments(story, ct), markers, login) : null;
    }

    // A `stalled` story is held for a hand when the hold (Markers.HandHeld) was said since the label was last
    // put on and since a hand last lifted a hold. For a story that wears the label: its absence is not read here.
    public static async Task<bool> HeldForHand(this IBoard board, int story, Markers markers, string login, CancellationToken ct = default)
    {
        var said = (await board.Comments(story, ct)).Where(c => markers.Says(c, Markers.HandHeld, login)).Select(c => (DateTimeOffset?)c.At).Max();
        if (said is null) return false;
        var labeled = (await board.LabeledAt(story, [Labels.Stalled], ct)).GetValueOrDefault(Labels.Stalled);
        return said >= labeled && (await board.LastLift(story, markers, login, ct) is not { } lift || said > lift);
    }

    // Holds a story for a hand: `stalled`, then the words with the mark, since a hold said before the label
    // holds nothing. `say` posts them where the job marks its comments itself.
    public static async Task HoldForHand(this IBoard board, int story, string said, CancellationToken ct, Func<string, Task>? say = null)
    {
        if (!(await board.Labels(story, ct)).Contains(Labels.Stalled)) await board.AddLabels(story, Labels.Stalled);
        var body = $"{said.TrimEnd()}\n{Markers.HandHeld}";
        await (say is null ? board.Comment(story, body) : say(body));
    }

    // The last time anyone did, the harness included: a stall that ended has no say in the next one's cause.
    public static async Task<DateTimeOffset?> LastLiftByAnyone(this IBoard board, int story, CancellationToken ct = default)
    {
        return (await board.LabelEvents(story, Labels.Lifts, ct)).Where(e => !e.On).Select(e => (DateTimeOffset?)e.At).Max();
    }

    // An announcement takes the label's next event, when that is a removal by the harness's login or the
    // fleet's, within the window and not withdrawn before it. A label put on in between was not worn when
    // it was announced, so the removal after that is not the announced one.
    static DateTimeOffset? ByHand(IReadOnlyList<LabelEvent> events, IReadOnlyList<StoryComment> comments, Markers markers, string login)
    {
        var thread = comments.OrderBy(c => c.At).ToList();
        var own = new HashSet<LabelEvent>(ReferenceEqualityComparer.Instance);
        foreach (var label in events.GroupBy(e => e.Label))
        {
            var dated = label.OrderBy(e => e.At).ToList();
            for (var i = 0; i < thread.Count; i++)
            {
                var said = thread[i];
                if (!markers.Says(said, Markers.Lifting(label.Key), login)) continue;
                if (dated.FirstOrDefault(e => e.At >= said.At) is not { On: false } next || next.At > said.At + Window || !markers.Mine(next.By, login)) continue;
                if (thread.Skip(i + 1).Any(c => c.At < next.At && markers.Says(c, Markers.LiftWithdrawn(label.Key), login))) continue;
                own.Add(next);
            }
        }
        return events.Where(e => !e.On && !own.Contains(e)).Select(e => (DateTimeOffset?)e.At).Max();
    }

    // Takes a label off by the harness's own rules. A hold's lift nobody announced yet (`announced`) is said
    // before it, and one that failed is withdrawn; an announcement the board refuses does not keep the hold on.
    public static async Task TakeOff(IBoard board, int story, string label, ICollection<string> announced, string why, HarnessTexts texts, ILogger? log = null)
    {
        if (!Labels.Lifts.Contains(label))
        {
            await board.RemoveLabel(story, label);
            return;
        }
        if (!announced.Contains(label))
        {
            if (!(await board.Labels(story)).Contains(label)) return;
            try
            {
                await board.Comment(story, $"{HarnessTexts.Fill(texts.Lifting, ("label", label), ("why", why))} {texts.Signature}\n{Markers.Lifting(label)}\n{Markers.LiftOnly}");
            }
            catch (Exception e) when (e is ProviderException or HttpRequestException)
            {
                log?.LogWarning("#{Story}: the lift of {Label} was not announced, so it reads as a hand's: {Error}", story, label, e.Message);
            }
        }
        announced.Remove(label);
        try
        {
            await board.RemoveLabel(story, label);
        }
        catch (Exception)
        {
            await Withdraw(board, story, [label], texts, log);
            throw;
        }
    }

    // Takes back the announcements of the labels the story still wears: the next lift of one is a hand's.
    public static async Task Withdraw(IBoard board, int story, IReadOnlyCollection<string> announced, HarnessTexts texts, ILogger? log = null)
    {
        try
        {
            var worn = await board.Labels(story);
            var standing = announced.Where(worn.Contains).ToList();
            if (standing.Count == 0) return;
            await board.Comment(story, $"{HarnessTexts.Fill(texts.LiftWithdrawn, ("labels", string.Join(", ", standing.Select(l => $"`{l}`"))))} {texts.Signature}\n{string.Join('\n', standing.Select(Markers.LiftWithdrawn))}\n{Markers.LiftOnly}");
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException)
        {
            log?.LogWarning("#{Story}: the announced lift of {Labels} was not withdrawn: {Error}", story, string.Join(", ", announced), e.Message);
        }
    }
}
