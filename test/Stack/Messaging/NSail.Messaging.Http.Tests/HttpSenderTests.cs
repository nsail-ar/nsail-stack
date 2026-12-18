// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using NSail.Messaging.Http;
using NSail.Messaging.Runtime.Context;

namespace NSail.Messaging.Http.Tests;

public class HttpSenderTests
{
    sealed class Ping : IMessage;

    sealed class PingSender : HttpSender<Ping>
    {
        public PingSender(IHttpClientFactory httpClientFactory, MessageContextAccessor deliveries)
            : base(httpClientFactory, deliveries)
        {
        }

        public Task Handle(HttpResponseMessage response)
        {
            return HandleError(response, CancellationToken.None);
        }

        protected override string Name => "Directory";

        protected override HttpRequestMessage BuildMessage(Ping message)
        {
            return CreateBuilder()
                .Method(HttpMethod.Get)
                .Path("api/directory/ping")
                .Build();
        }
    }

    sealed class Lookup : IMessage<string>;

    sealed class LookupSender : HttpSender<Lookup, string>
    {
        public LookupSender(IHttpClientFactory httpClientFactory, MessageContextAccessor deliveries)
            : base(httpClientFactory, deliveries)
        {
        }

        protected override string Name => "Directory";

        protected override HttpRequestMessage BuildMessage(Lookup message)
        {
            return CreateBuilder()
                .Method(HttpMethod.Get)
                .Path("api/directory/lookup")
                .Build();
        }
    }

    // What the browser's fetch does when nothing answers: the request fails before any response,
    // and a cancelled token is honoured first.
    sealed class NoResponseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            throw new HttpRequestException("TypeError: Failed to fetch");
        }
    }

    static IHttpClientFactory CreateFactory()
    {
        return new ServiceCollection()
            .AddHttpClient()
            .BuildServiceProvider()
            .GetRequiredService<IHttpClientFactory>();
    }

    static IHttpClientFactory CreateUnansweredFactory()
    {
        var services = new ServiceCollection();

        services
            .AddHttpClient("Directory", client => client.BaseAddress = new Uri("https://directory.test/"))
            .ConfigurePrimaryHttpMessageHandler(() => new NoResponseHandler());

        return services
            .BuildServiceProvider()
            .GetRequiredService<IHttpClientFactory>();
    }

    static void AssertNoResponse(BusinessException exception)
    {
        Assert.Equal("RequestFailed", exception.Code);
        Assert.Equal("Unable to contact the server", exception.Title);
        Assert.Null(exception.Status);
        Assert.Equal("NoResponse", Assert.Single(exception.Issues).Code);
        Assert.True(exception.ToProblem().IsRetryable());
    }

    [Fact]
    public async Task A_send_no_response_answered_fails_as_request_failed()
    {
        var sender = new PingSender(CreateUnansweredFactory(), new MessageContextAccessor());

        AssertNoResponse(await Assert.ThrowsAsync<BusinessException>(() => sender.Send(new Ping())));
    }

    [Fact]
    public async Task A_send_with_a_result_no_response_answered_fails_as_request_failed()
    {
        var sender = new LookupSender(CreateUnansweredFactory(), new MessageContextAccessor());

        AssertNoResponse(await Assert.ThrowsAsync<BusinessException>(() => sender.Send(new Lookup())));
    }

    [Fact]
    public async Task A_send_cancelled_by_its_caller_stays_a_cancellation()
    {
        var sender = new LookupSender(CreateUnansweredFactory(), new MessageContextAccessor());
        using var cancellation = new CancellationTokenSource();

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.Send(new Lookup(), cancellation.Token));
    }

    [Fact]
    public async Task Send_names_the_client_when_it_has_no_base_address()
    {
        var sender = new PingSender(CreateFactory(), new MessageContextAccessor());

        var exception = await Assert.ThrowsAsync<BusinessException>(() =>
            sender.Send(new Ping()));

        Assert.Equal("ClientNotConfigured", exception.Code);
        Assert.Contains("Directory", exception.Issues[0].Message);
        Assert.Contains("Ping", exception.Issues[0].Message);
    }

    // A gateway's HTML page carries no Problem: the failure keeps the gateway's 5xx, so it is
    // read as an outage and not as the user's refusal.
    [Theory]
    [InlineData(502)]
    [InlineData(504)]
    public async Task A_gateway_page_on_a_5xx_keeps_its_status(int status)
    {
        var sender = new PingSender(CreateFactory(), new MessageContextAccessor());

        using var response = new HttpResponseMessage((System.Net.HttpStatusCode)status)
        {
            Content = new StringContent("<html>Bad gateway</html>"),
        };

        var exception = await Assert.ThrowsAsync<BusinessException>(() => sender.Handle(response));

        Assert.Equal(status, exception.Status);
    }
}
