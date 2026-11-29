// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// Which slot a job takes: the one kept for what it builds when it is free, so a build starts from
// the outputs of the last one like it.
public class WarmSlotTests
{
    static readonly Dictionary<int, string> Kept = new() { [1] = "main", [2] = "story:7", [4] = "story:9" };

    [Fact]
    public void AJobTakesTheSlotKeptForItWhenItIsFree()
    {
        Assert.Equal((2, null), Workspace.Pick([3, 1, 2, 4], Kept, ["story:7"], keep: true));
        // A gate with no builder's slot runs on main's.
        Assert.Equal((1, null), Workspace.Pick([3, 1, 2, 4], Kept, ["story:8", "main", "main-2"], keep: false));
        // The best key first, even when a later one's slot was given back earlier.
        Assert.Equal((2, null), Workspace.Pick([1, 2], Kept, ["story:7", "main"], keep: false));
    }

    [Fact]
    public void AKeeperWithNoSlotYetTakesAnUnkeptOneThenTheOneLeftAloneLongest()
    {
        Assert.Equal((3, "story:8"), Workspace.Pick([4, 3, 1], Kept, ["story:8"], keep: true));
        Assert.Equal((4, "story:8"), Workspace.Pick([4, 1], Kept, ["story:8"], keep: true));
        // Main's slot is busy: the second of main's builds keeps a second one.
        Assert.Equal((3, "main-2"), Workspace.Pick([2, 3], Kept, ["main", "main-2"], keep: true));
    }

    [Fact]
    public void AGuestLeavesTheSlotToWhoeverItWasKeptFor()
    {
        Assert.Equal((3, null), Workspace.Pick([2, 3], Kept, [], keep: false));
        Assert.Equal((2, null), Workspace.Pick([2, 4], Kept, [], keep: false));
        // Its builder's slot is busy and so is main's: a gate is a guest wherever there is room.
        Assert.Equal((4, null), Workspace.Pick([4], Kept, ["story:7", "main", "main-2"], keep: false));
        Assert.Null(Workspace.Pick([], Kept, ["main"], keep: true));
    }

    [Fact]
    public void ABuilderKeepsItsStorysSlotItsGateRunsThereAndMainsBuildsShareTheirs()
    {
        static WorkItem Of(WorkKind kind, int? story = null) => new(kind, story, null, "tier", "why");
        static void Is(string[] warm, bool keep, WorkItem item)
        {
            var slot = HarnessLoop.SlotOf(item);
            Assert.Equal(warm, slot.Warm);
            Assert.Equal(keep, slot.Keep);
        }

        Is(["story:7"], true, Of(WorkKind.Dev, 7));
        Is(["story:7", "main", "main-2"], false, Of(WorkKind.Gate, 7));
        Is(["main", "main-2"], true, Of(WorkKind.Main));
        Is(["main", "main-2"], true, Of(WorkKind.Release));
        Is([], false, Of(WorkKind.Review, 7));
    }
}
