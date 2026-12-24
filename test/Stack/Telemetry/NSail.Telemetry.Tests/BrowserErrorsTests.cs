// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using NSail.Problems;
using NSail.Telemetry.Browser;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace NSail.Telemetry.Tests;

// What a browser reports re-enters the server's own log pipeline, so it leaves through the same
// scrubber as every other line: the type and the frames the client named, the source and the
// session, and no free text. The page and the session ride the message's span.
public sealed class BrowserErrorsTests
{
    const string Frames = "   at Sample.Pages.Contacts.Render() in https://app.test/_framework/Sample.dll?v=secret-token:1:2\n   at Microsoft.AspNetCore.Components.ComponentBase.RunInitAndSetParametersAsync()";

    [Fact]
    public async Task A_reported_error_leaves_as_a_log_record_with_the_clients_type_and_frames()
    {
        var records = new Recorder();
        var session = Guid.NewGuid();

        using var app = Harness.Host(credentialed: true, logging: logging => logging.AddProcessor(records));

        await Report(app, new ReportBrowserErrors
        {
            Session = session,
            Page = "https://app.test/contacts",
            Errors =
            [
                new BrowserErrorModel
                {
                    Source = BrowserErrorSource.Boundary,
                    Category = "NSail.ErrorBoundary",
                    Type = "System.NullReferenceException",
                    Stack = Frames,
                },
            ],
        });

        var record = Assert.Single(records.Seen, seen => seen.Category == "Browser.NSail.ErrorBoundary");

        Assert.Equal("System.NullReferenceException", record.Tag("exception.type"));
        Assert.Equal(BrowserErrorSource.Boundary, record.Tag("Source"));
        Assert.Equal(session, record.Tag("Session"));

        var stack = Assert.IsType<string>(record.Tag("exception.stacktrace"));

        Assert.Contains("Sample.Pages.Contacts.Render()", stack, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", stack, StringComparison.Ordinal);
    }

    const string Evaluated = "    at eval (eval at evaluate (:370:30), <anonymous>:4:50)\n    at UtilityScript.evaluate (<anonymous>:372:16)";

    const string Wrapped = "    at ServiceWorkerContainer.<anonymous> (<anonymous>:573:453)\n    at ServiceWorkerContainer.register (<anonymous>:364:195)\n    at https://app.test/iam/sign-in:65:45";

    [Theory]
    [InlineData(BrowserErrorSource.Window, Evaluated)]
    [InlineData(BrowserErrorSource.Promise, Evaluated)]
    [InlineData(BrowserErrorSource.Window, Wrapped)]
    [InlineData(BrowserErrorSource.Promise, Wrapped)]
    public async Task A_page_error_whose_first_frame_names_no_script_url_leaves_no_record(BrowserErrorSource source, string stack)
    {
        var records = new Recorder();

        using var app = Harness.Host(credentialed: true, logging: logging => logging.AddProcessor(records));

        await Report(app, new ReportBrowserErrors
        {
            Session = Guid.NewGuid(),
            Errors =
            [
                new BrowserErrorModel
                {
                    Source = source,
                    Category = "Script",
                    Type = "RangeError",
                    Stack = stack,
                },
            ],
        });

        Assert.DoesNotContain(records.Seen, seen => seen.Category == "Browser.Script");
    }

    [Theory]
    [InlineData(BrowserErrorSource.Window, "    at load (https://app.test/_content/x.js:1:2)")]
    [InlineData(BrowserErrorSource.Window, "    at https://app.test/iam/sign-in:65:45")]
    [InlineData(BrowserErrorSource.Window, "    at eval (eval at start (https://app.test/_framework/blazor.web.js:1:2), <anonymous>:1:5)")]
    [InlineData(BrowserErrorSource.Promise, "load@https://cdn.vendor.test/lib.js:3:4")]
    [InlineData(BrowserErrorSource.Promise, "")]
    public async Task A_page_error_of_a_loaded_script_or_with_no_frames_is_still_logged(BrowserErrorSource source, string stack)
    {
        var records = new Recorder();

        using var app = Harness.Host(credentialed: true, logging: logging => logging.AddProcessor(records));

        await Report(app, new ReportBrowserErrors
        {
            Session = Guid.NewGuid(),
            Errors = [new BrowserErrorModel { Source = source, Category = "Script", Type = "TypeError", Stack = stack }],
        });

        var record = Assert.Single(records.Seen, seen => seen.Category == "Browser.Script");

        Assert.Equal("TypeError", record.Tag("exception.type"));
    }

    [Fact]
    public async Task The_message_span_carries_the_page_as_a_route_shape_and_the_session()
    {
        using var spans = new SpanRecorder();
        var session = Guid.NewGuid();

        using var app = Harness.Host(credentialed: false);

        await Report(app, new ReportBrowserErrors
        {
            Session = session,
            Page = $"https://app.test/patients/{Guid.NewGuid()}/edit?name=Juan%20Perez#top",
            Errors = [new BrowserErrorModel { Source = BrowserErrorSource.Window, Type = "TypeError" }],
        });

        var span = Assert.Single(spans.Stopped);

        Assert.Equal("/patients/{id}/edit", span.GetTagItem(ReportBrowserErrorsHandler.PageTag));
        Assert.Equal(session.ToString(), span.GetTagItem(ReportBrowserErrorsHandler.SessionTag));
    }

    [Fact]
    public async Task A_session_past_its_minute_is_refused_as_too_many_requests()
    {
        using var app = Harness.Host(credentialed: false);

        var batch = Enumerable.Range(0, 20).Select(_ => new BrowserErrorModel { Type = "Error" }).ToList();
        var session = Guid.NewGuid();

        for (var sent = 0; sent < BrowserErrorBudget.PerMinute; sent += batch.Count)
        {
            await Report(app, new ReportBrowserErrors { Session = session, Errors = batch });
        }

        var refusal = await Assert.ThrowsAsync<BusinessException>(() => Report(
            app,
            new ReportBrowserErrors { Session = session, Errors = [new BrowserErrorModel { Type = "Error" }] }));

        Assert.Equal(429, refusal.Status);

        await Report(app, new ReportBrowserErrors { Session = Guid.NewGuid(), Errors = [new BrowserErrorModel { Type = "Error" }] });
    }

    [Fact]
    public void The_categories_a_browser_may_mint_are_capped()
    {
        var budget = new BrowserErrorBudget(TimeProvider.System);

        for (var i = 0; i < 256; i++)
        {
            Assert.Equal("C" + i, budget.Category("C" + i));
        }

        Assert.Equal("C0", budget.Category("C0"));
        Assert.Equal(BrowserErrorBudget.OtherCategory, budget.Category("Fresh"));
    }

    [Theory]
    [InlineData("https://app.test/contacts/1f0e9c1e-6f56-4f3a-8d41-7b0a9d3b1a11", "/contacts/{id}")]
    [InlineData("/contacts/42/addresses?x=1", "/contacts/{id}/addresses")]
    [InlineData("https://app.test/patients/Juan.Perez@mail.test", "/patients/{id}")]
    [InlineData("https://app.test/", "/")]
    [InlineData("", "/")]
    public void A_page_keeps_the_words_of_its_route_and_not_the_values(string page, string shape)
    {
        Assert.Equal(shape, BrowserPage.Shape(page));
    }

    static async Task Report(Microsoft.AspNetCore.Builder.WebApplication app, ReportBrowserErrors message)
    {
        await using var scope = app.Services.CreateAsyncScope();

        await Harness.Mediator(scope.ServiceProvider).Send(message);
    }

    sealed record Seen(string? Category, IReadOnlyList<KeyValuePair<string, object?>> Attributes)
    {
        public object? Tag(string key)
        {
            return Attributes.FirstOrDefault(attribute => attribute.Key == key).Value;
        }
    }

    sealed class Recorder : BaseProcessor<LogRecord>
    {
        public List<Seen> Seen { get; } = [];

        public override void OnEnd(LogRecord data)
        {
            ArgumentNullException.ThrowIfNull(data);

            Seen.Add(new Seen(data.CategoryName, (data.Attributes ?? []).ToList()));
        }
    }
}
