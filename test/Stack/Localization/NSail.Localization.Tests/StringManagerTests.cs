// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using NSail.Localization;
using NSail.Metadata;
using NSail.Problems;

namespace NSail.Localization.Tests;

public sealed class StringManagerTests
{
    private sealed class FakeSource(string language, IReadOnlyDictionary<string, string> entries) : IStringSource
    {
        static readonly IReadOnlyDictionary<string, string> _empty = new Dictionary<string, string>();

        public IReadOnlyCollection<string> Languages => [language];

        public Task<IReadOnlyDictionary<string, string>> GetStrings(string requested)
        {
            return Task.FromResult(requested == language ? entries : _empty);
        }
    }

    private static StringManager Build(string culture, params IStringSource[] sources)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        return new StringManager(new StringCatalog(sources), new LanguageProvider(), new MetadataProvider());
    }

    private static Issue Missing(string entityKey)
    {
        return new Issue(
            "NotFound",
            "server text",
            "Store",
            new Dictionary<string, string> { ["entity"] = entityKey, ["id"] = "7" });
    }

    [Fact]
    public void Translate_resolves_the_current_language()
    {
        var manager = Build("es", new FakeSource("es", new Dictionary<string, string> { ["Greeting"] = "Hola" }));

        Assert.Equal("Hola", manager.Translate("Greeting"));
    }

    [Fact]
    public void Translate_returns_key_when_missing()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>()));

        Assert.Equal("Common.Missing", manager.Translate("Common.Missing"));
    }

    [Fact]
    public void Translate_prefers_explicit_fallback_over_key()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>()));

        Assert.Equal("literal", manager.Translate("Common.Missing", "literal"));
    }

    [Fact]
    public void Later_sources_override_earlier_ones()
    {
        var kit = new FakeSource("en", new Dictionary<string, string> { ["Title"] = "Kit" });
        var product = new FakeSource("en", new Dictionary<string, string> { ["Title"] = "Product" });

        var manager = Build("en", kit, product);

        Assert.Equal("Product", manager.Translate("Title"));
    }

    [Fact]
    public void Translate_issue_prefers_the_source_scoped_key()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>
        {
            ["Problems.RuleViolation"] = "generic",
            ["Problems.RuleViolation.HasChildren"] = "delete the children first"
        }));

        var issue = new Issue("RuleViolation", "english from the server", "HasChildren");

        Assert.Equal("delete the children first", manager.Translate(issue));
    }

    [Fact]
    public void Translate_issue_falls_back_to_the_code_then_the_message()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>
        {
            ["Problems.Required"] = "Required"
        }));

        Assert.Equal("Required", manager.Translate(new Issue("Required", "server text", "Name")));
        Assert.Equal("server text", manager.Translate(new Issue("Unmapped", "server text", "Name")));
    }

    [Fact]
    public void Translate_issue_fills_named_tokens()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>
        {
            ["Problems.OutOfRange"] = "must be between {from} and {to}"
        }));

        var issue = new Issue(
            "OutOfRange",
            "server text",
            "Age",
            new Dictionary<string, string> { ["from"] = "1", ["to"] = "10" });

        Assert.Equal("must be between 1 and 10", manager.Translate(issue));
    }

    [Fact]
    public void Translate_issue_with_both_bounds_reads_the_bounded_row_and_without_them_the_bare_one()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>
        {
            ["Problems.OutOfRange"] = "out of range",
            ["Problems.OutOfRangeBetween"] = "between {from} and {to}"
        }));

        var bounded = new Issue("OutOfRange", "m", "Qty", new Dictionary<string, string> { ["from"] = "1", ["to"] = "7" });

        Assert.Equal("between 1 and 7", manager.Translate(bounded));
        Assert.Equal("out of range", manager.Translate(new Issue("OutOfRange", "m", "Qty")));
    }

    [Fact]
    public void Translate_issue_reads_an_ISO_instant_on_the_readers_clock()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>
        {
            ["Problems.ConflictAt"] = "changed on {at}"
        }));
        var issue = new Issue(
            "ConflictAt",
            "server text",
            null,
            new Dictionary<string, string> { ["at"] = "2026-03-04T05:06:07Z" });
        var expected = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("en-US"));

        Assert.Equal($"changed on {expected}", TranslateUnder(CultureInfo.GetCultureInfo("es-AR"), manager, issue));
    }

    // The language's bare neutral culture, the Stack's own ambient, carries no pattern of the app's.
    [Fact]
    public void Translate_issue_reads_an_ISO_instant_in_the_region_under_the_languages_bare_culture()
    {
        var manager = Build("es", new FakeSource("es", new Dictionary<string, string>
        {
            ["Problems.ConflictAt"] = "cambió el {at}"
        }));
        var issue = new Issue(
            "ConflictAt",
            "server text",
            null,
            new Dictionary<string, string> { ["at"] = "2026-03-04T05:06:07Z" });
        var expected = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("es-AR"));

        Assert.Equal($"cambió el {expected}", TranslateUnder(CultureInfo.GetCultureInfo("es"), manager, issue));
    }

    // nsail#5255: an ambient culture in the app's language carries the patterns the app set.
    [Fact]
    public void Translate_issue_reads_an_ISO_instant_in_the_patterns_the_app_set()
    {
        var manager = Build("es", new FakeSource("es", new Dictionary<string, string>
        {
            ["Problems.ConflictAt"] = "cambió el {at}"
        }));
        var issue = new Issue(
            "ConflictAt",
            "server text",
            null,
            new Dictionary<string, string> { ["at"] = "2026-03-04T05:06:07Z" });
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("es").Clone();
        culture.DateTimeFormat.ShortDatePattern = "dd/MM/yyyy";
        culture.DateTimeFormat.ShortTimePattern = "HH:mm";
        var expected = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

        Assert.Equal($"cambió el {expected}", TranslateUnder(culture, manager, issue));
    }

    private static string TranslateUnder(CultureInfo ambient, StringManager manager, Issue issue)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = ambient;

        try
        {
            return manager.Translate(issue);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("es", "2026-12-25", "closed on 25/12/2026.")]
    [InlineData("es", "2026-12-25, 2027-01-01", "closed on 25/12/2026, 01/01/2027.")]
    [InlineData("en", "2026-12-25, 2027-01-01", "closed on 12/25/2026, 01/01/2027.")]
    public void Translate_issue_writes_ISO_dates_in_the_readers_short_date(string language, string dates, string expected)
    {
        var manager = Build(language, new FakeSource(language, new Dictionary<string, string>
        {
            ["Problems.ClosedOn"] = "closed on {dates}."
        }));
        var issue = new Issue(
            "ClosedOn",
            "server text",
            "Day",
            new Dictionary<string, string> { ["dates"] = dates });

        Assert.Equal(expected, manager.Translate(issue));
    }

    [Theory]
    [InlineData("value", "1.1")]
    [InlineData("id", "10.50")]
    [InlineData("code", "1.1.0")]
    [InlineData("code", "2026-12-25")]
    [InlineData("code", "1,234.56")]
    public void Translate_issue_fills_what_is_not_a_measure_as_sent(string name, string text)
    {
        var manager = Build("es", new FakeSource("es", new Dictionary<string, string>
        {
            ["Problems.Taken"] = "taken {" + name + "}."
        }));
        var issue = new Issue("Taken", "server text", null, new Dictionary<string, string> { [name] = text });

        Assert.Equal($"taken {text}.", manager.Translate(issue));
    }

    [Theory]
    [InlineData("soon")]
    [InlineData("2026-12-25, soon")]
    [InlineData("2026-12-25,2027-01-01")]
    [InlineData("2026-02-30")]
    [InlineData("")]
    public void Translate_issue_fills_dates_that_are_not_ISO_as_sent(string dates)
    {
        var manager = Build("es", new FakeSource("es", new Dictionary<string, string>
        {
            ["Problems.ClosedOn"] = "closed on {dates}."
        }));
        var issue = new Issue(
            "ClosedOn",
            "server text",
            null,
            new Dictionary<string, string> { ["dates"] = dates });

        Assert.Equal($"closed on {dates}.", manager.Translate(issue));
    }

    [Theory]
    [InlineData("es", "The sphere runs from -30,00 to 30,00.")]
    [InlineData("en", "The sphere runs from -30.00 to 30.00.")]
    public void Translate_issue_writes_invariant_decimals_with_the_readers_separator(string language, string expected)
    {
        var manager = Build(language, new FakeSource(language, new Dictionary<string, string>
        {
            ["Problems.Range"] = "The sphere runs from {min} to {max}."
        }));
        var issue = new Issue(
            "Range",
            "server text",
            null,
            new Dictionary<string, string> { ["min"] = "-30.00", ["max"] = "30.00" });

        Assert.Equal(expected, manager.Translate(issue));
    }

    [Fact]
    public void Translate_issue_leaves_unmatched_tokens_alone()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>
        {
            ["Problems.MaxLength"] = "no more than {max}"
        }));

        Assert.Equal("no more than {max}", manager.Translate(new Issue("MaxLength", "server text")));
    }

    // What nsail#856 was about: {entity} used to be filled with the CLR type name, so a Spanish
    // counter read "No se encontró Store". The argument is the concept's key and the label is
    // resolved here, because the browser has no entity assembly to derive one from.
    [Fact]
    public void Translate_issue_reads_the_entity_argument_as_a_concept_key()
    {
        var manager = Build("es", new FakeSource("es", new Dictionary<string, string>
        {
            ["Problems.NotFound"] = "No se encontró {entity}",
            ["Products.Store"] = "Depósito",
            ["Accounting.VoucherType"] = "Tipo de Comprobante"
        }));

        Assert.Equal("No se encontró Depósito", manager.Translate(Missing("Products.Store")));
        Assert.Equal("No se encontró Tipo de Comprobante", manager.Translate(Missing("Accounting.VoucherType")));
    }

    [Fact]
    public void Translate_issue_falls_back_to_the_type_name_when_the_concept_has_no_label()
    {
        var manager = Build("es", new FakeSource("es", new Dictionary<string, string>
        {
            ["Problems.NotFound"] = "No se encontró {entity}"
        }));

        Assert.Equal("No se encontró Store", manager.Translate(Missing("Products.Store")));
    }

    [Fact]
    public void Translate_count_picks_the_plural_variant()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>
        {
            ["Children"] = "{0} child",
            ["Children.Plural"] = "{0} children"
        }));

        Assert.Equal("{0} child", manager.Translate("Children", 1));
        Assert.Equal("{0} children", manager.Translate("Children", 2));
        Assert.Equal("{0} children", manager.Translate("Children", 0));
    }

    [Fact]
    public void Translate_count_falls_back_when_there_is_no_plural()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string>
        {
            ["Children"] = "{0} children"
        }));

        Assert.Equal("{0} children", manager.Translate("Children", 5));
    }

    [Fact]
    public void Catalog_serves_each_language_independently()
    {
        var catalog = new StringCatalog(new[]
        {
            new FakeSource("es", new Dictionary<string, string> { ["Greeting"] = "Hola" }),
            new FakeSource("en", new Dictionary<string, string> { ["Greeting"] = "Hello" })
        });

        var language = new LanguageProvider { Current = "es" };
        var manager = new StringManager(catalog, language, new MetadataProvider());

        Assert.Equal("Hola", manager.Translate("Greeting"));

        language.Current = "en";

        Assert.Equal("Hello", manager.Translate("Greeting"));
    }

    [Fact]
    public void TryTranslate_reports_presence()
    {
        var manager = Build("en", new FakeSource("en", new Dictionary<string, string> { ["Greeting"] = "Hello" }));

        Assert.True(manager.TryTranslate("Greeting", out var found));
        Assert.Equal("Hello", found);

        Assert.False(manager.TryTranslate("Missing", out var missing));
        Assert.Equal(string.Empty, missing);
    }

    private sealed class OffThreadSource : IStringSource
    {
        public IReadOnlyCollection<string> Languages => [];

        public async Task<IReadOnlyDictionary<string, string>> GetStrings(string language)
        {
            await Task.Delay(20).ConfigureAwait(false);

            return new Dictionary<string, string> { ["Greeting"] = "Hello" };
        }
    }

    private sealed class SingleThreadContext : SynchronizationContext
    {
        public int Posts;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref Posts);
        }
    }

    // Blocking on purpose: awaiting under the stalled context is the deadlock being proved absent.
#pragma warning disable xUnit1031
    [Fact]
    public void GetAsync_does_not_deadlock_on_a_single_threaded_context()
    {
        var catalog = new StringCatalog([new OffThreadSource()]);
        var previous = SynchronizationContext.Current;
        var context = new SingleThreadContext();
        SynchronizationContext.SetSynchronizationContext(context);

        try
        {
            var load = catalog.GetAsync("en");

            Assert.True(load.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal(0, context.Posts);
            Assert.Equal("Hello", load.Result["Greeting"]);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

#pragma warning restore xUnit1031

    [Fact]
    public void Get_throws_instead_of_blocking_on_a_pending_source()
    {
        var catalog = new StringCatalog([new OffThreadSource()]);

        Assert.Throws<InvalidOperationException>(() => catalog.Get("en"));
    }

    [Fact]
    public async Task An_unknown_language_answers_the_default_without_adding_an_entry()
    {
        var catalog = new StringCatalog(
            [new FakeSource("es", new Dictionary<string, string> { ["Greeting"] = "Hola" })],
            new LanguageOptions { Default = "es" });

        var first = await catalog.GetAsync("zz");
        var second = catalog.Get("yy");

        Assert.Equal("Hola", first["Greeting"]);
        Assert.Same(first, second);
        Assert.Same(first, catalog.Get("ES"));
    }
}
