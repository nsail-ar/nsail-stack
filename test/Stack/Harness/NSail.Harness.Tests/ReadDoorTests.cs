// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Microsoft.AspNetCore.Http;
using NSail.Harness.Api;
using NSail.Harness.Lanes;
using NSail.Harness.OpenObserve;
using NSail.Harness.Reading;
using NSail.Harness.Repositories;
using NSail.Messaging;
using NSail.Problems;

namespace NSail.Harness.Tests;

// What the read door answers a seat: Cloudflare by GET on its list alone, with the harness's token; a
// production stream's error lines alone; a job's log by pages; and every call written in the log of the
// job that asked.
public sealed class ReadDoorTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("read-door").FullName;
    readonly List<HttpRequestMessage> _sent = [];

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    [Theory]
    [InlineData("POST", "zones")]
    [InlineData("DELETE", "zones/abc/dns_records/def")]
    [InlineData("PUT", "accounts/a1/cfd_tunnel/t1/configurations")]
    [InlineData("GET", "user/tokens")]
    [InlineData("GET", "accounts/a1/members")]
    [InlineData("GET", "zones/abc/settings")]
    [InlineData("GET", "zones/../user/tokens")]
    [InlineData("GET", "zones/abc/dns_records?name=a/../b")]
    [InlineData("GET", "accounts/a1/workers/scripts/w1/content")]
    public void ANonGetOrAnUnlistedPathIsRefused(string method, string path)
    {
        Assert.NotNull(CloudflareReader.Refused(method, path));
    }

    [Theory]
    [InlineData("zones")]
    [InlineData("/zones/0123abcd/dns_records?type=CNAME&per_page=100")]
    [InlineData("accounts/a1/access/apps/app-1/policies")]
    [InlineData("accounts/a1/access/policies")]
    [InlineData("accounts/a1/cfd_tunnel/t1/connections")]
    [InlineData("accounts/a1/workers/scripts/edge/deployments")]
    public void AListedGetIsAllowed(string path)
    {
        Assert.Null(CloudflareReader.Refused("get", path));
    }

    [Fact]
    public async Task ACloudflareRefusalIsLoggedAndNeverSent()
    {
        var (handler, door) = Handler();

        await Assert.ThrowsAsync<BusinessException>(() => handler.Handle(new ReadCloudflare { Method = "POST", Path = "zones" }));

        Assert.Empty(_sent);
        var log = await File.ReadAllTextAsync(door.LogPath);
        Assert.Contains("cloudflare POST zones", log, StringComparison.Ordinal);
        Assert.Contains("cloudflare refused: POST is not a read: the door takes GET alone", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AListedGetGoesOutWithTheHarnessesTokenAndItsAnswerComesBack()
    {
        var (handler, door) = Handler();

        var answer = await handler.Handle(new ReadCloudflare { Path = "zones?name=example.com" });

        Assert.Equal(200, answer.Status);
        Assert.Equal("""{"success":true}""", answer.Body);
        var sent = Assert.Single(_sent);
        Assert.Equal(HttpMethod.Get, sent.Method);
        Assert.Equal("https://api.cloudflare.com/client/v4/zones?name=example.com", sent.RequestUri!.ToString());
        Assert.Equal("Bearer cf-read-secret", sent.Headers.Authorization!.ToString());
        Assert.Contains("cloudflare answered 200", await File.ReadAllTextAsync(door.LogPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AJobLogIsReadByPagesFromItsEndAndTheCallIsLogged()
    {
        var history = new JobHistory(Path.Combine(_root, "history"));
        var log = Path.Combine(_root, "gate.log");
        await File.WriteAllLinesAsync(log, Enumerable.Range(1, 450).Select(i => $"line {i}"));
        history.Record(new JobRecord("g1", "gate", 9, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, "red by time", log));
        var (handler, door) = Handler(history);

        var newest = await handler.Handle(new ReadJobLog { Story = 9 });
        var oldest = await handler.Handle(new ReadJobLog { Job = "g1", Page = 2 });

        Assert.Equal("g1", newest.Job);
        Assert.Equal(3, newest.Pages);
        Assert.Equal("line 251", newest.Lines[0]);
        Assert.Equal(["line 1", "line 50"], [oldest.Lines[0], oldest.Lines[^1]]);
        Assert.Contains("job_log story=9 job=- page=0", await File.ReadAllTextAsync(door.LogPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("20261227-050234-release-integration")]
    [InlineData("20261227-050234-release-integration.log")]
    [InlineData("20261227-050234-Release-Integration.LOG")]
    [InlineData("1227050232-Release-Integration")]
    [InlineData(" 1227050232-release-integration ")]
    public async Task AJobIsFoundByItsLogsNameToo(string asked)
    {
        var (handler, _) = Handler(Cuts());

        var page = await handler.Handle(new ReadJobLog { Job = asked });

        Assert.Equal("1227050232-release-integration", page.Job);
        Assert.Equal(["the cut's red"], page.Lines);
    }

    [Theory]
    [InlineData("1227050234-release-integration")]
    [InlineData("1227050233-release-Integration")]
    [InlineData("20261227-050299-release-integration.log")]
    public async Task AJobThisMachineDoesNotHoldIsAnsweredWithItsNewestOfTheSameHolder(string asked)
    {
        var history = Cuts();
        for (var day = 20; day <= 25; day++)
        {
            history.Record(new JobRecord($"12{day}050200-release-integration", "release", null, At(day), At(day).AddHours(1), "published", Path.Combine(_root, $"202612{day}-050201-release-integration.log")));
        }
        var (handler, _) = Handler(history);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => handler.Handle(new ReadJobLog { Job = asked }));

        Assert.Equal(404, refused.Status);
        var said = Assert.Single(refused.Issues).Message;
        Assert.StartsWith($"No job {asked} on this machine. Its newest jobs of release-", said, StringComparison.Ordinal);
        Assert.EndsWith(": 1227050232-release-integration, 1225050200-release-integration, 1224050200-release-integration, 1223050200-release-integration, 1222050200-release-integration", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AJobOfAHolderThisMachineNeverRanSaysSo()
    {
        var (handler, _) = Handler(Cuts());

        var refused = await Assert.ThrowsAsync<BusinessException>(() => handler.Handle(new ReadJobLog { Job = "1227050232-release-sales" }));

        Assert.Equal("No job 1227050232-release-sales on this machine, and none of release-sales", Assert.Single(refused.Issues).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task ACallThatNamesNoJobAndNoStoryIsRefusedAsSuch(string? asked)
    {
        var (handler, _) = Handler(Cuts());

        var refused = await Assert.ThrowsAsync<BusinessException>(() => handler.Handle(new ReadJobLog { Job = asked }));

        Assert.Equal(422, refused.Status);
        Assert.Contains("names neither", Assert.Single(refused.Issues).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABlankJobBesideAStoryReadsTheStorysNewest()
    {
        var (handler, _) = Handler(Cuts());

        var page = await handler.Handle(new ReadJobLog { Job = "", Story = 9 });

        Assert.Equal("1227040000-develop-9", page.Job);
    }

    // The cut whose log is stamped two seconds after its id, a build of another holder, and a story's job.
    JobHistory Cuts()
    {
        var history = new JobHistory(Path.Combine(_root, "history"));
        var log = Path.Combine(_root, "20261227-050234-release-integration.log");
        File.WriteAllLines(log, ["the cut's red"]);
        history.Record(new JobRecord("1227050232-release-integration", "release", null, At(27), At(27).AddHours(1), "red", log));
        history.Record(new JobRecord("1227050232-main-head", "main", null, At(27), At(27).AddHours(1), "green", Path.Combine(_root, "20261227-050233-main-head.log")));
        history.Record(new JobRecord("1227040000-develop-9", "develop", 9, At(27).AddHours(-1), At(27), "done", Path.Combine(_root, "20261227-040001-develop-9.log")));
        return history;
    }

    static DateTimeOffset At(int day)
    {
        return new DateTimeOffset(2026, 12, day, 5, 2, 32, TimeSpan.Zero);
    }

    [Fact]
    public async Task ALongLineOfAJobLogIsCutAndSaysHowMuch()
    {
        var history = new JobHistory(Path.Combine(_root, "history"));
        var log = Path.Combine(_root, "voyage.log");
        var whole = new string('b', 1000);
        await File.WriteAllLinesAsync(log, [new string('a', 4500), whole, whole + "\r", new string('c', 999) + "😀"]);
        history.Record(new JobRecord("v1", "develop", 9, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, "done", log));
        var (handler, _) = Handler(history);

        var page = await handler.Handle(new ReadJobLog { Job = "v1" });

        Assert.Equal([new string('a', 1000) + "… [3500 characters cut]", whole, whole, new string('c', 999) + "… [2 characters cut]"], page.Lines);
    }

    [Fact]
    public void AListedStreamIsReadWholeWithItsFilter()
    {
        var sql = OpenObserveLogSource.Query(Streams(), "qa", "service_name = 'shop' AND severity = 'Warning'");

        Assert.Equal("SELECT * FROM \"qa\" WHERE (service_name = 'shop' AND severity = 'Warning') ORDER BY _timestamp DESC", sql);
    }

    [Fact]
    public void AProductionStreamAnswersOnlyItsErrorLinesFingerprint()
    {
        var sql = OpenObserveLogSource.Query(Streams(), "prod", null);

        Assert.StartsWith("SELECT _timestamp, service_name, instrumentation_library_name, body, exception_type,", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE severity IN ('Error', 'Critical')", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("*", sql, StringComparison.Ordinal);
        Assert.Throws<TelemetryRefusedException>(() => OpenObserveLogSource.Query(Streams(), "prod", "nsail_user = 'ana@example.com'"));
    }

    [Theory]
    [InlineData("other", null)]
    [InlineData("qa", "1=1) UNION SELECT * FROM \"prod\" WHERE (1=1")]
    [InlineData("qa", "1=1; DROP TABLE x")]
    [InlineData("qa", "1=1 -- the rest")]
    public void AnUnlistedStreamOrAFilterThatReachesPastItsConditionIsRefused(string stream, string? filter)
    {
        Assert.Throws<TelemetryRefusedException>(() => OpenObserveLogSource.Query(Streams(), stream, filter));
    }

    static OpenObserveOptions Streams()
    {
        return new OpenObserveOptions { Readable = ["test", "qa", "canary", "harness"], Production = ["prod"] };
    }

    (ReadHandler Handler, ReadDoor Door) Handler(JobHistory? history = null)
    {
        var token = Path.Combine(_root, "cloudflare-token");
        File.WriteAllText(token, "cf-read-secret\n");
        var options = new HarnessOptions { Cloudflare = new CloudflareOptions { Credential = "", TokenFile = token } };
        var door = new ReadDoors().Open(9, Path.Combine(_root, "analyze.log"));
        var context = new DefaultHttpContext();
        context.Items[typeof(ReadDoor)] = door;
        var handler = new ReadHandler(new HttpContextAccessor { HttpContext = context }, new NoStatus(), history ?? new JobHistory(Path.Combine(_root, "history")), [],
            new CloudflareReader(new Clients(new Recorder(_sent)), options), new RepositorySet([(new DevJobRunTests.FileRepository(_root), new RepositoryOptions { Name = "acme/app" })]));
        return (handler, door);
    }

    sealed class NoStatus : IHandler<GetStatus, HarnessStatus>
    {
        public Task<HarnessStatus> Handle(GetStatus message, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new HarnessStatus { Repository = "acme/app", Machine = "m", Running = [] });
        }
    }

    sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    sealed class Recorder(List<HttpRequestMessage> sent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            sent.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"success":true}""") });
        }
    }
}
