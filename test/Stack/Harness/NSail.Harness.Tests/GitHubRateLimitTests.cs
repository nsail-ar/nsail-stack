// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// A limited or failing GitHub is waited out or thrown, never read as an empty answer.
public class GitHubRateLimitTests
{
    sealed class Script(params Func<HttpRequestMessage, HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        int _next;

        public List<string> Sent { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return Task.FromResult(answers[Math.Min(_next++, answers.Length - 1)](request));
        }
    }

    static HttpResponseMessage Ok(string body = "{}")
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    static HttpResponseMessage Limited(HttpStatusCode status, int retryAfter)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent("{}") };
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfter));
        return response;
    }

    static (GitHubClient Client, List<TimeSpan> Waits) Client(Script script, GitHubToken? token = null)
    {
        var waits = new List<TimeSpan>();
        var client = new GitHubClient(new HttpClient(script) { BaseAddress = new Uri("https://api.github.com/") }, token)
        {
            Delay = (span, _) => { waits.Add(span); return Task.CompletedTask; },
        };
        return (client, waits);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task ALimitedReadWaitsRetryAfterAndRetries(HttpStatusCode status)
    {
        var script = new Script(_ => Limited(status, 7), _ => Ok("""{"a":1}"""));
        var (client, waits) = Client(script);

        var answer = await client.Get("x");

        Assert.Equal(1, answer.GetProperty("a").GetInt32());
        Assert.Equal([TimeSpan.FromSeconds(7)], waits);
    }

    [Fact]
    public async Task AWriteIsSentAgainWithItsBodyAfterALimit()
    {
        var bodies = new List<string>();
        var script = new Script(r => { bodies.Add(r.Content!.ReadAsStringAsync().Result); return Limited(HttpStatusCode.TooManyRequests, 1); },
            r => { bodies.Add(r.Content!.ReadAsStringAsync().Result); return Ok(); });
        var (client, _) = Client(script);

        await client.Send(HttpMethod.Post, "x", new { a = 1 });

        Assert.Equal(2, bodies.Count);
        Assert.Equal(bodies[0], bodies[1]);
    }

    [Fact]
    public async Task APersistentLimitThrowsWithItsWait()
    {
        var script = new Script(_ => Limited(HttpStatusCode.TooManyRequests, 5));
        var (client, _) = Client(script);

        var e = await Assert.ThrowsAsync<GitHubException>(() => client.Get("x"));

        Assert.Equal(TimeSpan.FromSeconds(5), e.RetryAfter);
        Assert.Equal(2, script.Sent.Count);
    }

    [Fact]
    public async Task AWaitPastTheBoundIsNotSlept()
    {
        var script = new Script(_ => Limited(HttpStatusCode.TooManyRequests, 3600));
        var (client, waits) = Client(script);

        var e = await Assert.ThrowsAsync<GitHubException>(() => client.Get("x"));

        Assert.Empty(waits);
        Assert.Equal(TimeSpan.FromHours(1), e.RetryAfter);
        Assert.Single(script.Sent);
    }

    [Fact]
    public async Task AnExhaustedQuotaWaitsForItsReset()
    {
        var reset = DateTimeOffset.UtcNow.AddSeconds(20).ToUnixTimeSeconds();
        var script = new Script(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{}") };
            r.Headers.Add("x-ratelimit-remaining", "0");
            r.Headers.Add("x-ratelimit-reset", reset.ToString());
            return r;
        }, _ => Ok());
        var (client, waits) = Client(script);

        await client.Get("x");

        Assert.Single(waits);
        Assert.InRange(waits[0].TotalSeconds, 5, 21);
    }

    [Fact]
    public async Task AFiveHundredReadIsRetriedAndAWriteIsNot()
    {
        var get = new Script(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("") }, _ => Ok());
        await Client(get).Client.Get("x");
        Assert.Equal(2, get.Sent.Count);

        var post = new Script(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("") }, _ => Ok());
        await Assert.ThrowsAsync<GitHubException>(() => Client(post).Client.Send(HttpMethod.Post, "x", new { }));
        Assert.Single(post.Sent);
    }

    // An answer whose connection drops after its first bytes, as a chunked body cut mid-stream is.
    sealed class CutStream() : MemoryStream(Encoding.UTF8.GetBytes("""{"a":"""))
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            return read > 0 ? read : throw new IOException("The response ended prematurely.");
        }
    }

    static HttpResponseMessage Cut()
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CutStream()) };
    }

    [Fact]
    public async Task AReadWhoseAnswerIsCutMidBodyIsSentAgainAndReturnsTheNextAnswer()
    {
        var get = new Script(_ => Cut(), _ => Ok("""{"a":1}"""));
        Assert.Equal(1, (await Client(get).Client.Get("x")).GetProperty("a").GetInt32());
        Assert.Equal(2, get.Sent.Count);

        var query = new Script(_ => Cut(), _ => Cut(), _ => Ok("""{"data":{"a":1}}"""));
        Assert.Equal(1, (await Client(query).Client.GraphQl("query{a}")).GetProperty("a").GetInt32());
        Assert.Equal(3, query.Sent.Count);
    }

    [Fact]
    public async Task AWriteWhoseAnswerIsCutIsSentOnceAndThrowsTheProvidersFailureWithItsCall()
    {
        var post = new Script(_ => Cut(), _ => Ok());
        var e = await Assert.ThrowsAsync<ProviderTransportException>(() => Client(post).Client.Send(HttpMethod.Post, "repos/acme/app/statuses/abc", new { }));
        Assert.StartsWith("connection lost POST /repos/acme/app/statuses/abc: ", e.Message, StringComparison.Ordinal);
        Assert.Null(e.Status);
        Assert.IsType<HttpRequestException>(e.InnerException);
        Assert.Single(post.Sent);

        var mutation = new Script(_ => Cut(), _ => Ok("""{"data":{}}"""));
        await Assert.ThrowsAsync<ProviderTransportException>(() => Client(mutation).Client.GraphQl("mutation{a}"));
        Assert.Single(mutation.Sent);

        var upload = new Script(_ => Cut(), _ => Ok());
        await Assert.ThrowsAsync<ProviderTransportException>(() => Client(upload).Client.Upload("https://uploads.github.com/repos/acme/app/assets", new MemoryStream([1]), "image/png"));
        Assert.Single(upload.Sent);
    }

    [Fact]
    public async Task AReadCutOnEveryAttemptThrowsTheProvidersFailureWithItsCall()
    {
        var get = new Script(_ => Cut());
        var e = await Assert.ThrowsAsync<ProviderTransportException>(() => Client(get).Client.Get("repos/acme/app/pulls"));
        Assert.StartsWith("connection lost GET /repos/acme/app/pulls: ", e.Message, StringComparison.Ordinal);
        Assert.Null(e.Status);
        Assert.Equal(3, get.Sent.Count);

        var query = new Script(_ => Cut());
        await Assert.ThrowsAsync<ProviderTransportException>(() => Client(query).Client.GraphQl("query{a}"));
        Assert.Equal(3, query.Sent.Count);
    }

    [Fact]
    public async Task AFiveHundredGraphQlQueryIsRetriedAndAMutationIsNot()
    {
        static HttpResponseMessage Bad()
        {
            return new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("") };
        }
        var query = new Script(_ => Bad(), _ => Ok("""{"data":{"a":1}}"""));
        await Client(query).Client.GraphQl("query{a}");
        Assert.Equal(2, query.Sent.Count);

        var mutation = new Script(_ => Bad(), _ => Ok("""{"data":{}}"""));
        await Assert.ThrowsAsync<GitHubException>(() => Client(mutation).Client.GraphQl("mutation{a}"));
        Assert.Single(mutation.Sent);

        var malformed = new Script(_ => Ok(""), _ => Ok("""{"data":{}}"""));
        await Assert.ThrowsAsync<GitHubException>(() => Client(malformed).Client.GraphQl("mutation{a}"));
        Assert.Single(malformed.Sent);
    }

    // What GitHub answered on dev1 to a merged-PR read, with the token the reads before and after it used.
    static HttpResponseMessage BadCredentials()
    {
        return new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(RecordedAnswers.BadCredentials, Encoding.UTF8, "application/json"),
        };
    }

    public static TheoryData<string> Calls => ["GET", "DELETE", "query", "mutation", "upload"];

    static Task Call(GitHubClient client, string call)
    {
        return call switch
        {
            "GET" => client.Get("x"),
            "DELETE" => client.Send(HttpMethod.Delete, "x"),
            "query" => client.GraphQl("query{a}"),
            "upload" => client.Upload("https://uploads.github.com/repos/acme/app/assets", new MemoryStream([1, 2, 3]), "image/png"),
            _ => client.GraphQl("mutation{a}"),
        };
    }

    [Fact]
    public async Task AnUploadRefusedOnceIsSentAgainWithItsWholeFile()
    {
        var files = new List<(byte[] Bytes, string? Type)>();
        HttpResponseMessage Took(HttpRequestMessage request, HttpResponseMessage answer)
        {
            files.Add((request.Content!.ReadAsByteArrayAsync().Result, request.Content.Headers.ContentType?.MediaType));
            return answer;
        }
        var script = new Script(r => Took(r, BadCredentials()), r => Took(r, Ok("""{"url":"https://example.com/shot.png"}""")));
        var (client, _) = Client(script);

        var answer = await client.Upload("https://uploads.github.com/repos/acme/app/assets", new MemoryStream([1, 2, 3]), "image/png");

        Assert.Equal("https://example.com/shot.png", answer.GetProperty("url").GetString());
        Assert.Equal(2, files.Count);
        Assert.All(files, file =>
        {
            Assert.Equal(new byte[] { 1, 2, 3 }, file.Bytes);
            Assert.Equal("image/png", file.Type);
        });
    }

    [Fact]
    public async Task AnUploadLimitedOnceWaitsAndIsSentAgain()
    {
        var script = new Script(_ => Limited(HttpStatusCode.TooManyRequests, 7), _ => Ok());
        var (client, waits) = Client(script);

        await client.Upload("https://uploads.github.com/repos/acme/app/assets", new MemoryStream([1, 2, 3]), "image/png");

        Assert.Equal([TimeSpan.FromSeconds(7)], waits);
        Assert.Equal(2, script.Sent.Count);
    }

    // An upload that takes longer than a call may is answered: its client's timeout is its own.
    [Fact]
    public async Task AnUploadGoesThroughItsOwnClientAndOutlastsACallsTimeout()
    {
        var calls = new Silent();
        using var uploads = new HttpClient(new Late(TimeSpan.FromMilliseconds(300))) { Timeout = GitHubClient.UploadTimeout };
        var client = new GitHubClient(new HttpClient(calls) { BaseAddress = new Uri("https://api.github.com/"), Timeout = TimeSpan.FromMilliseconds(50) }) { Uploads = uploads };

        await client.Upload("https://uploads.github.com/repos/acme/app/assets", new MemoryStream([1, 2, 3]), "image/png");

        Assert.Equal(0, calls.Sent);
        Assert.True(GitHubClient.UploadTimeout > TimeSpan.FromSeconds(60));
    }

    sealed class Late(TimeSpan after) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(after, ct);
            return Ok();
        }
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task ARefusedCredentialIsSentOnceMoreAfterAShortWait(string call)
    {
        var script = new Script(_ => BadCredentials(), _ => Ok("""{"data":{"a":1}}"""));
        var (client, waits) = Client(script);

        await Call(client, call);

        Assert.Equal(2, script.Sent.Count);
        Assert.InRange(Assert.Single(waits).TotalSeconds, 0.1, 5);
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task ACredentialRefusedTwiceThrowsOnceNamingWhereTheTokenCameFrom(string call)
    {
        var script = new Script(_ => BadCredentials());
        var (client, _) = Client(script, new GitHubToken("github_pat_secret", "GH_TOKEN"));

        var e = await Assert.ThrowsAsync<GitHubException>(() => Call(client, call));

        Assert.Equal(HttpStatusCode.Unauthorized, e.HttpStatus);
        Assert.Null(e.RetryAfter);
        Assert.Equal(2, script.Sent.Count);
        Assert.Contains("Bad credentials", e.Message, StringComparison.Ordinal);
        Assert.EndsWith("the harness's GitHub token (GH_TOKEN) was refused twice", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("github_pat_secret", e.Message, StringComparison.Ordinal);
    }

    // The token file read by a client whose token came from it, and what each send carried.
    static (GitHubClient Client, List<string?> Sent) Rotating(string file, Script script, Action? rotate = null)
    {
        var options = new GitHubOptions { TokenFile = file };
        var token = options.ResolveToken();
        var sent = new List<string?>();
        var http = new HttpClient(new Seen(script, sent));
        GitHubClient.Configure(http, token.Value);
        return (new GitHubClient(http, token)
        {
            Delay = (_, _) => { rotate?.Invoke(); return Task.CompletedTask; },
            Reread = () => options.ReadAgain(token),
        }, sent);
    }

    sealed class Seen(HttpMessageHandler inner, List<string?> sent) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            sent.Add(request.Headers.Authorization?.ToString());
            return base.SendAsync(request, ct);
        }
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task ARefusedCredentialIsSentAgainWithTheTokenItsFileHoldsNow(string call)
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "old\n");
            var script = new Script(_ => BadCredentials(), _ => Ok("""{"data":{"a":1}}"""));
            var (client, sent) = Rotating(file, script, () => File.WriteAllText(file, "new\n"));

            await Call(client, call);
            await client.Get("after");

            Assert.Equal(["Bearer old", "Bearer new", "Bearer new"], sent);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // The file still holding the same token, holding none, or gone: the one resend carries the token it had.
    [Theory]
    [InlineData("old")]
    [InlineData(" ")]
    [InlineData(null)]
    public async Task ACredentialItsFileDoesNotReplaceIsRefusedTwiceAndThrows(string? holds)
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "old");
            var (client, sent) = Rotating(file, new Script(_ => BadCredentials()), () =>
            {
                if (holds is null) File.Delete(file);
                else File.WriteAllText(file, holds);
            });

            var e = await Assert.ThrowsAsync<GitHubException>(() => client.Get("x"));

            Assert.Equal(["Bearer old", "Bearer old"], sent);
            Assert.EndsWith($"(GitHub:TokenFile {file}) was refused twice", e.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task ASettingThatCannotBeReadLeavesTheRefusalToGitHub()
    {
        var script = new Script(_ => BadCredentials());
        var client = new GitHubClient(new HttpClient(script) { BaseAddress = new Uri("https://api.github.com/") }, new GitHubToken("old", "GH_TOKEN"))
        {
            Delay = (_, _) => Task.CompletedTask,
            Reread = () => throw new IOException("being replaced"),
        };

        await Assert.ThrowsAsync<GitHubException>(() => client.Get("x"));

        Assert.Equal(2, script.Sent.Count);
    }

    [Fact]
    public async Task ARecordedLimitIsWaitedWithinTheBoundAndThrownWithItsWaitPastIt()
    {
        static HttpResponseMessage Refused(int retryAfter)
        {
            var response = Limited(HttpStatusCode.Forbidden, retryAfter);
            response.Content = new StringContent(RecordedAnswers.SecondaryLimit);
            return response;
        }
        var near = new Script(_ => Refused(7), _ => Ok());
        var (client, waits) = Client(near);
        await client.Get("x");
        Assert.Equal([TimeSpan.FromSeconds(7)], waits);
        Assert.Equal(2, near.Sent.Count);

        var far = new Script(_ => Refused(3600), _ => Ok());
        (client, waits) = Client(far);
        var e = await Assert.ThrowsAsync<GitHubException>(() => client.Get("x"));
        Assert.Equal(TimeSpan.FromHours(1), e.RetryAfter);
        Assert.Empty(waits);
        Assert.Single(far.Sent);
    }

    [Theory]
    [InlineData(RecordedAnswers.GraphQlUndefinedField, "GraphQL: Field 'updateRefs' doesn't exist on type 'Mutation'", 1)]
    [InlineData(RecordedAnswers.GraphQlLimited, "GraphQL: API rate limit exceeded for user ID 1.", 1)]
    [InlineData(RecordedAnswers.GraphQlCutOnTime, "GraphQL: Something went wrong while executing your query.", 3)]
    public async Task ARecorded200WithErrorsThrowsGitHubsMessageAndIsNeverData(string answer, string message, int sent)
    {
        var script = new Script(_ => Ok(answer));

        var e = await Assert.ThrowsAsync<GitHubException>(() => Client(script).Client.GraphQl("query{a}"));

        Assert.StartsWith(message, e.Message, StringComparison.Ordinal);
        Assert.Equal(sent, script.Sent.Count);
    }

    [Fact]
    public void ATokenNamesItsSourceAndNeverItsValue()
    {
        var token = new GitHubToken("github_pat_secret", "GitHub:TokenFile /etc/harness/token");

        Assert.Equal("GitHub:TokenFile /etc/harness/token", token.ToString());
    }

    [Fact]
    public async Task ATokenIsReadFromTheFirstSettingThatHoldsOne()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, " from-file\n");

            Assert.Equal(new GitHubToken("inline", "GitHub:Token"), new GitHubOptions { Token = "inline", TokenFile = file }.ResolveToken());
            Assert.Equal(new GitHubToken("from-file", $"GitHub:TokenFile {file}"), new GitHubOptions { TokenFile = file }.ResolveToken());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.UnprocessableContent)]
    public async Task AnyOtherRefusalIsSentOnce(HttpStatusCode status)
    {
        var get = new Script(_ => new HttpResponseMessage(status) { Content = new StringContent("{}") }, _ => Ok());
        var e = await Assert.ThrowsAsync<GitHubException>(() => Client(get).Client.Get("x"));
        Assert.Equal(status, e.HttpStatus);
        Assert.Single(get.Sent);
        Assert.DoesNotContain("refused", e.Message, StringComparison.Ordinal);

        var delete = new Script(_ => new HttpResponseMessage(status) { Content = new StringContent("{}") }, _ => Ok());
        await Assert.ThrowsAsync<GitHubException>(() => Client(delete).Client.Send(HttpMethod.Delete, "x"));
        Assert.Single(delete.Sent);
    }

    [Fact]
    public async Task AFiveHundredReadIsStillSentThreeTimes()
    {
        var get = new Script(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("") });
        await Assert.ThrowsAsync<GitHubException>(() => Client(get).Client.Get("x"));
        Assert.Equal(3, get.Sent.Count);
    }

    [Fact]
    public async Task AMalformedGraphQlAnswerIsSentAgainAsAFiveHundredIs()
    {
        var script = new Script(_ => Ok(""), _ => Ok("""{"data":{"a":1}}"""));

        var data = await Client(script).Client.GraphQl("query{a}");

        Assert.Equal(1, data.GetProperty("a").GetInt32());
        Assert.Equal(2, script.Sent.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>unicorn</html>")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{"errors":"boom"}""")]
    [InlineData("""{"errors":[1]}""")]
    [InlineData("""{"errors":[{"type":"X"}]}""")]
    public async Task AGraphQlAnswerMalformedOnEveryAttemptThrowsWithItsStatus(string body)
    {
        var script = new Script(_ => new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent(body) });

        var e = await Assert.ThrowsAsync<GitHubException>(() => Client(script).Client.GraphQl("query{a}"));

        Assert.Equal((int)HttpStatusCode.Accepted, e.Status);
        Assert.Equal(3, script.Sent.Count);
    }

    [Fact]
    public async Task AGraphQlErrorsAnswerIsThrownWithoutASecondSend()
    {
        var script = new Script(_ => Ok("""{"errors":[{"message":"nope"}]}"""), _ => Ok("""{"data":{}}"""));

        var e = await Assert.ThrowsAsync<GitHubException>(() => Client(script).Client.GraphQl("query{a}"));

        Assert.Equal("GraphQL: nope", e.Message);
        Assert.Single(script.Sent);
    }

    // A query GitHub cut on time is its 502 in a 200, sent again as one; a mutation's cut may have acted.
    [Fact]
    public async Task AGraphQlQueryCutOnTimeIsSentAgainAndAMutationIsNot()
    {
        const string cut = """{"data":null,"errors":[{"message":"We couldn't respond to your request in time. Sorry about that. Please try resubmitting your request and contact us if the problem persists."}]}""";
        var query = new Script(_ => Ok(cut), _ => Ok("""{"data":{"a":1}}"""));
        var mutation = new Script(_ => Ok(cut), _ => Ok("""{"data":{"a":1}}"""));

        Assert.Equal(1, (await Client(query).Client.GraphQl("query{a}")).GetProperty("a").GetInt32());
        await Assert.ThrowsAsync<GitHubException>(() => Client(mutation).Client.GraphQl("mutation{a}"));

        Assert.Equal(2, query.Sent.Count);
        Assert.Single(mutation.Sent);
    }

    static HttpResponseMessage Errors(string type, params (string Name, string Value)[] headers)
    {
        var response = Ok($$"""{"data":null,"errors":[{"type":"{{type}}","message":"GitHub's words."}]}""");
        foreach (var (name, value) in headers) response.Headers.Add(name, value);
        return response;
    }

    // GitHub's limit in a 200 is thrown with a wait, its reset's when no calls are left, else none
    // named; its own failure as a failure of the provider; any other errors answer as neither. None is sent again.
    [Fact]
    public async Task AGraphQlLimitOrFailureInA200IsThrownWithWhatTheLoopReads()
    {
        var reset = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        async Task<(GitHubException E, int Sent)> Thrown(HttpResponseMessage answer)
        {
            var script = new Script(_ => answer, _ => Ok("""{"data":{}}"""));
            var e = await Assert.ThrowsAsync<GitHubException>(() => Client(script).Client.GraphQl("query{a}"));
            return (e, script.Sent.Count);
        }

        var limited = await Thrown(Errors("RATE_LIMITED"));
        Assert.Equal(TimeSpan.Zero, limited.E.RetryAfter);
        Assert.False(limited.E.Unavailable);
        Assert.Equal(1, limited.Sent);

        var exhausted = await Thrown(Errors("RATE_LIMITED", ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", reset)));
        Assert.InRange(exhausted.E.RetryAfter!.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
        Assert.Equal(1, exhausted.Sent);

        foreach (var type in new[] { "INTERNAL", "SERVICE_UNAVAILABLE", "TIMEOUT" })
        {
            var failed = await Thrown(Errors(type));
            Assert.True(failed.E.Unavailable);
            Assert.Null(failed.E.RetryAfter);
            Assert.Equal(1, failed.Sent);
        }

        foreach (var type in new[] { "NOT_FOUND", "FORBIDDEN", "INSUFFICIENT_SCOPES", "UNPROCESSABLE", "SOMETHING_NEW" })
        {
            var answer = await Thrown(Errors(type));
            Assert.False(answer.E.Unavailable);
            Assert.Null(answer.E.RetryAfter);
            Assert.Equal(1, answer.Sent);
        }
    }

    // GitHub's secondary limit names no wait at times: it is thrown as a limit all the same, and sent
    // once; a bare 403 is an answer.
    [Fact]
    public async Task ASecondaryLimitNamingNoWaitIsThrownAsALimitAndABare403IsNot()
    {
        var get = new Script(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(RecordedAnswers.SecondaryLimit) }, _ => Ok());
        var e = await Assert.ThrowsAsync<GitHubException>(() => Client(get).Client.Get("x"));
        Assert.Equal(TimeSpan.Zero, e.RetryAfter);
        Assert.Single(get.Sent);

        var many = new Script(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") }, _ => Ok());
        Assert.Equal(TimeSpan.Zero, (await Assert.ThrowsAsync<GitHubException>(() => Client(many).Client.Get("x"))).RetryAfter);

        var bare = new Script(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"message":"Resource not accessible by integration"}""") }, _ => Ok());
        Assert.Null((await Assert.ThrowsAsync<GitHubException>(() => Client(bare).Client.Get("x"))).RetryAfter);
        Assert.Single(bare.Sent);
    }

    // A write GitHub limited or failed may have acted: whatever it answered, it is sent once.
    [Fact]
    public async Task AMutationOrWriteLimitedOrFailedIsSentOnce()
    {
        foreach (var type in new[] { "RATE_LIMITED", "INTERNAL", "SERVICE_UNAVAILABLE", "TIMEOUT" })
        {
            var mutation = new Script(_ => Errors(type), _ => Ok("""{"data":{}}"""));
            await Assert.ThrowsAsync<GitHubException>(() => Client(mutation).Client.GraphQl("mutation{a}"));
            Assert.Single(mutation.Sent);
        }

        var limited = new Script(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(RecordedAnswers.SecondaryLimit) }, _ => Ok("""{"data":{}}"""));
        await Assert.ThrowsAsync<GitHubException>(() => Client(limited).Client.GraphQl("mutation{a}"));
        Assert.Single(limited.Sent);

        var post = new Script(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(RecordedAnswers.SecondaryLimit) }, _ => Ok());
        await Assert.ThrowsAsync<GitHubException>(() => Client(post).Client.Send(HttpMethod.Post, "x", new { }));
        Assert.Single(post.Sent);
    }

    static GitHubRepository Repo(GitHubClient gh)
    {
        return new GitHubRepository(gh, new RepositoryOptions { Name = "o/r" }, new StoryNames("app", ["story"]), "t");
    }

    [Fact]
    public async Task PushTimesLetsAFailedReadPropagate()
    {
        var script = new Script(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("") });
        var (client, _) = Client(script);

        await Assert.ThrowsAsync<GitHubException>(() => Repo(client).PushTimes(1));
    }

    [Fact]
    public async Task PushTimesLetsAFailedCompareFromOneBranchPropagate()
    {
        var script = new Script(_ => Ok("""[{"ref":"refs/heads/story/app-1"}]"""), _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("") });
        var (client, _) = Client(script);

        await Assert.ThrowsAsync<GitHubException>(() => Repo(client).PushTimes(1));
    }

    [Fact]
    public async Task PushTimesReadsANotFoundAsNoPushes()
    {
        var script = new Script(_ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") });
        var (client, _) = Client(script);

        Assert.Empty(await Repo(client).PushTimes(1));
    }

    [Fact]
    public async Task PushTimesReadsANotFoundCompareAsNoPushes()
    {
        var script = new Script(_ => Ok("""[{"ref":"refs/heads/story/app-1"}]"""), _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") });
        var (client, _) = Client(script);

        Assert.Empty(await Repo(client).PushTimes(1));
    }

    // A call nothing answers, as HttpClient's own timeout ends it.
    // `answer`, when given, is what every send after the first gets.
    sealed class Silent(Func<HttpResponseMessage>? answer = null) : HttpMessageHandler
    {
        public int Sent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (++Sent > 1 && answer is not null) return answer();
            await Task.Delay(Timeout.Infinite, ct);
            throw new UnreachableException();
        }
    }

    static GitHubClient Unanswered(Silent silent)
    {
        return new GitHubClient(new HttpClient(silent) { BaseAddress = new Uri("https://api.github.com/"), Timeout = TimeSpan.FromMilliseconds(50) });
    }

    [Fact]
    public async Task AReadNothingAnswersInTimeIsSentOnceMoreAndReturnsTheSecondAnswer()
    {
        var get = new Silent(() => Ok("""{"a":1}"""));
        Assert.Equal(1, (await Unanswered(get).Get("repos/acme/app/pulls")).GetProperty("a").GetInt32());
        Assert.Equal(2, get.Sent);

        var query = new Silent(() => Ok("""{"data":{"a":1}}"""));
        Assert.Equal(1, (await Unanswered(query).GraphQl("query{a}")).GetProperty("a").GetInt32());
        Assert.Equal(2, query.Sent);
    }

    [Fact]
    public async Task ACallTheClientTimesOutThrowsTheProvidersFailureWithItsCall()
    {
        var post = new Silent(() => Ok());
        var e = await Assert.ThrowsAsync<ProviderTimeoutException>(() => Unanswered(post).Send(HttpMethod.Post, "repos/acme/app/statuses/abc", new { state = "success" }));
        Assert.StartsWith("timed out POST /repos/acme/app/statuses/abc: ", e.Message, StringComparison.Ordinal);
        Assert.Null(e.Status);
        Assert.IsType<TaskCanceledException>(e.InnerException);
        Assert.Equal(1, post.Sent);

        var mutation = new Silent(() => Ok("""{"data":{}}"""));
        await Assert.ThrowsAsync<ProviderTimeoutException>(() => Unanswered(mutation).GraphQl("mutation{a}"));
        Assert.Equal(1, mutation.Sent);

        var upload = new Silent(() => Ok());
        await Assert.ThrowsAsync<ProviderTimeoutException>(() => Unanswered(upload).Upload("https://uploads.github.com/repos/acme/app/assets", new MemoryStream([1]), "image/png"));
        Assert.Equal(1, upload.Sent);

        var get = new Silent();
        e = await Assert.ThrowsAsync<ProviderTimeoutException>(() => Unanswered(get).Get("repos/acme/app/pulls"));
        Assert.StartsWith("timed out GET /repos/acme/app/pulls: ", e.Message, StringComparison.Ordinal);
        Assert.Null(e.Status);
        Assert.Equal(2, get.Sent);

        var query = new Silent();
        e = await Assert.ThrowsAsync<ProviderTimeoutException>(() => Unanswered(query).GraphQl("query{a}"));
        Assert.StartsWith("timed out POST /graphql: ", e.Message, StringComparison.Ordinal);
        Assert.Equal(2, query.Sent);
    }

    [Fact]
    public async Task ACallItsCallerCancelsIsStillACancellation()
    {
        var client = new GitHubClient(new HttpClient(new Silent()) { BaseAddress = new Uri("https://api.github.com/") });
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Send(HttpMethod.Post, "repos/acme/app/statuses/abc", ct: stop.Token));

        Assert.IsNotAssignableFrom<ProviderException>(e);

        var get = new Silent(() => Ok());
        using var stopRead = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new GitHubClient(new HttpClient(get) { BaseAddress = new Uri("https://api.github.com/") }).Get("repos/acme/app/pulls", stopRead.Token));
        Assert.IsNotAssignableFrom<ProviderException>(e);
        Assert.Equal(1, get.Sent);
    }
}
