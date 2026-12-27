// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace NSail.Harness.Tests;

// The `harness-read` shim as the seat's MCP server: it answers the handshake, lists the read door's
// tools, and turns each call into its route with the job's read token, the harness's answer the
// tool's text and a refusal its error.
public sealed class ReadShimTests : IDisposable
{
    readonly HttpListener _http = new();
    readonly CancellationTokenSource _stop = new();
    readonly string _url = "";
    readonly List<(string Route, string Token, string Body)> _asked = [];
    (int Status, string Body) _answer = (200, """{"ok":true}""");
    string? _path;

    public ReadShimTests()
    {
        if (OperatingSystem.IsWindows()) return;
        (_http, _url) = Listen();
        _ = Serve();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _http.Close();
    }

    [FactOn("unix")]
    public async Task ItAnswersTheHandshakeAndListsTheDoorsTools()
    {
        var replies = await Shim(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        Assert.Equal(2, replies.Count);
        Assert.Equal("2025-06-18", replies[0].GetProperty("result").GetProperty("protocolVersion").GetString());
        var tools = replies[1].GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        Assert.Equal(["status", "job_log", "telemetry", "cloudflare", "runs"], tools);
    }

    [FactOn("unix")]
    public async Task ACallIsItsRouteWithTheJobsReadToken()
    {
        var replies = await Shim(
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"cloudflare","arguments":{"path":"zones"}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"status","arguments":{}}}""");

        Assert.Equal([("/api/harness/read/cloudflare", "read-token", """{"method":"GET","path":"zones"}"""), ("/api/harness/read/status", "read-token", "")], _asked);
        Assert.False(replies[0].GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal("""{"ok":true}""", replies[0].GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [FactOn("unix")]
    public async Task ARefusalIsTheToolsError()
    {
        _answer = (400, """{"title":"POST is not a read"}""");

        var replies = await Shim("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"cloudflare","arguments":{"method":"POST","path":"zones"}}}""");

        Assert.Equal("""{"method":"POST","path":"zones"}""", _asked.Single().Body);
        Assert.True(replies[0].GetProperty("result").GetProperty("isError").GetBoolean());
    }

    [FactOn("unix")]
    public async Task AnAnswerOfAnySizeReachesTheAgent()
    {
        var text = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"{i} \"año\" \\ 😀\n"));
        Assert.True(Encoding.UTF8.GetByteCount(text) > 300_000);
        _answer = (200, text);

        var replies = await Shim("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"job_log","arguments":{"story":9}}}""");

        var reply = Assert.Single(replies);
        Assert.Equal(6, reply.GetProperty("id").GetInt32());
        Assert.False(reply.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal(text, reply.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    // The jq that fails is told by a word of its step's own program: the reply's, or one that reads the request.
    [TheoryOn("unix")]
    [InlineData("isError")]
    [InlineData(".id // empty")]
    [InlineData(".method // empty")]
    [InlineData(".params.name")]
    [InlineData(".params.arguments")]
    [InlineData("{method:")]
    [InlineData(".params.protocolVersion", "initialize")]
    public async Task AReplyThatCannotBeBuiltIsAnErrorThatNamesWhy(string step, string method = "tools/call")
    {
        var bin = Directory.CreateTempSubdirectory("read-shim");
        try
        {
            var jq = Path.Combine(bin.FullName, "jq");
            await File.WriteAllTextAsync(jq, $$"""
                #!/usr/bin/env bash
                case "$*" in *"{{step}}"*) printf 'jq: error: no "room"\n\tleft \\ here\n' >&2; exit 5 ;; esac
                PATH="${PATH#*:}" exec jq "$@"
                """);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(jq, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            _path = $"{bin.FullName}:{Environment.GetEnvironmentVariable("PATH")}";

            var replies = await Shim(
                $$$"""{"method":"{{{method}}}","params":{"name":"cloudflare","arguments":{"path":"zones"}},"jsonrpc":"2.0","id":"a-7"}""",
                """{"jsonrpc":"2.0","id":8,"method":"ping"}""");

            Assert.Equal(2, replies.Count);
            Assert.Equal("a-7", replies[0].GetProperty("id").GetString());
            Assert.Contains("jq: error: no 'room'", replies[0].GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.Equal(8, replies[1].GetProperty("id").GetInt32());
        }
        finally
        {
            bin.Delete(true);
        }
    }

    [FactOn("unix")]
    public async Task ALineThatIsNoRequestIsAnErrorAndANotificationHasNoReply()
    {
        var replies = await Shim(
            """{"jsonrpc":"2.0","id":9,"method":""",
            """{"jsonrpc":"2.0","method":"notifications/cancelled"}""");

        var reply = Assert.Single(replies);
        Assert.Equal(JsonValueKind.Null, reply.GetProperty("id").ValueKind);
        Assert.Equal(-32700, reply.GetProperty("error").GetProperty("code").GetInt32());
    }

    async Task<List<JsonElement>> Shim(params string[] lines)
    {
        var shim = Path.Combine(AppContext.BaseDirectory, "shims", "harness-read");
        var start = new ProcessStartInfo("bash", [shim]) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("HARNESS_", StringComparison.Ordinal)).ToList()) start.Environment.Remove(name);
        start.Environment["HARNESS_URL"] = _url;
        start.Environment["HARNESS_READ_TOKEN"] = "read-token";
        if (_path is not null) start.Environment["PATH"] = _path;
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        foreach (var line in lines) await p.StandardInput.WriteLineAsync(line);
        p.StandardInput.Close();
        await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token);
        var text = await output;
        return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement.Clone())];
    }

    async Task Serve()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext c;
            try
            {
                c = await _http.GetContextAsync();
            }
            catch (Exception) when (_stop.IsCancellationRequested || !_http.IsListening)
            {
                return;
            }
            using (var reader = new StreamReader(c.Request.InputStream))
            {
                _asked.Add((c.Request.Url!.AbsolutePath, c.Request.Headers["X-Harness-Token"] ?? "", await reader.ReadToEndAsync()));
            }
            var body = Encoding.UTF8.GetBytes(_answer.Body);
            c.Response.StatusCode = _answer.Status;
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(body);
            c.Response.Close();
        }
    }

    static (HttpListener Http, string Url) Listen()
    {
        for (var attempt = 1; ; attempt++)
        {
            var url = $"http://127.0.0.1:{FreePort()}";
            var http = new HttpListener();
            http.Prefixes.Add($"{url}/");
            try
            {
                http.Start();
                return (http, url);
            }
            catch (HttpListenerException) when (attempt < 10)
            {
            }
        }
    }

    static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }
}
