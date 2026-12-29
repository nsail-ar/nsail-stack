// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;

namespace NSail.Harness.GitHub;

public static class GitHubServices
{
    const string Uploads = $"{nameof(GitHubClient)}.{nameof(GitHubClient.Uploads)}";

    // GitHub as the provider named "GitHub": the board (Harness:Board), repositories and their story
    // locks (Harness:Repositories), and the lanes' credentials, with the token from the `GitHub` section; and the
    // organization's container packages a Packages worker prunes, with Harness:Packages' own token.
    public static IServiceCollection AddGitHub(this IServiceCollection services, IConfiguration configuration)
    {
        var token = Options(configuration).ResolveToken();
        // The harness's own git (clone, fetch, push) reaches GitHub through `gh auth git-credential`,
        // which reads GH_TOKEN: it pushes as the harness's token, never as whoever is logged in to gh
        // on the machine (and a machine with no login at all works the same). Only git gets it, not
        // the process environment every child would inherit.
        Lanes.Shell.GitEnvironment = new Dictionary<string, string> { ["GH_TOKEN"] = token.Value };
        services.AddSingleton(token);
        services.AddHttpClient(nameof(GitHubClient), http => GitHubClient.Configure(http, token.Value))
            .ConfigurePrimaryHttpMessageHandler(GitHubClient.Handler)
            .AddTypedClient((http, sp) => new GitHubClient(http, token)
            {
                Reread = () => Options(configuration).ReadAgain(token),
                Uploads = sp.GetRequiredService<IHttpClientFactory>().CreateClient(Uploads),
            });
        services.AddHttpClient(Uploads, http =>
            {
                GitHubClient.Configure(http, token.Value);
                http.Timeout = GitHubClient.UploadTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(GitHubClient.Handler);
        services.AddTransient<GitHubProviders>();
        services.AddTransient<IBoardProvider>(sp => sp.GetRequiredService<GitHubProviders>());
        services.AddTransient<IRepositoryProvider>(sp => sp.GetRequiredService<GitHubProviders>());
        services.AddSingleton<ILaneEnvironment>(sp => new GitHubLaneEnvironment(sp.GetRequiredService<HarnessOptions>(), token.Value));
        services.AddHttpClient(nameof(GitHubContainerPackages)).ConfigurePrimaryHttpMessageHandler(GitHubClient.Handler);
        services.AddSingleton<Pruning.IContainerPackages, GitHubContainerPackages>();
        return services;
    }

    static GitHubOptions Options(IConfiguration configuration)
    {
        return configuration.GetSection(GitHubOptions.Section).Get<GitHubOptions>() ?? new GitHubOptions();
    }
}
