// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace NSail.BaseServices.WebApp;

/// <summary>Whether an app renders anything with interactive server rendering, read off the
/// metadata of its assemblies: a render mode is a value a component computes, so no attribute or
/// registration says it, but a mode that is never named cannot be rendered. An assembly names the
/// server or auto mode by referencing <c>RenderMode.InteractiveServer</c> or
/// <c>InteractiveAuto</c> (which <c>@rendermode</c> compiles to) or either mode's type. An assembly that cannot
/// be loaded or read is counted as naming it, so a doubt maps the circuit rather than breaking one.</summary>
static class ServerRendering
{
    const string Namespace = "Microsoft.AspNetCore.Components.Web";

    static readonly HashSet<string> _types =
    [
        "InteractiveServerRenderMode",
        "InteractiveAutoRenderMode",
    ];

    static readonly HashSet<string> _getters = ["get_InteractiveServer", "get_InteractiveAuto"];

    /// <summary>The given assemblies and every one they reference that is not the framework's.</summary>
    public static bool Used(IEnumerable<Assembly> roots)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<Assembly>(roots);

        while (pending.TryPop(out var assembly))
        {
            if (!seen.Add(assembly.FullName ?? assembly.GetName().Name ?? string.Empty) || IsFramework(assembly.GetName()))
            {
                continue;
            }

            if (Names(assembly))
            {
                return true;
            }

            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (IsFramework(reference))
                {
                    continue;
                }

                if (Load(reference) is not { } loaded)
                {
                    return true;
                }

                pending.Push(loaded);
            }
        }

        return false;
    }

    internal static bool Names(Assembly assembly)
    {
        if (string.IsNullOrEmpty(assembly.Location) || !File.Exists(assembly.Location))
        {
            return true;
        }

        using var stream = File.OpenRead(assembly.Location);
        using var pe = new PEReader(stream);

        if (!pe.HasMetadata)
        {
            return false;
        }

        var metadata = pe.GetMetadataReader();

        foreach (var handle in metadata.TypeReferences)
        {
            var type = metadata.GetTypeReference(handle);

            if (metadata.StringComparer.Equals(type.Namespace, Namespace) && _types.Contains(metadata.GetString(type.Name)))
            {
                return true;
            }
        }

        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);

            if (_getters.Contains(metadata.GetString(member.Name))
                && member.Parent.Kind == HandleKind.TypeReference
                && metadata.GetTypeReference((TypeReferenceHandle)member.Parent) is var parent
                && metadata.StringComparer.Equals(parent.Namespace, Namespace)
                && metadata.StringComparer.Equals(parent.Name, "RenderMode"))
            {
                return true;
            }
        }

        return false;
    }

    static bool IsFramework(AssemblyName name)
    {
        var simple = name.Name ?? string.Empty;

        return simple.StartsWith("System", StringComparison.Ordinal)
            || simple.StartsWith("Microsoft", StringComparison.Ordinal)
            || simple is "netstandard" or "mscorlib";
    }

    static Assembly? Load(AssemblyName name)
    {
        try
        {
            return Assembly.Load(name);
        }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return null;
        }
    }
}
