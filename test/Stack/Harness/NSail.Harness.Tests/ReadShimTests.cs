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
    public async Task AnAnswerBiggerThanOneArgumentReachesTheSeatWhole()
    {
        var line = """{"line":"ñ \\ \" & %s €"}""" + "\n";
        _answer = (200, string.Concat(Enumerable.Repeat(line, 300 * 1024 / line.Length + 1)));

        var replies = await Shim("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"job_log","arguments":{"story":9}}}""");

        var reply = Assert.Single(replies);
        Assert.Equal(6, reply.GetProperty("id").GetInt32());
        Assert.False(reply.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal(_answer.Body, reply.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    // The jq that fails is told by a word of the step's own program: the reply's, the line's, the arguments'.
    [TheoryOn("unix")]
    [InlineData("isError")]
    [InlineData(".method // empty")]
    [InlineData(".id // empty")]
    [InlineData(".params.arguments")]
    public async Task AReplyThatCannotBeBuiltIsTheCallsErrorWithTheReason(string step)
    {
        var bin = Directory.CreateTempSubdirectory("read-shim").FullName;
        try
        {
            var jq = Path.Combine(bin, "jq");
            await File.WriteAllTextAsync(jq, $$"""
                #!/usr/bin/env bash
                case "$*" in *"{{step}}"*) echo 'jq: a "bad" \ day' >&2; exit 5 ;; esac
                PATH="${PATH#*:}" exec jq "$@"
                """);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(jq, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var replies = await ShimWith(bin,
                """{"method":"tools/call","params":{"name":"job_log","arguments":{"story":9}},"jsonrpc":"2.0","id":7}""",
                """{"method":"ping","jsonrpc":"2.0","id":"p8"}""");

            Assert.Equal(["7", "\"p8\""], replies.Select(r => r.GetProperty("id").GetRawText()));
            Assert.Contains("""jq: a "bad" \ day""", replies[0].GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(bin, true);
        }
    }

    Task<List<JsonElement>> Shim(params string[] lines)
    {
        return ShimWith(null, lines);
    }

    // `bin` goes first on the shim's PATH.
    async Task<List<JsonElement>> ShimWith(string? bin, params string[] lines)
    {
        var shim = Path.Combine(AppContext.BaseDirectory, "shims", "harness-read");
        var start = new ProcessStartInfo("bash", [shim]) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("HARNESS_", StringComparison.Ordinal)).ToList()) start.Environment.Remove(name);
        start.Environment["HARNESS_URL"] = _url;
        start.Environment["HARNESS_READ_TOKEN"] = "read-token";
        if (bin is not null) start.Environment["PATH"] = $"{bin}{Path.PathSeparator}{start.Environment["PATH"]}";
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
