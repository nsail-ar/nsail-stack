// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace NSail.Data.Tests;

/// <summary>The indexed search seam (<c>SearchKeys</c>, data.md Indexes): the folded key the
/// database keeps on every write, the GIN trigram index the tenant leads, and the term helper —
/// names by every word, numbers by their digits as a whole, the walls applied as to any query.</summary>
public sealed class SearchKeyTests : IAsyncLifetime
{
    static readonly Guid Lumina = Guid.Parse("11111111-0000-0000-0000-000000000001");
    static readonly Guid Vision = Guid.Parse("22222222-0000-0000-0000-000000000002");
    static readonly Guid Centro = Guid.Parse("33333333-0000-0000-0000-000000000003");
    static readonly Guid Norte = Guid.Parse("44444444-0000-0000-0000-000000000004");

    readonly string _database = "nsail5023_" + Guid.NewGuid().ToString("N")[..12];

    DbContextOptions<SearchDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        await Execute("postgres", $"CREATE DATABASE \"{_database}\"");

        _options = new DbContextOptionsBuilder<SearchDbContext>()
            .UseNpgsql(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={_database}"))
            .Options;

        await using var db = Context(Lumina);

        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();

        await Execute("postgres", $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Fact]
    public void The_model_carries_the_key_the_extension_and_a_gin_index_the_tenant_leads()
    {
        using var db = Context(Lumina);

        var script = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE EXTENSION IF NOT EXISTS pg_trgm", script, StringComparison.Ordinal);
        Assert.Contains("CREATE EXTENSION IF NOT EXISTS btree_gin", script, StringComparison.Ordinal);
        Assert.Contains("\"SearchKey\" text GENERATED ALWAYS AS (replace(replace(replace(translate(normalize(", script, StringComparison.Ordinal);
        Assert.Contains("\"SearchNumbers\" text GENERATED ALWAYS AS (", script, StringComparison.Ordinal);
        Assert.Contains(
            "USING gin (\"TenantId\", \"SearchKey\" gin_trgm_ops, \"SearchNumbers\" gin_trgm_ops)",
            script,
            StringComparison.Ordinal);
    }

    /// <summary>The key stays deterministic, which is what lets the index serve its LIKE; every
    /// other text column keeps the model-wide collation.</summary>
    [Fact]
    public void The_key_takes_no_collation_and_the_sources_keep_theirs()
    {
        using var db = Context(Lumina);

        var lines = db.Database.GenerateCreateScript().Split('\n');

        Assert.All(
            lines.Where(line => line.Contains("\"SearchKey\" text", StringComparison.Ordinal)),
            key => Assert.DoesNotContain("COLLATE case_insensitive", key, StringComparison.Ordinal));
        Assert.Contains(Collations.CaseInsensitive, lines.Single(line => line.Contains("\"Last\" ", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_model_that_declares_no_key_gains_no_column_and_no_extension()
    {
        using var context = new TextDbContext(new DbContextOptionsBuilder<TextDbContext>()
            .UseNpgsql("Host=localhost;Database=none;Username=postgres")
            .Options);

        var script = context.Database.GenerateCreateScript();

        Assert.DoesNotContain(SearchKeys.Column, script, StringComparison.Ordinal);
        Assert.DoesNotContain("pg_trgm", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_key_is_folded_on_every_write_whatever_the_door()
    {
        var added = Guid.NewGuid();
        var seeded = Guid.NewGuid();

        await using (var db = Context(Lumina))
        {
            db.Add(Person(added, "Juan", "García"));

            await db.SaveChangesAsync();

            var person = await db.Set<SearchPerson>().SingleAsync(row => row.Id == added);

            person.Last = "Núñez";

            await db.SaveChangesAsync();

            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"SearchPeople\" (\"Id\", \"TenantId\", \"OrganizationId\", \"First\", \"Last\", \"Document\", \"Phone\") VALUES ({0}, {1}, {2}, 'ÁNGEL', 'Ibáñez', '20.111.222', '11 4555-0000')",
                seeded,
                Lumina,
                Centro);
        }

        await using var check = Context(Lumina);

        Assert.Equal("juan nunez", await Key(check, added));
        Assert.Equal("angel ibanez", await Key(check, seeded));
        Assert.Equal(" 20111222  1145550000 ", await check.Set<SearchPerson>()
            .Where(row => row.Id == seeded)
            .Select(row => EF.Property<string>(row, SearchKeys.NumbersColumn))
            .SingleAsync());
    }

    [Theory]
    [InlineData("garcia juan")]
    [InlineData("GARCÍA")]
    [InlineData("juan")]
    [InlineData("  Gar  ")]
    public async Task A_name_term_finds_every_word_in_any_order(string term)
    {
        var juan = await Seed(Person(Guid.NewGuid(), "Juan", "García"));
        await Seed(Person(Guid.NewGuid(), "Pedro", "Pérez"));

        Assert.Equal([juan], await Found(term));
    }

    /// <summary>The fold reaches the letters that do not decompose (ø, đ, ł), the ones the
    /// collation expands (ß, æ, œ), and a value or a term stored decomposed.</summary>
    [Theory]
    [InlineData("Søren", "Ødegård", "soren odegard", "ødegard søren")]
    [InlineData("Søren", "Ødegård", "soren odegard", "SØREN")]
    [InlineData("Novak", "Đoković", "novak dokovic", "đoković")]
    [InlineData("Paweł", "ŁUKASZ", "pawel lukasz", "łukasz")]
    [InlineData("Klaus", "Straße", "klaus strasse", "STRASSE")]
    [InlineData("Ægir", "Œuvre", "aegir oeuvre", "æGIR œuvre")]
    [InlineData("Jose\u0301", "Nun\u0303ez", "jose nunez", "josé núñez")]
    [InlineData("José", "Núñez", "jose nunez", "Jose\u0301 nu\u0301n\u0303ez")]
    [InlineData("Οδυσσεύς", "Λαέρτιος", "οδυσσευσ λαερτιοσ", "ΟΔΥΣΣΕΥΣ")]
    public async Task Every_letter_folds_to_one_lowercase_unaccented_key(string first, string last, string key, string term)
    {
        var person = await Seed(Person(Guid.NewGuid(), first, last));
        await Seed(Person(Guid.NewGuid(), "Pedro", "Pérez"));

        await using var db = Context(Lumina);

        Assert.Equal(key, await Key(db, person));
        Assert.Equal([person], await Found(term));
    }

    [Fact]
    public async Task A_word_the_row_does_not_hold_excludes_it()
    {
        await Seed(Person(Guid.NewGuid(), "Juan", "García"));

        Assert.Empty(await Found("garcia pedro"));
    }

    /// <summary>A space pasted from another application (U+00A0) parts the words as a typed one
    /// does.</summary>
    [Fact]
    public async Task A_hard_space_parts_the_words()
    {
        var juan = await Seed(Person(Guid.NewGuid(), "Juan", "García"));

        Assert.Equal([juan], await Found("garcia\u00A0juan"));
    }

    [Fact]
    public async Task A_like_wildcard_in_the_term_is_a_character_not_a_pattern()
    {
        await Seed(Person(Guid.NewGuid(), "Juan", "García"));

        Assert.Empty(await Found("g%a"));
    }

    [Fact]
    public async Task A_typed_percent_finds_the_row_that_holds_one()
    {
        var promo = await Seed(Person(Guid.NewGuid(), "Promo", "100%"));
        await Seed(Person(Guid.NewGuid(), "Promo", "1000"));

        Assert.Equal([promo], await Found("100%"));
    }

    [Theory]
    [InlineData("28.456.789")]
    [InlineData("28456789")]
    [InlineData("20-28456789-3")]
    [InlineData("11 4555-1234")]
    [InlineData("1145551234")]
    [InlineData("(11) 4555/1234")]
    public async Task A_number_finds_its_row_typed_with_or_without_separators(string term)
    {
        var person = Person(Guid.NewGuid(), "Juan", "García");
        person.Document = "28456789";
        person.Cuit = "20284567893";
        person.Phone = "11 4555-1234";

        var juan = await Seed(person);
        await Seed(Person(Guid.NewGuid(), "Pedro", "Pérez"));

        Assert.Equal([juan], await Found(term));
    }

    /// <summary>Equality, not containment: a part of a number is not the number.</summary>
    [Fact]
    public async Task A_number_matches_a_whole_number_not_a_part_of_one()
    {
        var person = Person(Guid.NewGuid(), "Juan", "García");
        person.Document = "28456789";

        await Seed(person);

        Assert.Empty(await Found("456"));
    }

    /// <summary>An entity that declares no number columns keeps its numbers in the words, separators
    /// and all: a number is looked for there as typed, so it finds what it is stored as.</summary>
    [Theory]
    [InlineData("0001-00001234", "0001-00001234")]
    [InlineData("11 4555-1234", "11 4555-1234")]
    [InlineData("28.456.789", "28.456.789")]
    [InlineData("123-456", "123")]
    public async Task A_number_without_number_columns_is_looked_for_as_typed(string stored, string term)
    {
        Guid voucher;

        await using (var db = Context(Lumina))
        {
            var row = new Voucher { Id = Guid.NewGuid(), Number = stored, Holder = "Juan García" };

            db.Add(row);
            db.Add(new Voucher { Id = Guid.NewGuid(), Number = "9999-99999999", Holder = "Pedro Pérez" });

            await db.SaveChangesAsync();

            voucher = row.Id;
        }

        await using var check = Context(Lumina);

        Assert.Equal([voucher], await check.Set<Voucher>().Search(term).Select(row => row.Id).ToListAsync());
    }

    [Fact]
    public async Task A_name_term_asks_no_number_column()
    {
        var optica = await Seed(Person(Guid.NewGuid(), "Óptica 9", "de Julio"));
        var other = Person(Guid.NewGuid(), "Pedro", "Pérez");
        other.Document = "29999999";
        await Seed(other);

        Assert.Equal([optica], await Found("Óptica 9 de Julio"));
    }

    [Fact]
    public async Task The_tenant_and_the_org_filter_apply_to_the_search()
    {
        var here = await Seed(Person(Guid.NewGuid(), "Juan", "García"));

        var elsewhere = Person(Guid.NewGuid(), "Juan", "García");
        elsewhere.OrganizationId = Norte;
        await Seed(elsewhere);

        await using (var other = Context(Vision))
        {
            other.Add(Person(Guid.NewGuid(), "Juan", "García"));

            await other.SaveChangesAsync();
        }

        await using var db = Context(Lumina, OrgScope.Of([Centro]));

        Assert.Equal([here], await db.Set<SearchPerson>().Search("garcia").Select(row => row.Id).ToListAsync());
    }

    [Fact]
    public async Task An_entity_with_no_key_is_refused_by_name()
    {
        await using var db = Context(Lumina);

        var refusal = Assert.Throws<InvalidOperationException>(() => db.Set<Unsearched>().Search("x"));

        Assert.Contains(nameof(Unsearched), refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_entity_with_no_key_is_refused_before_anyone_types()
    {
        await using var db = Context(Lumina);

        Assert.Throws<InvalidOperationException>(() => db.Set<Unsearched>().Search(null));
    }

    [Fact]
    public async Task A_blank_term_keeps_every_row()
    {
        await Seed(Person(Guid.NewGuid(), "Juan", "García"));
        await Seed(Person(Guid.NewGuid(), "Pedro", "Pérez"));

        Assert.Equal(2, (await Found("  ")).Count);
    }

    /// <summary>With sequential scans denied the planner still answers from the trigram index, for
    /// a name and for a number, and the index condition is the LIKE.</summary>
    [Theory]
    [InlineData("garcia juan")]
    [InlineData("28.456.789")]
    public async Task The_search_is_served_by_the_gin_index(string term)
    {
        var person = Person(Guid.NewGuid(), "Juan", "García");
        person.Document = "28456789";
        await Seed(person);

        await using var db = Context(Lumina, OrgScope.Of([Centro]));

        // Enough rows, and their statistics, that the planner weighs the index as it would on a
        // real table rather than reading a handful of pages whatever it is told.
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"SearchPeople\" (\"Id\", \"TenantId\", \"OrganizationId\", \"First\", \"Last\", \"Document\") SELECT gen_random_uuid(), {0}, {1}, md5(n::text), md5((n * 7)::text), (10000000 + n)::text FROM generate_series(1, 20000) AS n",
            Lumina,
            Centro);
        await db.Database.ExecuteSqlRawAsync("ANALYZE \"SearchPeople\"");

        await db.Database.OpenConnectionAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();

        await db.Database.ExecuteSqlRawAsync("SET LOCAL enable_seqscan = off");

        await using var command = db.Set<SearchPerson>().Search(term).CreateDbCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "EXPLAIN " + command.CommandText;

        var plan = await Plan(command);

        Assert.Contains("IX_SearchPeople_TenantId_SearchKey_SearchNumbers", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan", plan, StringComparison.Ordinal);

        // The LIKE itself is what the index answers, not only the tenant ahead of it.
        var conditions = plan.Split('\n').Where(line => line.Contains("Index Cond", StringComparison.Ordinal)).ToArray();

        Assert.NotEmpty(conditions);
        Assert.All(conditions, condition => Assert.Contains("~~", condition, StringComparison.Ordinal));
    }

    static async Task<string> Plan(DbCommand command)
    {
        var lines = new List<string>();

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return string.Join('\n', lines);
    }

    async Task<List<Guid>> Found(string term)
    {
        await using var db = Context(Lumina);

        return await db.Set<SearchPerson>().Search(term).Select(row => row.Id).ToListAsync();
    }

    async Task<Guid> Seed(SearchPerson person)
    {
        await using var db = Context(Lumina);

        db.Add(person);

        await db.SaveChangesAsync();

        return person.Id;
    }

    static Task<string> Key(SearchDbContext db, Guid id)
    {
        return db.Set<SearchPerson>()
            .Where(row => row.Id == id)
            .Select(row => EF.Property<string>(row, SearchKeys.Column))
            .SingleAsync();
    }

    static SearchPerson Person(Guid id, string first, string last)
    {
        return new SearchPerson { Id = id, OrganizationId = Centro, First = first, Last = last };
    }

    SearchDbContext Context(Guid tenant, OrgScope? scope = null)
    {
        return new SearchDbContext(_options, tenant, scope ?? OrgScope.Everywhere);
    }

    static async Task Execute(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={database}"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class SearchDbContext : DbContext, ITenanted, IHasOrgScope
{
    readonly Guid _tenant;
    readonly OrgScope _scope;

    public SearchDbContext(DbContextOptions<SearchDbContext> options, Guid tenant, OrgScope scope)
        : base(options)
    {
        _tenant = tenant;
        _scope = scope;
    }

    public Guid? TenantId
    {
        get { return _tenant; }
    }

    public OrgScope OrgScope
    {
        get { return _scope; }
    }

    // The stamp is AddDataAccess's interceptor and a bare context has none: the column is written
    // here the way it writes it.
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries().Where(entry => entry.State == EntityState.Added))
        {
            entry.Property("TenantId").CurrentValue = TenantId;
        }

        return base.SaveChangesAsync(cancellationToken);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.ApplyTenancy();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplySetups(this, [new SearchSetup()]);
    }
}

sealed class SearchSetup : IDbContextSetup
{
    public void Configure(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<SearchPerson>(person =>
        {
            person.ToTable("SearchPeople");
            person.HasKey(entity => entity.Id);
            person.Property(entity => entity.First).HasMaxLength(100);
            person.HasSearchKey(
                entity => new { entity.First, entity.Last },
                entity => new { entity.Document, entity.Cuit, entity.Phone });
        });

        modelBuilder.Entity<Voucher>(voucher =>
        {
            voucher.ToTable("Vouchers");
            voucher.HasKey(entity => entity.Id);
            voucher.HasSearchKey(entity => new { entity.Number, entity.Holder });
        });

        modelBuilder.Entity<Unsearched>(entity =>
        {
            entity.ToTable("Unsearched");
            entity.HasKey(row => row.Id);
        });
    }
}

public sealed class SearchPerson : IOrgScoped
{
    public Guid Id { get; set; }

    public Guid OrganizationId { get; set; }

    public string First { get; set; } = string.Empty;

    public string? Last { get; set; }

    public string? Document { get; set; }

    public string? Cuit { get; set; }

    public string? Phone { get; set; }
}

public sealed class Voucher
{
    public Guid Id { get; set; }

    public string Number { get; set; } = string.Empty;

    public string Holder { get; set; } = string.Empty;
}

public sealed class Unsearched
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;
}
