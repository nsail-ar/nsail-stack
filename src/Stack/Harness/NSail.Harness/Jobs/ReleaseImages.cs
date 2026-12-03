// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Jobs;

// What a cut that publishes by itself runs, as argument lists: the image's build, the registry's
// login and push, the release's tag. The registry's token is in none of them: a login reads it from
// its standard input.
public static class ReleaseImages
{
    public const string Docker = "docker";

    // Why this worker's cut is not the machine's own; null when the machine cuts: the worker names
    // its Image or its Packages and the registry's token is here to read. The file is opened, not
    // read: the token is read once, by the login.
    public static string? Unpublished(WorkerOptions worker, RegistryOptions registry)
    {
        if (!worker.Ships) return "the worker names no Image and no Packages";
        if (string.IsNullOrWhiteSpace(registry.TokenFile)) return "Harness:Registry names no TokenFile";
        try
        {
            if (!File.Exists(registry.TokenFile)) return $"no registry token at {registry.TokenFile}";
            using var file = File.OpenRead(registry.TokenFile);
            if (file.Length == 0) return $"the registry token at {registry.TokenFile} is empty";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"the registry token at {registry.TokenFile} cannot be read";
        }
        return null;
    }

    // The image as it is pushed: its name, `{product}` the lowercase product, tagged with the version.
    public static string Reference(string name, string product, string version)
    {
        return $"{name.Replace("{product}", product.ToLowerInvariant(), StringComparison.Ordinal)}:{version}";
    }

    // `docker build`: each secret by its id, read from the variable of that name in the process's own
    // environment, so no value is an argument.
    public static string[] Build(ImageBuildOptions image, string dockerfile, string reference, string context, string version, string project)
    {
        return ["build", "--file", dockerfile, "--tag", reference,
            .. image.Args.OrderBy(a => a.Key, StringComparer.Ordinal).SelectMany(a => new[] { "--build-arg", $"{a.Key}={Fill(a.Value, version, project)}" }),
            .. image.Secrets.Keys.Order(StringComparer.Ordinal).SelectMany(id => new[] { "--secret", $"id={id},env={id}" }),
            context];
    }

    static string Fill(string value, string version, string project)
    {
        return value.Replace("{version}", version, StringComparison.Ordinal).Replace("{project}", project, StringComparison.Ordinal);
    }

    public static string[] Login(RegistryOptions registry)
    {
        return ["login", registry.Host ?? "", "--username", registry.User ?? "", "--password-stdin"];
    }

    public static string[] Push(string reference)
    {
        return ["push", reference];
    }

    // The annotated tag at the cut's sha, signed as the harness's own commits are.
    public static string[] Tag(string tag, string sha, string name, string email)
    {
        return ["-c", $"user.name={name}", "-c", $"user.email={email}", "tag", "--force", "--annotate", tag, "--message", $"Release {tag}", sha];
    }

    public static string[] PushTag(IEnumerable<string> guard, string url, string tag)
    {
        return [.. guard, "push", "-q", url, $"refs/tags/{tag}"];
    }

    // The remote's own word on the tag: its ref and, for an annotated one, the commit it peels to.
    public static string[] RemoteTag(IEnumerable<string> guard, string url, string tag)
    {
        return [.. guard, "ls-remote", "--tags", url, $"refs/tags/{tag}", $"refs/tags/{tag}^{{}}"];
    }

    // The commit the remote's tag stands on, from `git ls-remote`: the peeled line of an annotated
    // tag, else the ref's own; null when the remote has no such tag.
    public static string? TaggedAt(string listed, string tag)
    {
        var lines = listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('\t', 2)).Where(l => l.Length == 2).ToList();
        return lines.FirstOrDefault(l => l[1] == $"refs/tags/{tag}^{{}}")?[0] ?? lines.FirstOrDefault(l => l[1] == $"refs/tags/{tag}")?[0];
    }
}
