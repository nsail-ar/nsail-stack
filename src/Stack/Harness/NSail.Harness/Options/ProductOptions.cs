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

    // How a release of the product is walked before its test tenant takes it; none, and it is walked there.
    public RingOptions? Ring { get; set; }

    // The product at another address, a clone of its tenant: every address of it moves there, each with its
    // own path, and the sign-in is the same.
    internal ProductOptions At(string url)
    {
        var there = (ProductOptions)MemberwiseClone();
        there.Tenant = Moved(Tenant, url);
        there.Live = new LiveOptions
        {
            Tag = Live.Tag, Header = Live.Header, TagOnly = Live.TagOnly,
            Url = Live.Url is null ? null : Moved(Live.Url, url),
            SignIn = Live.SignIn is { } signIn ? new LiveSignInOptions { Url = Moved(signIn.Url, url), Body = signIn.Body } : null,
        };
        return there;
    }

    static string Moved(string address, string to)
    {
        var path = Uri.TryCreate(address, UriKind.Absolute, out var from) ? from.PathAndQuery : "/";
        return path == "/" ? to.TrimEnd('/') : $"{new Uri(to).GetLeftPart(UriPartial.Authority)}{path}";
    }
}

// Own: a release is walked on a ring of its own, a clone of the product's test environment.
// None: a release is built for its walk the same, and walked on the test tenant.
public enum RingMode { Own, None }

public sealed class RingOptions
{
    public RingMode Mode { get; set; }

    // The one address every release's ring of the product answers at, where a hand keeps it: Ops is asked nothing.
    // None, and each has its own, which Ops makes.
    public string? Url { get; set; }

    // The domain the rings Ops makes answer under (`shop.test` for `https://r7.shop.test`), with the port where it is not
    // https' own (`shop.test:8443`): the walker's user and password are taken to no other address, whoever names it.
    public string? Domain { get; set; }

    // The domain and its port; null for one that reads as none.
    internal (string Host, int Port)? Under()
    {
        var parts = (Domain ?? "").Split(':');
        var port = 443;
        return parts.Length <= 2 && Uri.CheckHostName(parts[0]) == UriHostNameType.Dns && parts[0].All(char.IsAscii)
            && (parts.Length == 1 || int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536) ? (parts[0], port) : null;
    }

    // Whether a ring of the product may answer at the address: over https and all in ASCII, since a character that only
    // looks like a dot or a slash is read as one, at Url's host or at one under Domain, and at that one's port.
    internal bool Allows(string? address)
    {
        if (address?.All(char.IsAscii) != true || !Uri.TryCreate(address, UriKind.Absolute, out var at) || at.Scheme != "https" || at.UserInfo.Length > 0) return false;
        if (Url is null) return Under() is var (host, port) && at.Port == port && at.Host.EndsWith($".{host}", StringComparison.OrdinalIgnoreCase);
        return Uri.TryCreate(Url, UriKind.Absolute, out var kept) && at.Port == kept.Port && string.Equals(at.Host, kept.Host, StringComparison.OrdinalIgnoreCase);
    }

    // What a build has to carry to be put on a ring: with an older one no release is cut. None, any build is.
    public RingNeedsOptions? Needs { get; set; }
}

// The version of a pinned repository (RepositoryOptions.Pin) a ring's builds carry at least.
public sealed class RingNeedsOptions
{
    public string Repository { get; set; } = "";
    public string Version { get; set; } = "";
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
