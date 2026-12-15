// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using NSail.SourceGenerator.Roslyn;

namespace NSail.SourceGenerator.Generation;

/// <summary>A <c>[Source]</c> declaration on a holder: where its scope reaches beyond the
/// assembly being compiled.</summary>
public sealed record SourceScope(string? Assembly, string? Pattern);

/// <summary>A <c>[Generated]</c> partial method as plain data: everything a generator needs of
/// the holder, with no symbol behind it.</summary>
public sealed record GeneratorTarget(
    string Namespace,
    string ClassName,
    string MethodName,
    string ClassDeclaration,
    string MethodDeclaration,
    string ServicesParameterName,
    string? FilePath,
    TextSpan Span,
    TextSpan IdentifierSpan,
    EquatableList<DiagnosticInfo> HolderFindings,
    EquatableList<SourceScope> Sources)
{
    /// <summary>A finding located at the holder's method, in the compilation's tree for it.</summary>
    public DiagnosticInfo Report(Compilation compilation, DiagnosticDescriptor descriptor, params object[] arguments)
    {
        var tree = compilation.SyntaxTrees.FirstOrDefault(t => t.FilePath == FilePath);

        return DiagnosticInfo.Create(descriptor, tree is null ? null : Location.Create(tree, IdentifierSpan), arguments);
    }
}

/// <summary>What a generator found in scope for one holder.</summary>
public sealed record Scoped<T>(GeneratorTarget Target, EquatableList<T> Fragments, EquatableList<DiagnosticInfo> Diagnostics);

public static class GeneratedSyntaxExtensions
{
    private const string GeneratedAttributeName = "NSail.SourceGeneration.Annotations.GeneratedAttribute";
    private const string SourceAttributeName = "NSail.SourceGeneration.Annotations.SourceAttribute";
    private const string MetadataTemplateAttributeName = "NSail.Metadata.MetadataTemplateAttribute";

    public static IncrementalValuesProvider<GeneratorTarget> FindGeneratedTargets(this IncrementalGeneratorInitializationContext context, int outputType)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                GeneratedAttributeName,
                static (node, _) => node is MethodDeclarationSyntax,
                (ctx, _) => ToTarget(ctx, outputType)
            )
            .Where(static target => target is not null)
            .Select(static (target, _) => target!)
            .WithTrackingName("Targets");
    }

    /// <summary>The <c>[assembly: MetadataTemplate]</c> of the compilation, or null.</summary>
    public static IncrementalValueProvider<string?> FindMetadataTemplate(this IncrementalGeneratorInitializationContext context)
    {
        return context.SyntaxProvider
            .ForAttributeWithMetadataName(
                MetadataTemplateAttributeName,
                static (_, _) => true,
                static (ctx, _) => ctx.Attributes[0].ConstructorArguments.Length > 0
                    ? ctx.Attributes[0].ConstructorArguments[0].Value as string
                    : null)
            .Collect()
            .Select(static (templates, _) => templates.FirstOrDefault())
            .WithTrackingName("MetadataTemplate");
    }

    static GeneratorTarget? ToTarget(GeneratorAttributeSyntaxContext ctx, int outputType)
    {
        if (ctx.TargetSymbol is not IMethodSymbol method)
        {
            return null;
        }

        var generated = ctx.Attributes.FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == GeneratedAttributeName);

        if (generated is null || generated.GetConstructorValue<int>(0) != outputType)
        {
            return null;
        }

        return ToTarget(method, ctx.TargetNode);
    }

    public static GeneratorTarget ToTarget(IMethodSymbol method, SyntaxNode? declaration = null)
    {
        declaration ??= method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();

        var sources = new EquatableList<SourceScope>(method.GetAttributes(SourceAttributeName)
            .Select(a => new SourceScope(a.GetNamedArgument<string>("Assembly"), a.GetNamedArgument<string>("Pattern"))));

        var type = method.ContainingType;
        var identifier = method.Locations.FirstOrDefault(l => l.IsInSource);
        string? problem = null;

        if (type.ContainingType is not null)
        {
            problem = "is nested in another type";
        }
        else if (type.IsGenericType)
        {
            problem = "is generic";
        }
        else if (type.TypeKind != TypeKind.Class || !type.IsPartial())
        {
            problem = "is not a partial class";
        }
        else if (type.ContainingNamespace is null || type.ContainingNamespace.IsGlobalNamespace)
        {
            problem = "is in the global namespace";
        }

        var servicesParameterName = method.FindParameterNameByType("IServiceCollection");
        var findings = new EquatableList<DiagnosticInfo>();

        if (problem is not null)
        {
            findings.Add(DiagnosticInfo.Create(GeneratorDiagnostics.HolderNotDeclarable, identifier, method.Name, type.Name, problem));
        }

        if (servicesParameterName.Length == 0)
        {
            findings.Add(DiagnosticInfo.Create(GeneratorDiagnostics.HolderWithoutServices, identifier, method.Name, type.Name));
        }

        return new GeneratorTarget(
            method.ContainingNamespace.ToDisplayString(),
            type.Name,
            method.Name,
            type.GetDeclaration(),
            method.GetDeclaration(),
            servicesParameterName,
            declaration?.SyntaxTree.FilePath,
            declaration?.Span ?? default,
            identifier?.SourceSpan ?? default,
            findings,
            sources);
    }

    /// <summary>Inspects the types of the assembly that carry an attribute or a base other than
    /// the store's own, from their own declaration, so an edit re-reads the types of the edited
    /// file alone; a holder with <c>[Source]</c> reads the
    /// scopes it names from the compilation instead — the one step that depends on it, and one
    /// whose result is compared by value, so nothing after it runs when it is unchanged.</summary>
    public static IncrementalValuesProvider<Scoped<T>> GatherInScope<T>(
        this IncrementalGeneratorInitializationContext context,
        IncrementalValuesProvider<GeneratorTarget> targets,
        Func<INamedTypeSymbol, T?> inspect)
        where T : class
    {
        var local = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => IsCandidate(node),
                (ctx, ct) =>
                {
                    if (ctx.SemanticModel.GetDeclaredSymbol(ctx.Node, ct) is not INamedTypeSymbol type
                        || !CompilationExtensions.IsInDefaultScope(type)
                        || !IsFirstDeclaration(type, ctx.Node))
                    {
                        return null;
                    }

                    return inspect(type);
                })
            .Where(static fragment => fragment is not null)
            .Collect()
            .Select(static (fragments, _) => new EquatableList<T>(fragments!))
            .WithTrackingName("LocalTypes");

        var referenced = targets
            .Combine(context.CompilationProvider)
            .Select((pair, ct) =>
            {
                var (target, compilation) = pair;
                var fragments = new EquatableList<T>();
                var diagnostics = new EquatableList<DiagnosticInfo>();

                if (target.Sources.Count > 0)
                {
                    var unknown = new List<SourceScope>();

                    foreach (var type in CompilationExtensions.FindTypesInSources(compilation, target.Sources, unknown))
                    {
                        ct.ThrowIfCancellationRequested();

                        if (inspect(type) is { } fragment)
                        {
                            fragments.Add(fragment);
                        }
                    }

                    foreach (var source in unknown)
                    {
                        diagnostics.Add(target.Report(compilation, GeneratorDiagnostics.UnknownSourceAssembly, target.MethodName, source.Assembly ?? string.Empty));
                    }
                }

                return new Scoped<T>(target, fragments, diagnostics);
            })
            .WithTrackingName("SourceTypes");

        return referenced
            .Combine(local)
            .Select(static (pair, _) =>
            {
                var (found, fragments) = pair;

                return found.Target.Sources.Count > 0 ? found : new Scoped<T>(found.Target, fragments, found.Diagnostics);
            })
            .WithTrackingName("Scoped");
    }

    // What every inspection reads is an attribute or a base type, so a declaration with
    // neither never reaches the semantic step. A migration is the bulk of a Data project and
    // carries only its own attributes and bases, which no generator reads.
    static bool IsCandidate(SyntaxNode node)
    {
        if (node is not (ClassDeclarationSyntax or RecordDeclarationSyntax))
        {
            return false;
        }

        var declaration = (TypeDeclarationSyntax)node;

        if (declaration.BaseList is { } baseList && baseList.Types.Any(static t => !IsEntityFrameworkBase(t.Type)))
        {
            return true;
        }

        return declaration.AttributeLists.Any(static list => list.Attributes.Any(static a => !IsEntityFrameworkAttribute(a.Name)));
    }

    // A DbContext is always written with its base, so a declaration without one, or with only the
    // store's own, is a migration, its designer or the snapshot.
    internal static bool IsContextCandidate(SyntaxNode node)
    {
        return node is ClassDeclarationSyntax { BaseList: { } baseList } && baseList.Types.Any(static t => !IsEntityFrameworkBase(t.Type));
    }

    static bool IsEntityFrameworkBase(TypeSyntax type)
    {
        return LastName(type) is "Migration" or "ModelSnapshot";
    }

    static bool IsEntityFrameworkAttribute(NameSyntax name)
    {
        return LastName(name) is "Migration" or "MigrationAttribute" or "DbContext" or "DbContextAttribute";
    }

    static string LastName(TypeSyntax type)
    {
        return type switch
        {
            QualifiedNameSyntax qualified => LastName(qualified.Right),
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => string.Empty,
        };
    }

    // A partial class is declared more than once and its symbol is the same each time; the
    // inspection runs on the first declaration that is a candidate, wherever the others sit.
    static bool IsFirstDeclaration(INamedTypeSymbol type, SyntaxNode node)
    {
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            if (!IsCandidate(reference.GetSyntax()))
            {
                continue;
            }

            return reference.SyntaxTree == node.SyntaxTree && reference.Span == node.Span;
        }

        return false;
    }

    /// <summary>The holder's method, found again in a compilation: the mapper emission walks
    /// symbols, so it needs the one thing a cached target cannot hold.</summary>
    public static IMethodSymbol? ResolveMethod(this GeneratorTarget target, Compilation compilation)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (tree.FilePath != target.FilePath || target.Span.End > tree.Length)
            {
                continue;
            }

            if (tree.GetRoot().FindNode(target.Span) is MethodDeclarationSyntax declaration
                && declaration.Identifier.ValueText == target.MethodName)
            {
                return compilation.GetSemanticModel(tree).GetDeclaredSymbol(declaration) as IMethodSymbol;
            }
        }

        return null;
    }
}
