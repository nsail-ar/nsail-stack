// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NSail.Harness.Builds;

// The projects that compile a file from outside their folder, by a link their project file writes.
// `read` gives a file's text, null when it is not there; `shared` is every file projects import
// (.props, .targets, .projitems): a link written there may reach any project.
internal sealed class CompileLinks(IReadOnlyList<string> projects, IReadOnlyList<string> shared, Func<string, string?> read)
{
    static readonly string[] Kinds = ["Compile", "None", "Content", "EmbeddedResource", "AdditionalFiles"];

    // An item's path; Exact false when a property in it cannot be told, and then only the file's name is.
    sealed record Item(string Kind, Regex Path, bool Exact);

    readonly IReadOnlyList<(string Project, IReadOnlyList<Item> Items)> _own = projects.Select(p => (p, Items(p, read(p), project: true))).ToList();
    readonly IReadOnlyList<Item> _shared = shared.SelectMany(s => Items(s, read(s), project: false)).ToList();

    // Empty when no project is proven to be all that uses it: none compiles it, a shared file links
    // it, or a path that may be its own cannot be told.
    public IReadOnlyList<string> Of(string file)
    {
        file = DotNetBuilder.Normalize(file);
        if (_shared.Any(i => Holds(i, file))) return [];
        var linking = _own.Select(o => (o.Project, Items: o.Items.Where(i => Holds(i, file)).ToList())).Where(o => o.Items.Count > 0).ToList();
        if (linking.Any(l => l.Items.Any(i => !i.Exact)) || !linking.Any(l => l.Items.Any(i => i.Kind == "Compile"))) return [];
        return linking.Select(l => l.Project).ToList();
    }

    static bool Holds(Item item, string file)
    {
        return item.Path.IsMatch(item.Exact ? file : Path.GetFileName(file));
    }

    static IReadOnlyList<Item> Items(string at, string? xml, bool project)
    {
        if (xml is null) return [];
        var folder = (Path.GetDirectoryName(at) ?? "").Replace('\\', '/');
        var items = new List<Item>();
        foreach (var e in XDocument.Parse(xml.TrimStart('\uFEFF')).Descendants().Where(e => Kinds.Contains(e.Name.LocalName)))
        {
            foreach (var include in ((string?)e.Attribute("Include") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // A list of items is written, path by path, where the list is.
                if (include.StartsWith("@(", StringComparison.Ordinal)) continue;
                var path = include.Replace('\\', '/');
                var anchored = path.StartsWith(ThisFolder, StringComparison.OrdinalIgnoreCase) || project && path.StartsWith(ProjectFolder, StringComparison.OrdinalIgnoreCase);
                if (anchored) path = path[(path.IndexOf(')') + 1)..].TrimStart('/');
                var exact = (project || anchored) && !path.Contains("$(", StringComparison.Ordinal);
                items.Add(new Item(e.Name.LocalName, Glob(exact ? DotNetBuilder.Normalize($"{folder}/{path}") : path[(path.LastIndexOf('/') + 1)..]), exact));
            }
        }
        return items;
    }

    const string ThisFolder = "$(MSBuildThisFileDirectory)";
    const string ProjectFolder = "$(MSBuildProjectDirectory)";

    // An MSBuild path pattern; a property left in it may be anything.
    static Regex Glob(string pattern)
    {
        var regex = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            if (string.CompareOrdinal(pattern, i, "**/", 0, 3) == 0)
            {
                regex.Append("(?:.*/)?");
                i += 2;
            }
            else if (string.CompareOrdinal(pattern, i, "$(", 0, 2) == 0)
            {
                regex.Append(".*");
                i = pattern.IndexOf(')', i) is var end and > 0 ? end : pattern.Length;
            }
            else
            {
                regex.Append(pattern[i] switch { '*' => "[^/]*", '?' => "[^/]", var c => Regex.Escape(c.ToString()) });
            }
        }
        return new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
