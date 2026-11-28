// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Tests;

// What a cut that publishes by itself runs: who publishes, and the commands as they are started.
public sealed class ReleaseImagesTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-images-" + Guid.NewGuid().ToString("N"));

    public ReleaseImagesTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    static ImageOptions Image()
    {
        return new ImageOptions
        {
            Project = "src/{Product}/Acme.{Product}.csproj",
            Dockerfile = "deploy/Dockerfile",
            Name = "registry.example/acme/{product}",
            Args = { ["VERSION"] = "{version}", ["ENTRY"] = "{project}.dll" },
            Secrets = { ["PACKAGES_TOKEN"] = "${file:/run/keys/packages}", ["LICENSE"] = "${env:ACME_LICENSE}" },
        };
    }

    string TokenFile(string text)
    {
        var file = Path.Combine(_root, "registry-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(file, text);
        return file;
    }

    // The worker names its Image and the token is on the machine: anything less, and the workflow cuts.
    [Fact]
    public void ACutIsTheMachinesWhereTheWorkerNamesItsImageAndTheTokenIsHere()
    {
        var token = TokenFile("a-token\n");
        var publishes = new WorkerOptions { Image = Image() };

        Assert.Contains("no Image", ReleaseImages.Unpublished(new WorkerOptions(), new RegistryOptions { TokenFile = token }));
        Assert.Contains("no TokenFile", ReleaseImages.Unpublished(publishes, new RegistryOptions { Host = "registry.example", User = "acme-bot" }));
        Assert.Contains("no registry token at", ReleaseImages.Unpublished(publishes, new RegistryOptions { TokenFile = Path.Combine(_root, "nowhere") }));
        Assert.Contains("is empty", ReleaseImages.Unpublished(publishes, new RegistryOptions { TokenFile = TokenFile("") }));
        Assert.Null(ReleaseImages.Unpublished(publishes, new RegistryOptions { TokenFile = token }));
    }

    [Fact]
    public void AnImageIsNamedByItsLowercaseProductAndTaggedWithTheVersion()
    {
        Assert.Equal("registry.example/acme/web:1.4.0", ReleaseImages.Reference("registry.example/acme/{product}", "Web", "1.4.0"));
        Assert.Equal("registry.example/acme/agent:1.4.0", ReleaseImages.Reference("registry.example/acme/agent", "web", "1.4.0"));
    }

    // A secret travels by its id, read from that process's own environment: no value is an argument.
    [Fact]
    public void ABuildFillsItsArgsAndNamesEachSecretByItsId()
    {
        var args = ReleaseImages.Build(Image(), "/slot/deploy/Dockerfile", "registry.example/acme/web:1.4.0", "/work/publish/web", "1.4.0", "Acme.Web");

        Assert.Equal(["build", "--file", "/slot/deploy/Dockerfile", "--tag", "registry.example/acme/web:1.4.0",
            "--build-arg", "ENTRY=Acme.Web.dll", "--build-arg", "VERSION=1.4.0",
            "--secret", "id=LICENSE,env=LICENSE", "--secret", "id=PACKAGES_TOKEN,env=PACKAGES_TOKEN",
            "/work/publish/web"], args);
        Assert.DoesNotContain(args, a => a.Contains("${", StringComparison.Ordinal) || a.Contains("/run/keys", StringComparison.Ordinal));
    }

    [Fact]
    public void AnImageWithNoArgsAndNoSecretsBuildsFromItsContextAlone()
    {
        var also = new ImageBuildOptions { Dockerfile = "deploy/agent.Dockerfile", Name = "registry.example/acme/agent" };

        Assert.Equal(["build", "--file", "/slot/deploy/agent.Dockerfile", "--tag", "registry.example/acme/agent:1.4.0", "/slot"],
            ReleaseImages.Build(also, "/slot/deploy/agent.Dockerfile", "registry.example/acme/agent:1.4.0", "/slot", "1.4.0", "Acme.Web"));
    }

    // The token reaches the login on its standard input, and nothing else.
    [Fact]
    public void TheTokenIsInNoArgument()
    {
        const string token = "tkn-5ecret-0f-the-registry";
        var registry = new RegistryOptions { Host = "registry.example", User = "acme-bot", TokenFile = TokenFile(token) };
        string[] guard = ["-c", "credential.helper="];

        Assert.Equal(["login", "registry.example", "--username", "acme-bot", "--password-stdin"], ReleaseImages.Login(registry));
        Assert.Equal(["push", "registry.example/acme/web:1.4.0"], ReleaseImages.Push("registry.example/acme/web:1.4.0"));
        string[][] all =
        [
            ReleaseImages.Login(registry),
            ReleaseImages.Push("registry.example/acme/web:1.4.0"),
            ReleaseImages.Build(Image(), "/slot/deploy/Dockerfile", "registry.example/acme/web:1.4.0", "/work/publish/web", "1.4.0", "Acme.Web"),
            ReleaseImages.Tag("web/v1.4.0", "abc123", "Harness", "harness@example.com"),
            ReleaseImages.PushTag(guard, "https://example.com/acme/app.git", "web/v1.4.0"),
            ReleaseImages.RemoteTag(guard, "https://example.com/acme/app.git", "web/v1.4.0"),
        ];
        Assert.DoesNotContain(all.SelectMany(a => a), a => a.Contains(token, StringComparison.Ordinal) || a.Contains(registry.TokenFile!, StringComparison.Ordinal));
    }

    [Fact]
    public void TheTagIsAnnotatedAtTheShaAndPushedThroughTheGuard()
    {
        string[] guard = ["-c", "credential.helper="];

        Assert.Equal(["-c", "user.name=Harness", "-c", "user.email=harness@example.com", "tag", "--force", "--annotate", "web/v1.4.0", "--message", "Release web/v1.4.0", "abc123"],
            ReleaseImages.Tag("web/v1.4.0", "abc123", "Harness", "harness@example.com"));
        Assert.Equal(["-c", "credential.helper=", "push", "-q", "https://example.com/acme/app.git", "refs/tags/web/v1.4.0"],
            ReleaseImages.PushTag(guard, "https://example.com/acme/app.git", "web/v1.4.0"));
        Assert.Equal(["-c", "credential.helper=", "ls-remote", "--tags", "https://example.com/acme/app.git", "refs/tags/web/v1.4.0", "refs/tags/web/v1.4.0^{}"],
            ReleaseImages.RemoteTag(guard, "https://example.com/acme/app.git", "web/v1.4.0"));
    }

    // An annotated tag is its own object: the commit it stands on is its peeled line.
    [Fact]
    public void ARemoteTagStandsOnTheCommitItPeelsTo()
    {
        Assert.Equal("c0ffee", ReleaseImages.TaggedAt("7a67a6\trefs/tags/web/v1.4.0\nc0ffee\trefs/tags/web/v1.4.0^{}\n", "web/v1.4.0"));
        Assert.Equal("c0ffee", ReleaseImages.TaggedAt("c0ffee\trefs/tags/web/v1.4.0\n", "web/v1.4.0"));
        Assert.Null(ReleaseImages.TaggedAt("", "web/v1.4.0"));
        Assert.Null(ReleaseImages.TaggedAt("c0ffee\trefs/tags/web/v1.4.00\n", "web/v1.4.0"));
    }

    // A tag never moves: one already on the cut's sha stands, one on another commit fails the cut.
    [Fact]
    public async Task ATagAlreadyOnTheShaStandsAndOneElsewhereFailsTheCut()
    {
        var remote = Path.Combine(_root, "remote.git");
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", remote);
        var slot = Path.Combine(_root, "slot");
        await Shell.Git(_root, "clone", "-q", remote, slot);
        await Shell.Git(slot, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "the cut");
        var cut = await Shell.Git(slot, "rev-parse", "HEAD");
        await Shell.Git(slot, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "later");
        var later = await Shell.Git(slot, "rev-parse", "HEAD");
        await Shell.Git(slot, "push", "-q", "origin", "HEAD:main");
        var log = new StringWriter();

        var first = await ReleaseJob.Tagged(slot, [], remote, "web/v1.4.0", cut, "Harness", "harness@example.com", log, CancellationToken.None);
        var again = await ReleaseJob.Tagged(slot, [], remote, "web/v1.4.0", cut, "Harness", "harness@example.com", log, CancellationToken.None);
        var moved = await ReleaseJob.Tagged(slot, [], remote, "web/v1.4.0", later, "Harness", "harness@example.com", log, CancellationToken.None);

        Assert.Null(first);
        Assert.Null(again);
        Assert.Contains($"web/v1.4.0 already stands on {cut[..8]}", moved);
        Assert.Equal("tag", await Shell.Git(remote, "cat-file", "-t", "refs/tags/web/v1.4.0"));
        Assert.Equal(cut, await Shell.Git(remote, "rev-parse", "refs/tags/web/v1.4.0^{commit}"));
        Assert.Contains("Release web/v1.4.0", await Shell.Git(remote, "tag", "-l", "--format=%(contents:subject)", "web/v1.4.0"));
    }
}
