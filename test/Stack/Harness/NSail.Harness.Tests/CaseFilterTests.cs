// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// The filter of a theory's case, through the real `dotnet test` of this project: each case asked for
// by its display name runs, and it alone.
public class CaseFilterTests
{
    [Theory]
    [InlineData("width: 390, name: null")]
    [InlineData("width: 1, name: \"20-30444555-7, a comma\"")]
    [InlineData("width: 2, name: \"one; two\"")]
    [InlineData("width: 3, name: \"5% off, 100%2C\"")]
    [InlineData("width: 4, name: \"a=b & (c | !d) ~e\"")]
    public async Task ACaseRunsAloneByItsDisplayName(string arguments)
    {
        var bin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var project = Path.Combine(bin.Parent!.Parent!.Parent!.FullName, "NSail.Harness.Tests.csproj");
        var name = $"{typeof(CaseFilterTargets).FullName}.{nameof(CaseFilterTargets.Takes)}({arguments})";

        var run = await Shell.Run("dotnet", ["test", project, "--configuration", bin.Parent.Name, "--no-build", "--verbosity", "normal", "--filter", ReleaseJob.Filter([], [name])],
            bin.FullName, timeout: TimeSpan.FromMinutes(3));

        Assert.True(run.ExitCode == 0, run.Output);
        var ran = Assert.Single(run.Output.Split('\n').Select(l => l.Trim()), l => l.StartsWith("Passed ", StringComparison.Ordinal));
        Assert.StartsWith($"Passed {name} [", ran);
    }
}

// What CaseFilterTests asks for, a case at a time.
public class CaseFilterTargets
{
    [Theory]
    [InlineData(390, null)]
    [InlineData(1, "20-30444555-7, a comma")]
    [InlineData(2, "one; two")]
    [InlineData(3, "5% off, 100%2C")]
    [InlineData(4, "a=b & (c | !d) ~e")]
    public void Takes(int width, string? name)
    {
        Assert.Equal(width == 390, name is null);
    }
}
