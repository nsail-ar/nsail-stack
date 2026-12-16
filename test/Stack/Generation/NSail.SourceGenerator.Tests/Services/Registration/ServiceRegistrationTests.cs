// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using NSail.Injection.Annotations;
using NSail.SourceGeneration.Annotations;
using NSail.SourceGeneration.Testing;
using NSail.SourceGenerator.Generation.Services;
using NSail.SourceGenerator.TestAssets.Services;
using System.Linq;

namespace NSail.SourceGenerator.Tests.Services.Registration;

public class ServiceRegistrationTests
{
    [Fact]
    public void AddServices_Generate()
    {
        var builder = new CompilationUnitBuilder()
            .AddSourceFiles("./Services/Registration/Sources/**/*.cs")
            .AddFrameworkReferences()
            .AddContainingAssembly<GeneratedAttribute>()
            .AddContainingAssembly<InjectableAttribute>()
            .AddContainingAssembly<ServiceB>()
            .AddContainingAssembly<ServiceLifetime>()
            .AddContainingAssembly<Microsoft.Extensions.DependencyInjection.IServiceCollection>();

        var compilation = builder.Build("ServiceRegistrationTestAssembly");

        var generator = new ServiceRegistrationSourceGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generator);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);

        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(outputCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var runResult = driver.GetRunResult();
        var generatedTrees = runResult.GeneratedTrees;

        Assert.NotEmpty(generatedTrees);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_partial_type_whose_marked_part_is_not_the_first_is_registered(bool markedFirst)
    {
        const string plain = "namespace Acme; public partial class Mailer { }";
        const string marked = "namespace Acme; public interface IMailer { } [NSail.Injection.Annotations.Injectable] public partial class Mailer : IMailer { }";
        const string holder = """
            namespace Acme.Holders;

            using Microsoft.Extensions.DependencyInjection;
            using NSail.SourceGeneration.Annotations;

            public static partial class Holder
            {
                [Generated(global::NSail.SourceGeneration.Annotations.Services.Registration)]
                public static partial void AddServicesRegistration(this IServiceCollection services);
            }
            """;

        var builder = new CompilationUnitBuilder();

        if (markedFirst)
        {
            builder.AddSource("A.cs", marked).AddSource("B.cs", plain);
        }
        else
        {
            builder.AddSource("A.cs", plain).AddSource("B.cs", marked);
        }

        var compilation = builder
            .AddSource("Holder.cs", holder)
            .AddFrameworkReferences()
            .AddContainingAssembly<GeneratedAttribute>()
            .AddContainingAssembly<InjectableAttribute>()
            .AddContainingAssembly<Microsoft.Extensions.DependencyInjection.IServiceCollection>()
            .Build("PartialRegistrationAssembly");

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new ServiceRegistrationSourceGenerator());
        driver = driver.RunGenerators(compilation);

        var text = string.Concat(driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()));

        Assert.Contains("Mailer", text);
    }
}
