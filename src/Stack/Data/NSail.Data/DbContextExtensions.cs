// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NSail.Messaging.Runtime.Pipelines;
using NSail.Messaging.Runtime.UnitOfWork;
using NSail.Privacy;

namespace NSail.Data;

public static class DbContextExtensions
{
    /// <summary>Applies every kit's model configuration, the Stack's own three tables — the seed
    /// history, the tenant state and the keys this build declares — the search keys entities
    /// declared (<see cref="SearchKeys"/>), and then the five rules the Stack sets over the whole
    /// model: the row version, the case-insensitive collation, the personal-data comment each
    /// declaration carries to its column, the tenant column with the filter that rides it, and
    /// the org filter over what the map classifies as having happened at a branch. The context is a parameter because
    /// both filters have to reach the scope of whichever context runs the query — see
    /// <see cref="ITenanted"/> and <see cref="IHasOrgScope"/>.</summary>
    public static void ApplySetups<TDbContext>(
        this ModelBuilder modelBuilder,
        TDbContext context,
        IEnumerable<IDbContextSetup> setups)
        where TDbContext : DbContext, ITenanted, IHasOrgScope
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        foreach (var setup in setups)
        {
            setup.Configure(modelBuilder);
        }

        ApplySeedHistory(modelBuilder);
        ApplyTenantState(modelBuilder);
        ApplyDeclaredFeatures(modelBuilder);
        SearchKeys.Apply(modelBuilder);
        ApplyRowVersion(modelBuilder);
        ApplyCaseInsensitiveText(modelBuilder);
        ApplyPersonalData(modelBuilder);
        TenantColumn.Apply(modelBuilder.Model, context);
        OrgFilter.Apply(modelBuilder.Model, context);
    }

    /// <summary>What a product's context states about tenancy in its own
    /// <c>ConfigureConventions</c>, and the only thing it states. EF's foreign-key index
    /// convention is removed because the tenant leads every index this model carries
    /// (data-tenancy.md, The tenant is a column): left in place it would put its own
    /// single-column index back beside each tenant-leading one, and the small tenant would go
    /// on paying the large one's size through the index nobody asked for.</summary>
    public static void ApplyTenancy(this ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        configurationBuilder.Conventions.Remove(typeof(ForeignKeyIndexConvention));
    }

    // The tenant's own migration history, one of the three tables the Stack owns. It is configured
    // here rather than contributed as an IDbContextSetup because a product that forgot to
    // compose it would have a seed chain nothing records — every step re-running on every touch —
    // and the whole point of the pass over the model is that no composition can forget a rule.
    // The tenant column, its filter and the tenant-leading index arrive from the passes below,
    // exactly as they do for a kit's entity.
    static void ApplySeedHistory(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppliedSeedStep>(entity =>
        {
            entity.ToTable("AppliedSeedSteps");
            entity.HasKey(row => row.Id);

            entity.Property(row => row.Step)
                .HasMaxLength(128)
                .IsRequired();

            entity.HasIndex(row => row.Step)
                .IsUnique();
        });
    }

    // What the install records about its tenants, beside the history above and for the same
    // reason: a product that forgot to compose it would serve a suspended customer. The tenant
    // is the key and not a column the passes below put there — the row is install-scoped, so
    // nothing stamps it and no filter hides it, and whoever operates the fleet writes it by that
    // key from outside the app (data-tenancy.md, Tenant state).
    static void ApplyTenantState(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TenantState>(entity =>
        {
            entity.ToTable("TenantStates");
            entity.HasKey(row => row.TenantId);

            entity.Property(row => row.TenantId)
                .ValueGeneratedNever();

            entity.Property(row => row.Status)
                .HasMaxLength(32)
                .IsRequired();

            entity.Property(row => row.Plan)
                .HasMaxLength(32);

            // jsonb, which is the one place in this table where the type is more than storage:
            // the writer outside this codebase has to read and amend ONE key of the bag in plain
            // SQL, and that is what Postgres' own key/value type is for. No length, because
            // what bounds it is the set of keys somebody declared.
            entity.Property(row => row.Entitlements)
                .HasColumnType("jsonb");

            // jsonb for the same writer: the request a tenant is born with is a bag of its own
            // that the Stack carries and the product's seed reads.
            entity.Property(row => row.Bootstrap)
                .HasColumnType("jsonb");

            entity.Property(row => row.Reason)
                .HasMaxLength(32);

            // Long enough for a sentence and short enough that nobody writes a page into it:
            // what it feeds is one paragraph of a document with no app behind it.
            entity.Property(row => row.Message)
                .HasMaxLength(500);
        });
    }

    // What this build says it can be sold, beside the two above and for the third turn of the
    // same reason: a product that forgot to compose it would leave whoever writes the bags typing
    // keys from memory. It is the only one of the three the app WRITES and never reads — the
    // catalog it is written from is the app's own answer — so the contract runs outwards here,
    // and the install-scoped marker keeps the tenant column and its filter off a row that is the
    // install's (data-tenancy.md, What this build declares).
    static void ApplyDeclaredFeatures(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DeclaredFeature>(entity =>
        {
            entity.ToTable("DeclaredFeatures");
            entity.HasKey(row => row.Key);

            // Long enough for a dotted key a module composes out of its own name
            // ("organizations.max"), and bounded because what bounds the set is a declaration in
            // code: a key no build declares cannot reach this table at all.
            entity.Property(row => row.Key)
                .HasMaxLength(128);

            entity.Property(row => row.Kind)
                .HasMaxLength(16)
                .IsRequired();
        });
    }

    // IVersioned says only "this entity is edited through a form that outlives its read"; what a
    // version token IS belongs to the provider, and IsRowVersion is the whole of what is said
    // here. The Postgres provider answers it with the row's own transaction id — a system column
    // that costs no storage and that nothing has to remember to bump — and another provider
    // would answer with its own native one. Naming either would tie the seam to a database.
    static void ApplyRowVersion(ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes().ToArray())
        {
            if (!typeof(IVersioned).IsAssignableFrom(entity.ClrType))
            {
                continue;
            }

            modelBuilder.Entity(entity.ClrType)
                .Property(nameof(IVersioned.Version))
                .IsRowVersion();
        }
    }

    // Postgres compares text byte for byte, so every `search=` filter would stop matching
    // the moment a lowercase term met a capitalized name. The rule is set once over the
    // whole model instead of per query: a case- and accent-insensitive collation on every
    // text column, so handlers keep writing plain Contains and no call site can forget. That
    // Contains is an unanchored LIKE no index serves; an entity whose search has to scale declares
    // a search key instead (SearchKeys), whose column stays deterministic so its index can.
    static void ApplyCaseInsensitiveText(ModelBuilder modelBuilder)
    {
        modelBuilder.HasCollation(
            Collations.CaseInsensitive,
            locale: Collations.CaseInsensitiveLocale,
            provider: Collations.CaseInsensitiveProvider,
            deterministic: false);

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                if (property.ClrType != typeof(string))
                {
                    continue;
                }

                // A string the model stores as something that is not text at all — a jsonb bag
                // (TenantState.Entitlements) — takes no collation: Postgres refuses one on such a
                // type and the migration that adds the column would not apply. Every other named
                // type still gets the rule (Collations.Collatable).
                if (!Collations.Collatable(property.GetColumnType()))
                {
                    continue;
                }

                if (property.PropertyInfo?.IsDefined(typeof(CaseSensitiveAttribute), inherit: true) == true
                    || SearchKeys.IsKey(property))
                {
                    continue;
                }

                property.SetCollation(Collations.CaseInsensitive);
            }
        }
    }

    // A program outside the app has to be able to tell which columns hold a person's datum: the
    // fleet runner that copies a tenant's rows into somewhere people and agents walk knows no
    // product, no kit and no entity, and reads only the catalog. So the declaration the property
    // wears rides the model into Postgres's own col_description, set once over the whole model
    // for the reason the collation is — a per-kit fluent call is one a kit can forget, and this
    // is the rule nobody may forget. Only the personal declaration writes: a column with no
    // comment holds no personal datum, and what makes the declaration unforgettable is the sweep
    // that demands one (NotPersonalAttribute).
    static void ApplyPersonalData(ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                var declaration = property.PropertyInfo?
                    .GetCustomAttribute<PersonalAttribute>(inherit: true);

                if (declaration is null)
                {
                    continue;
                }

                property.SetComment(PersonalDataComment.For(declaration.Kind));
            }
        }
    }

    /// <summary>Rides the version the caller loaded with into the UPDATE's own WHERE, so the
    /// check and the write are one statement and no read can sit between them. Called after
    /// loading the row and before mutating it; a zero version means the caller holds no token
    /// (a background job) and states no OPINION about one. Any other version the row does not
    /// carry refuses the write — among them a form's "read no row" (StoredSettings.NoRow),
    /// which no loaded row carries.
    ///
    /// It does not make the write unconditional: the entity's OWN xmin is a concurrency token
    /// on every model (ApplyRowVersion), tracked from the load that produced <paramref
    /// name="entity"/> whether this method says anything or not — a second writer between that
    /// load and the caller's SaveChangesAsync still earns a DbUpdateConcurrencyException. A
    /// caller that means "write over whatever is there" (DbSettingsManager.Save) has to catch
    /// that itself and retry.</summary>
    public static void ExpectVersion(this DbContext db, IVersioned entity, uint version)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (version == 0)
        {
            return;
        }

        db.Entry(entity).Property(nameof(IVersioned.Version)).OriginalValue = version;
    }

    public static IServiceCollection SetDefaultDbContext<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        // The scope's one TDbContext, not a second instance: the unit of work enlists DbContext,
        // and a handler that injects the concrete type has to save inside that same transaction.
        services.AddScoped<DbContext>(provider => provider.GetRequiredService<TDbContext>());
        services.AddUnitOfWork();
        services.TryAddScoped<EntityMapper>();

        return services;
    }

    /// <summary>Enlists the scope's <see cref="DbContext"/> in the messaging runtime's ambient
    /// unit of work: one transaction per outermost in-process send, joined by every send nested
    /// inside it. Called by <see cref="SetDefaultDbContext{TDbContext}"/>, and directly by a
    /// harness that composes its context some other way.</summary>
    public static IServiceCollection AddUnitOfWork(this IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IUnitOfWork, DbContextUnitOfWork>());

        // The seam a handler registers on-commit work through, beside the unit it waits for:
        // AddMessaging TryAdds the same one, since a client host has a send and no store, and a
        // host that has a store composes this and not always that (a hand-registered context).
        services.TryAddScoped<AfterCommit>();

        // A host that owns a store is the only one that can lose a concurrency race, and the
        // only one whose pipeline has to answer for it. Registered here rather than beside the
        // context itself so a harness composing its own context the long way gets the same
        // refusal a product gets — TryAddEnumerable cannot speak about open generics, so the
        // duplicate is checked for by hand.
        if (!services.Any(service => service.ImplementationType == typeof(ConcurrencyInterceptor<>)))
        {
            services.AddScoped(typeof(IInterceptor<>), typeof(ConcurrencyInterceptor<>));
            services.AddScoped(typeof(IInterceptor<,>), typeof(ConcurrencyInterceptor<,>));
        }

        return services;
    }

    /// <summary>Whether this host's work runs on a per-tenant connection. A startup pass over
    /// "the install's database" has nothing to run against when it does: the databases are the
    /// tenants' own, each reached — and migrated — by its own first request.</summary>
    public static bool ConnectsPerTenant(this IHost host)
    {
        ArgumentNullException.ThrowIfNull(host);

        return host.Services.GetService<TenancyOptions>()?.Connection == TenancyScope.Tenant;
    }

    /// <summary>Whether this host resolves a tenant per request at all — either wall. What
    /// depends on the wall itself asks <see cref="ConnectsPerTenant"/>; what depends only on
    /// somebody having said who the caller is (the edge that reads the header, the wall that
    /// compares the credential against it) asks this.</summary>
    public static bool ResolvesTenants(this IHost host)
    {
        ArgumentNullException.ThrowIfNull(host);

        return host.Services.GetService<TenancyOptions>() is { } tenancy
            && (tenancy.Connection == TenancyScope.Tenant || tenancy.Rows == TenancyScope.Tenant);
    }

    /// <summary>
    /// Applies pending EF migrations for <typeparamref name="TDbContext"/>.
    /// Call once at host startup (after <c>Build()</c>, before serving requests).
    /// Does nothing under a per-tenant connection — see <see cref="ConnectsPerTenant"/>.
    /// </summary>
    public static async Task ApplyMigrations<TDbContext>(this IHost host, CancellationToken cancellationToken = default)
        where TDbContext : DbContext
    {
        if (host.ConnectsPerTenant())
        {
            return;
        }

        await using var scope = host.Services.CreateAsyncScope();

        var db = scope.ServiceProvider.GetRequiredService<TDbContext>().Database;

        // MigrateAsync creates the database when it is not there, which is what a fresh slot and
        // a fresh cell lean on; the connection below cannot be opened before it exists, so the
        // same creator the migrator would have used is asked first and the rest is unchanged.
        var creator = db.GetService<IRelationalDatabaseCreator>();

        if (!await creator.ExistsAsync(cancellationToken))
        {
            await creator.CreateAsync(cancellationToken);
        }

        // The chain is the INSTALL's own work and its seed writes the install's own rows, so the
        // connection says so. A startup scope resolves no tenant, and where the rows are a
        // tenant's that leaves the session setting empty — the right answer for a background
        // job and the wrong one here: the forced row policies would refuse the seed's INSERTs and
        // the install would never come up (TenantPolicies). The connection is opened explicitly
        // so the setting outlives the statement that wrote it and the whole chain runs on it.
        await db.OpenConnectionAsync(cancellationToken);

        try
        {
            await TenantSession.Enter(db.GetDbConnection(), Tenant.None.RowKey, cancellationToken);
            await db.MigrateAsync(cancellationToken);
        }
        finally
        {
            await db.CloseConnectionAsync();
        }
    }

    /// <summary>Has the context stamp the audit columns of every <see cref="IAudited"/> entity on
    /// save, from the context's own <c>OnConfiguring</c>: the one place every way of building the
    /// context (the host, the design-time factory a test fixture reuses) passes through.</summary>
    public static DbContextOptionsBuilder UseAuditStamps(this DbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.AddInterceptors(AuditStamp.Instance);
    }
}
