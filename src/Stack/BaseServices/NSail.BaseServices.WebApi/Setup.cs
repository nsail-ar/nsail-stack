// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.OpenApi;
using NSail.Backup;
using NSail.Configuration;
using NSail.Data;
using NSail.Messaging.Queue;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Pipelines;
using NSail.Messaging.WebApi.Push;
using NSail.Messaging.WebApi;
using NSail.Localization;
using NSail.Metadata;
using NSail.Security;
using NSail.Telemetry;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace NSail.BaseServices.WebApi;

public static class Setup
{
    public static void AddBaseWebApi(this WebApplicationBuilder builder)
    {
        // First, so the Mediator span is the outermost interceptor: a kit's
        // AddSecurityEnforcement registers after this, and SendPipeline chains in
        // registration order, so a refusal falls inside the span instead of before it.
        //
        // The second wall's instrument and the durable queue's are named from here and not from
        // inside AddTelemetry: an arrow from the telemetry module to either of those would put
        // the OTLP exporter behind every host with a store and EF Core behind every host that
        // exports a span. This composition has all three modules already.
        //
        // Named whether or not this host composes the queue, because a meter nobody emits on
        // costs a subscription and nothing else, while the reverse — naming it where AddQueue
        // runs — would need the exporter packages inside NSail.Messaging.Queue.
        builder.AddTelemetry(TenantPolicies.MeterName, QueueMetrics.MeterName);

        builder.Services.AddMessaging();
        builder.Services.AddMessagingJson();
        builder.Services.AddErrorHandler();
        builder.Services.AddScoped<EndpointGateMiddleware>();
        builder.Services.AddSingleton<CrossSiteGateMiddleware>();

        // Singleton, and that is the whole of what it is: the counters ARE the middleware, so
        // one built per request would count to one and cap nothing.
        builder.Services.AddSingleton<ThrottleMiddleware>();

        // The tenant's budget counts the same way, and asks its figure of a provider whose base
        // has none: TryAdd, so a product that reads its plan registers its own either side of
        // this call.
        builder.Services.AddSingleton<RequestBudgetMiddleware>();
        builder.Services.TryAddScoped<RequestBudgetProvider>();

        builder.Services.AddSingleton<BuildVersionMiddleware>();
        builder.Services.AddSingleton<ResponseHeadersMiddleware>();

        // Subdomains are tenants of the same install, all served over HTTPS; preload is left off
        // because it is a one-way commitment for every subdomain of the registrable domain.
        builder.Services.AddHsts(options =>
        {
            options.IncludeSubDomains = true;
        });

        builder.Services.AddScoped<ProxySecretMiddleware>();
        builder.Services.AddScoped<TenancyMiddleware>();
        builder.Services.AddScoped<TenantStateMiddleware>();
        builder.Services.AddScoped<TenantClaimMiddleware>();
        builder.Services.AddScoped<TicketEpochMiddleware>();

        // The wall for what the middleware cannot reach: an open circuit's sends and the push
        // feeds are not requests, so the suspension is asked again on every send.
        builder.Services.AddScoped(typeof(IInterceptor<>), typeof(TenantStateInterceptor<>));
        builder.Services.AddScoped(typeof(IInterceptor<,>), typeof(TenantStateInterceptor<,>));
        builder.Services.AddScoped<CredentialMiddleware>();
        builder.Services.TryAddSingleton(sp => new MembershipStampMemo(
            sp.GetService<TenancyOptions>() ?? new TenancyOptions(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));

        // The install's own say over the credentials it mints, loaded here because this is where
        // the configuration is in hand: AddSecurity's TryAdd leaves this one standing, and a
        // composition that calls AddSecurity first leaves it last, so either order resolves the
        // install's value and not the default.
        var security = builder.Configuration.Load<SecurityOptions>();

        builder.Services.AddSingleton(security);

        // Post-configured, so it lands after the framework's own setup, which — when
        // ASPNETCORE_FORWARDEDHEADERS_ENABLED is on — empties both known lists, and two empty
        // lists make the middleware believe every peer. Whichever middleware runs, the
        // framework's or UseBaseWebApi's, reads these options, so the install's list is the
        // whole trust and an empty one believes nobody.
        builder.Services
            .AddOptions<ForwardedHeadersOptions>()
            .PostConfigure<SecurityOptions>((options, security) =>
            {
                Trust(options, security.TrustedProxies);
            });

        // Ahead of AddSecurity's own TryAdd, for the same reason as the push audience below: the
        // bag a message's feature mark is gated against is what the install records about this
        // tenant, and only a composition that has the store can read it.
        builder.Services.AddScoped<FeatureProvider, TenantStateFeatureProvider>();

        // Beside it, and TryAdd so AddSecurity's own call leaves it standing: the catalog is what
        // turns a bag's silence about a key into the key owner's declared default, and a host
        // that composes no kit — which is every host of this suite's own shape — still has to
        // resolve the provider above.
        builder.Services.TryAddSingleton<Features>();

        // And what that catalog says, published to the install's own table for whoever operates
        // the fleet to read — the one write this composition owes outwards, and here for the same
        // reason as the provider above: it is the composition that has both the catalog and the
        // store.
        builder.Services.AddHostedService<FeaturePublisher>();

        // Ahead of AddPush's own TryAdd: a push reaches the tenant it was published in, and a
        // connection joins the tenant the edge resolved for it.
        builder.Services.AddScoped<PushAudience, TenantPushAudience>();
        builder.Services.AddPush();

        // Not left at the framework default: AddRouting keys ThrowOnBadRequest to
        // IsDevelopment(), so outside Development a binding failure never becomes a
        // BadHttpRequestException — RequestDelegateFactory answers a bare, unlogged 400 and
        // ErrorMiddleware's mapped arm is dead code. Set unconditionally, the exception path
        // is the same one in every environment.
        builder.Services.Configure<RouteHandlerOptions>(options =>
        {
            options.ThrowOnBadRequest = true;
        });

        // The key ring's home is the install's own, not the framework default: the default is a
        // machine-dependent profile folder nothing can package, so an install restored elsewhere
        // would come back with every sealed secret unreadable. Under the content root it travels
        // in the backup archive (KeyRing). The application name is set because the default
        // isolates by content-root path, so a restore to another path could not unprotect it.
        var dataProtection = builder.Services
            .AddDataProtection()
            .SetApplicationName(builder.Environment.ApplicationName)
            .PersistKeysToFileSystem(KeyRing.Home(builder.Environment.ContentRootPath));

        // Handed to both calls: on Linux the decryptor otherwise looks the certificate up by
        // thumbprint in a store a file-loaded one is not in, and the host could not read the keys
        // it writes. A file not there yet is refused by UseBaseWebApi, not here: the restore verb
        // runs between the two and is what brings it back.
        if (KeyRing.CertificatePath(builder.Environment.ContentRootPath, security.KeyRingCertificate) is { } certificatePath)
        {
            if (File.Exists(certificatePath))
            {
                var certificate = KeyRing.LoadCertificate(certificatePath);

                dataProtection
                    .ProtectKeysWithCertificate(certificate)
                    .UnprotectKeysWithAnyCertificate(certificate);
            }
            else
            {
                builder.Services.Configure<KeyManagementOptions>(options =>
                {
                    options.XmlEncryptor = new MissingCertificateEncryptor(certificatePath);
                });
            }
        }

        builder.Services.AddAuthorization();

        builder.Services.AddMetadata();

        // The words of the suspended page (TenantStateMiddleware), which this project draws
        // itself because the gate stands ahead of every asset the app would style it with.
        builder.Services.AddStringsFromAssembly();

        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "NSail API",
                Version = "v1",
                Description = "Generated endpoints"
            });
        });

        // Configured with its dependency instead of inside the delegate above: AddSwaggerGen's
        // delegate is handed the options only, so the provider it needs would have to be a new
        // one — and a host's own MetadataProvider policy is exactly what the id must follow.
        builder.Services
            .AddOptions<SwaggerGenOptions>()
            .Configure<MetadataProvider>((options, metadata) =>
            {
                var resolver = new SchemaIdResolver(metadata);

                options.CustomSchemaIds(resolver.For);
            });
    }

    public static void UseBaseWebApi(this WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("NSail.BaseServices.WebApi");

        var security = app.Services.GetRequiredService<SecurityOptions>();
        var trusted = security.TrustedProxies;
        var resolves = app.ResolvesTenants();

        // Development runs on the machine itself, with no proxy in front, nobody else on the
        // port and nothing sealed worth forging, so none of these keys is asked there.
        if (!app.Environment.IsDevelopment())
        {
            if (trusted.Length == 0)
            {
                throw new InvalidOperationException("Security:TrustedProxies is empty: name the proxy in front of this host, by address or CIDR network, so its forwarded headers are believed and nobody else's are.");
            }

            if (resolves && string.IsNullOrWhiteSpace(app.Services.GetRequiredService<TenancyOptions>().ProxySecret))
            {
                throw new InvalidOperationException("Tenancy:ProxySecret is empty: X-NSail-Tenant would be believed from whoever sends it. Set the word the proxy writes beside it.");
            }

            if (string.IsNullOrWhiteSpace(security.KeyRingCertificate))
            {
                throw new InvalidOperationException($"{KeyRing.CertificateKey} is empty: the DataProtection keys would sit on disk in clear, and a copy of them opens and forges everything this host seals. Name the certificate they are encrypted with.");
            }
        }

        if (KeyRing.CertificatePath(app.Environment.ContentRootPath, security.KeyRingCertificate) is { } certificatePath && !File.Exists(certificatePath))
        {
            throw new InvalidOperationException(KeyRing.NoCertificateAt(certificatePath));
        }

        // The framework installs its own middleware when its variable is on (a startup filter,
        // ahead of everything here), reading the same options AddBaseWebApi narrowed; the Stack
        // installs it only where that filter did not, so a header is never read twice.
        if (Forwards(app.Configuration))
        {
            if (!FrameworkForwards(app.Configuration))
            {
                app.UseForwardedHeaders();
            }
        }
        else if (!app.Environment.IsDevelopment())
        {
            logger.LogWarning("Forwarded headers are off: behind a proxy every caller shares the proxy's address, so one flood closes every public door for everyone. Set ASPNETCORE_FORWARDEDHEADERS_ENABLED and Security:TrustedProxies.");
        }

        // Outermost, and both only register an OnStarting callback, so nothing below can drop
        // the headers by rewriting the response. The build rides on a signed-in caller's
        // answers, a refusal included, but not on one cut short before authentication.
        app.UseMiddleware<BuildVersionMiddleware>();
        app.UseMiddleware<ResponseHeadersMiddleware>();

        app.UseErrorHandler();
        app.UseHttpsRedirection();

        // Ahead of the branch below: the proxy's word is asked of every request, static files too.
        if (resolves)
        {
            app.UseMiddleware<ProxySecretMiddleware>();
        }

        // The framework's own files and the libraries' static content hold nothing of a tenant, so
        // they skip the whole tenant-and-credential run: a cold Wasm load asks for hundreds, and
        // authentication has no tenant to check a ticket against where tenancy did not run.
        Func<HttpContext, bool> tenanted = context => !resolves || !StaticAssetPaths.Is(context.Request.Path);

        app.UseWhen(tenanted, branch =>
        {
            // Before authentication, and before anything a tenant's own rows could answer: an
            // install that does not exist must not reach a cookie, a session or an endpoint. Only
            // where a tenant is resolved at all — under None the header is never read, so the
            // pipeline is the one that shipped before the seam existed.
            if (resolves)
            {
                branch.UseMiddleware<TenancyMiddleware>();

                // Immediately behind it, because a tenant the install has suspended is as unreachable
                // as one that does not exist: no cookie, no session, no throttle counter and no
                // endpoint. Only where a tenant is resolved at all — an install with one customer
                // has nobody to suspend.
                branch.UseMiddleware<TenantStateMiddleware>();
            }

            branch.UseAuthentication();
        });

        // The branch is a builder of its own, so the mark UseAuthentication leaves never reaches
        // the app, and WebApplication would add authentication again at the head of the
        // pipeline, ahead of every refusal above and onto the asset paths.
        ((IApplicationBuilder)app).Properties["__AuthenticationMiddlewareSet"] = true;

        // Right behind authentication, because the refusal turns on which scheme authenticated
        // the request, and ahead of everything that could act on it: a body-less command is
        // whole by the time it reaches its endpoint.
        app.UseMiddleware<CrossSiteGateMiddleware>();

        app.UseAuthorization();

        // After authentication, because a claim only exists once the ticket has been read, and
        // before every endpoint, so a credential issued for another tenant is refused ahead of
        // the page, the handler and the circuit alike. Under None it is not installed at all —
        // and where the wall is the tenant column it matters most, because there the connection
        // is not a wall at all.
        // The branch's own predicate: where tenancy did not run there is no tenant to compare.
        if (resolves)
        {
            app.UseWhen(tenanted, branch => branch.UseMiddleware<TenantClaimMiddleware>());
        }

        // Beside the wall above and installed under every mode, because an install with one
        // customer has sessions to void like any other — and ahead of the credential wall, which
        // re-mints a ticket whose party moved and would stamp the generation this step is here to
        // refuse. It costs no query and no session where the install never raised the number, so
        // it stands in front of the throttle as the tenant wall does.
        app.UseMiddleware<TicketEpochMiddleware>();

        // In front of the gate, because volume is not a permission question: a door open to
        // the whole internet is refused for asking too often before anybody spends a policy
        // evaluation on it. Like the gate, it reads the message off the matched route, so it
        // needs routing to have run and nothing else.
        app.UseMiddleware<ThrottleMiddleware>();

        // Beside the throttle and for the same reason, a tenant's whole volume rather than one
        // caller's on one door: refused before the credential wall buys its query.
        app.UseMiddleware<RequestBudgetMiddleware>();

        // Behind the throttle, because asking the database whether a ticket still names anybody
        // costs a query and a flood must be refused before it buys one; ahead of the gate and of
        // every endpoint, because a credential naming a party that is gone must be refused
        // before a handler writes that dead id into a row — and because the gate, the page and
        // the circuit all read the session this step may have re-issued. Installed in every
        // host: a composition that registered no identity keeps the permissive floor and this
        // passes through.
        app.UseMiddleware<CredentialMiddleware>();

        // After authentication, so the session is the one the pipeline's own gate will read,
        // and ahead of MapEndpoints, so it answers before a parameter is bound.
        app.UseMiddleware<EndpointGateMiddleware>();

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }
        else
        {
            app.UseHsts();
        }

        app.MapEndpoints();

        // Mapped here and not by the app, so every host that publishes also has the door its
        // clients listen on — behind the same tenant wall and authentication as every endpoint.
        app.MapPush();
    }

    static void Trust(ForwardedHeadersOptions options, string[] trusted)
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();

        if (trusted.Length == 0)
        {
            options.ForwardedHeaders = ForwardedHeaders.None;

            return;
        }

        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

        foreach (var entry in trusted)
        {
            if (entry.Contains('/'))
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(entry));
            }
            else
            {
                options.KnownProxies.Add(IPAddress.Parse(entry));
            }
        }
    }

    // The variable reaches configuration twice: whole, from the unprefixed environment, and
    // stripped of its prefix, which is the key the framework's own filter reads. Both are read as
    // the framework reads it, so the two can never disagree about whether it is on.
    static bool Forwards(IConfiguration configuration)
    {
        return FrameworkForwards(configuration) || IsTrue(configuration["ASPNETCORE_FORWARDEDHEADERS_ENABLED"]);
    }

    static bool FrameworkForwards(IConfiguration configuration)
    {
        return IsTrue(configuration["ForwardedHeaders_Enabled"]);
    }

    static bool IsTrue(string? value)
    {
        return string.Equals("true", value, StringComparison.OrdinalIgnoreCase);
    }
}
