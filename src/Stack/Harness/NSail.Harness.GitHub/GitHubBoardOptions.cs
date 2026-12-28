// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.GitHub;

// A board on GitHub, from Harness:Board: the repository whose issues are the stories, and the
// project (by number, of the repository's owner) whose StatusField is each story's column.
[MachineOwn("where its stories live")]
public sealed class GitHubBoardOptions
{
    public string Repository { get; set; } = "";
    public int Project { get; set; }
    public string StatusField { get; set; } = "Status";

    // The project's text field that names a release issue's version (ReleaseIssues); none, and every release is a preview.
    public string? VersionField { get; set; }
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);
}
