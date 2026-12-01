// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// A product a QA walk is walked on, by key (Harness:Products): the labels that name it, its test
// tenant, the names of the variables carrying the walker's sign-in, and how the harness knows which
// build the tenant runs (Live). Default: the product a story no label names is walked on.
public sealed class ProductOptions
{
    public string Name { get; set; } = "";
    public List<string> Labels { get; set; } = [];
    public bool Default { get; set; }
    public string Tenant { get; set; } = "";
    public string? UserVariable { get; set; }
    public string? PasswordVariable { get; set; }
    public LiveOptions Live { get; set; } = new();
}

// The build a tenant runs, as a tag of the repository: the tag `{Tag}{value}` of the response header
// Header on the tenant's Url — what it serves, so a cut it has not rolled out yet is not taken for
// it. A tenant that cannot say declares TagOnly and is taken at the newest tag starting with Tag
// (the newest cut, not the deploy); one or the other, never both nor neither. A tenant that tells
// its build only to a signed-in caller is asked after SignIn.
public sealed class LiveOptions
{
    public string Tag { get; set; } = "";
    public string? Header { get; set; }
    public bool TagOnly { get; set; }
    public string? Url { get; set; }
    public LiveSignInOptions? SignIn { get; set; }
}

// The walker's sign-in posted before the build is read: Body is JSON, its `{user}` and `{password}`
// the values of the product's UserVariable and PasswordVariable; the session it opens asks for the build.
public sealed class LiveSignInOptions
{
    public string Url { get; set; } = "";
    public string Body { get; set; } = "";
}
