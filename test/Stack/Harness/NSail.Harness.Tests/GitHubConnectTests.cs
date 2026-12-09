// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// The client's own connection pool, its SocketsHttpHandler, under a connection that never opens.
public class GitHubConnectTests
{
    // Answers each request on its connection with `body`, then closes it.
    static async Task Serve(TcpListener listener, string body, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var socket = await listener.AcceptSocketAsync(ct);
            await using var stream = new NetworkStream(socket);
            var head = new StringBuilder();
            var buffer = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await stream.ReadAsync(buffer, ct) == 1)
            {
                head.Append((char)buffer[0]);
            }
            var length = head.ToString().Split("\r\n").Select(line => line.Split(':', 2)).Where(pair => pair.Length == 2 && pair[0].Equals("Content-Length", StringComparison.OrdinalIgnoreCase)).Select(pair => int.Parse(pair[1].Trim())).FirstOrDefault();
            await stream.ReadExactlyAsync(new byte[length], ct);
            var bytes = Encoding.UTF8.GetBytes(body);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), ct);
            await stream.WriteAsync(bytes, ct);
        }
    }

    [Fact]
    public async Task AReadWhoseFirstConnectionNeverOpensIsAnsweredOnANewOneWithinTheClientsTimeout()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var server = Serve(listener, """{"data":{"a":1}}""", stop.Token);

        var handler = GitHubClient.Handler();
        var connects = 0;
        handler.ConnectCallback = async (context, ct) =>
        {
            if (Interlocked.Increment(ref connects) == 1)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback, port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        };
        using var http = new HttpClient(handler);
        GitHubClient.Configure(http, "token");
        http.BaseAddress = new Uri($"http://127.0.0.1:{port}/");
        var watch = Stopwatch.StartNew();

        var answer = await new GitHubClient(http).GraphQl("query{a}");

        Assert.Equal(1, answer.GetProperty("a").GetInt32());
        Assert.True(watch.Elapsed < http.Timeout, $"answered after {watch.Elapsed}, the client's timeout is {http.Timeout}");
        Assert.Equal(2, connects);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server);
    }

    static (GitHubClient Client, Func<int> Connects) Unreachable()
    {
        var handler = GitHubClient.Handler();
        var connects = 0;
        handler.ConnectCallback = async (context, ct) =>
        {
            Interlocked.Increment(ref connects);
            await Task.Delay(Timeout.Infinite, ct);
            throw new UnreachableException();
        };
        var http = new HttpClient(handler);
        GitHubClient.Configure(http, "token");
        http.BaseAddress = new Uri("http://127.0.0.1:9/");
        return (new GitHubClient(http) { Delay = (_, _) => Task.CompletedTask }, () => connects);
    }

    [Fact]
    public async Task ACallNoConnectionOpensForThrowsTheProvidersTimeoutWithItsCall()
    {
        var (read, readConnects) = Unreachable();
        var e = await Assert.ThrowsAsync<ProviderTimeoutException>(() => read.GraphQl("query{a}"));
        Assert.StartsWith("timed out POST /graphql: ", e.Message, StringComparison.Ordinal);
        Assert.IsType<TimeoutException>(Assert.IsType<TaskCanceledException>(e.InnerException).InnerException);
        Assert.Equal(2, readConnects());

        var (write, writeConnects) = Unreachable();
        await Assert.ThrowsAsync<ProviderTimeoutException>(() => write.GraphQl("mutation{a}"));
        Assert.Equal(1, writeConnects());
    }

    [Fact]
    public void AConnectionAttemptEndsWithinTheClientsTimeoutAndAnIdleOneBeforeTheShortestWaitBetweenPasses()
    {
        var handler = GitHubClient.Handler();
        using var http = new HttpClient();
        GitHubClient.Configure(http, "token");
        var options = new HarnessOptions();

        Assert.True(handler.ConnectTimeout < http.Timeout);
        Assert.True(handler.PooledConnectionIdleTimeout < TimeSpan.FromSeconds(Math.Min(options.IdlePollSeconds, options.BusyFloorSeconds)));
    }
}
