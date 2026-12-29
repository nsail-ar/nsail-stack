// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;

namespace NSail.Harness.GitHub;

[MachineOwn("the code host it trusts, and its credentials")]
public sealed class GitHubOptions
{
    public const string Section = "GitHub";

    // The harness's own token, first found of: inline, from a file, `GH_TOKEN`, a workstation's `gh` login.
    // Where it was found travels with it, and a refusal names that, never the token.
    public string? Token { get; set; }
    public string? TokenFile { get; set; }

    const string InlineSource = "GitHub:Token";
    const string FileSource = "GitHub:TokenFile";
    const string EnvironmentSource = "GH_TOKEN";
    const string LoginSource = "the gh login";

    public GitHubToken ResolveToken()
    {
        return Inline() ?? FromFile() ?? FromEnvironment() ?? FromLogin()
            ?? throw new InvalidOperationException("no GitHub token: set GitHub:Token, GitHub:TokenFile or GH_TOKEN, or log in with gh");
    }

    // The token the same setting holds now, never another setting's: that one may be somebody else's.
    // Null when it holds none.
    internal GitHubToken? ReadAgain(GitHubToken token)
    {
        return token.Source switch
        {
            InlineSource => Inline(),
            EnvironmentSource => FromEnvironment(),
            LoginSource => FromLogin(),
            _ => FromFile(),
        };
    }

    GitHubToken? Inline()
    {
        return Of(Token, InlineSource);
    }

    GitHubToken? FromFile()
    {
        return !string.IsNullOrWhiteSpace(TokenFile) && File.Exists(TokenFile) ? Of(File.ReadAllText(TokenFile), $"{FileSource} {TokenFile}") : null;
    }

    static GitHubToken? FromEnvironment()
    {
        return Of(Environment.GetEnvironmentVariable("GH_TOKEN"), EnvironmentSource);
    }

    static GitHubToken? FromLogin()
    {
        using var gh = Process.Start(new ProcessStartInfo("gh", "auth token") { RedirectStandardOutput = true, UseShellExecute = false });
        if (gh is null) return null;
        var output = gh.StandardOutput.ReadToEnd();
        gh.WaitForExit();
        return gh.ExitCode == 0 ? Of(output, LoginSource) : null;
    }

    static GitHubToken? Of(string? value, string source)
    {
        return string.IsNullOrWhiteSpace(value) ? null : new GitHubToken(value.Trim(), source);
    }
}
