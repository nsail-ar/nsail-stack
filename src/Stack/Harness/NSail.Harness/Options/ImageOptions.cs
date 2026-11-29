// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// One image a cut builds and pushes, tagged with the cut's version.
public class ImageBuildOptions
{
    // The Dockerfile, repository-relative.
    public string? Dockerfile { get; set; }

    // The image without its tag (`registry/owner/{product}`), `{product}` the lowercase product.
    public string? Name { get; set; }

    // Build args; a value may hold `{version}` and `{project}` (the published project file's name
    // without its extension).
    public Dictionary<string, string> Args { get; set; } = [];

    // BuildKit secrets by id; each value is a variable reference (`${env:NAME}`, `${file:PATH}`,
    // `${vars:NAME}`, or `${config:KEY}` the host's own configuration) read when the image is built and given to that one process. One that resolves
    // to nothing fails the cut: an image never ships missing a setting.
    public Dictionary<string, string> Secrets { get; set; } = [];
}

// The image a Release worker's cut ships (WorkerOptions.Image): its host project published once at
// the cut's version, and that output the Dockerfile's build context.
public sealed class ImageOptions : ImageBuildOptions
{
    // The host project to publish, repository-relative; `{Product}` the worker's Product.
    public string? Project { get; set; }

    // Further images of the same cut, built from the repository itself at the cut's sha (the
    // checkout is the build context).
    public List<ImageBuildOptions> Also { get; set; } = [];
}
