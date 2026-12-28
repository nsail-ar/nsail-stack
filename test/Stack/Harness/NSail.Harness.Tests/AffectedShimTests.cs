// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NSail.Harness.Tests;

// The lane's `affected` shim against a harness that answers the route: it names its holder and its
// checkout's repository, never a path, and prints what to build and what to test under the checkout.
public sealed class AffectedShimTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("affected-shim").FullName;
    readonly HttpListener _http = new();
    readonly CancellationTokenSource _stop = new();
    readonly string _url = "";
    string _asked = "";
    (int Status, string Body) _answer;

    public AffectedShimTests()
    {
        if (OperatingSystem.IsWindows()) return;
        (_http, _url) = Listen();
        _ = Serve();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _http.Close();
        Directory.Delete(_root, true);
    }

    [FactOn("unix")]
    public async Task ItPrintsWhatToBuildThenWhatToTestUnderTheCheckout()
    {
        var top = await Checkout("https://github.com/acme/app.git");
        _answer = (200, """{"build":"affected.slnf","test":"affected-tests.slnf","integrationTest":"affected-integration.slnf","projects":3,"of":9,"integration":1}""");

        var (exit, output, error) = await Shim(Path.Combine(top, "src"));

        Assert.Equal(0, exit);
        Assert.Equal([$"{top}/affected.slnf", $"{top}/affected-tests.slnf", $"{top}/affected-integration.slnf"], output);
        Assert.Contains("3 of 9 projects", error, StringComparison.Ordinal);
        Assert.Contains("1 integration test project(s), line 3: yours to run before you push", error, StringComparison.Ordinal);
        Assert.Equal("""{"holder":"dev-7","repository":"acme/app"}""", _asked);
    }

    // Each line keeps its meaning: with only database suites affected, the gate's tests are an empty line 2.
    [FactOn("unix")]
    public async Task OnlyDatabaseSuitesLeaveLineTwoEmpty()
    {
        var top = await Checkout("https://github.com/acme/app.git");
        _answer = (200, """{"build":"affected.slnf","test":null,"integrationTest":"affected-integration.slnf","projects":2,"of":9,"integration":1}""");

        var (exit, output, error) = await Shim(top);

        Assert.Equal(0, exit);
        Assert.Equal([$"{top}/affected.slnf", "", $"{top}/affected-integration.slnf"], output);
        Assert.Contains("no test project the gate runs is affected", error, StringComparison.Ordinal);
    }

    // The suites' file is line 4 whatever the lines before it hold: a caller that reads three reads the same three.
    [FactOn("unix")]
    public async Task TheSuitesFileIsAFourthLineAndTheLinesBeforeItKeepTheirPlace()
    {
        var top = await Checkout("https://github.com/acme/app.git");

        _answer = (200, """{"build":"affected.slnf","test":"affected-tests.slnf","integrationTest":"affected-integration.slnf","browserTest":"affected-suites.txt","projects":3,"of":9,"integration":1}""");
        var (exit, all, error) = await Shim(top);
        _answer = (200, """{"build":"affected.slnf","test":"affected-tests.slnf","integrationTest":null,"browserTest":"affected-suites.txt","projects":3,"of":9,"integration":0}""");
        var (_, unit, _) = await Shim(top);
        _answer = (200, """{"build":"affected.slnf","test":null,"integrationTest":null,"browserTest":"affected-suites.txt","projects":3,"of":9,"integration":0}""");
        var (_, alone, _) = await Shim(top);

        Assert.Equal(0, exit);
        Assert.Equal([$"{top}/affected.slnf", $"{top}/affected-tests.slnf", $"{top}/affected-integration.slnf", $"{top}/affected-suites.txt"], all);
        Assert.Equal([$"{top}/affected.slnf", $"{top}/affected-tests.slnf", "", $"{top}/affected-suites.txt"], unit);
        Assert.Equal([$"{top}/affected.slnf", "", "", $"{top}/affected-suites.txt"], alone);
        Assert.Contains("line 4: what the gate's selected run would run of each browser suite", error, StringComparison.Ordinal);
    }

    [FactOn("unix")]
    public async Task WithNothingToBuildItPrintsNothingAndExitsZero()
    {
        var top = await Checkout("git@github.com:acme/app.git");
        _answer = (200, """{"build":null,"test":null,"projects":0,"of":9,"integration":0}""");

        var (exit, output, error) = await Shim(top);

        Assert.Equal(0, exit);
        Assert.Empty(output);
        Assert.Contains("nothing to build", error, StringComparison.Ordinal);
        Assert.Contains("\"repository\":\"acme/app\"", _asked, StringComparison.Ordinal);
    }

    [FactOn("unix")]
    public async Task TheWholeSolutionWithNoTestPrintsOneLine()
    {
        var top = await Checkout("https://github.com/acme/app");
        _answer = (200, """{"build":"S.sln","test":null,"projects":9,"of":9,"integration":0}""");

        var (exit, output, error) = await Shim(top);

        Assert.Equal(0, exit);
        Assert.Equal([$"{top}/S.sln"], output);
        Assert.Contains("(the whole solution)", error, StringComparison.Ordinal);
    }

    [FactOn("unix")]
    public async Task ARefusalFailsTheCommand()
    {
        var top = await Checkout("https://github.com/acme/app.git");
        _answer = (404, """{"title":"no running job holds as dev-7"}""");

        var (exit, output, error) = await Shim(top);

        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Contains("refused (404)", error, StringComparison.Ordinal);
    }

    async Task<string> Checkout(string origin)
    {
        var top = Path.Combine(_root, "slot");
        Directory.CreateDirectory(Path.Combine(top, "src"));
        await Lanes.Shell.Git(top, "init", "-q", "-b", "main");
        await Lanes.Shell.Git(top, "remote", "add", "origin", origin);
        return Path.GetFullPath(top);
    }

    async Task<(int Exit, List<string> Output, string Error)> Shim(string cwd)
    {
        var shim = Path.Combine(AppContext.BaseDirectory, "shims", "affected");
        var start = new ProcessStartInfo("bash", [shim]) { UseShellExecute = false, WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("HARNESS_", StringComparison.Ordinal)).ToList()) start.Environment.Remove(name);
        start.Environment["HARNESS_URL"] = _url;
        start.Environment["HARNESS_HOLDER"] = "dev-7";
        start.Environment["HARNESS_LEASE_TOKEN"] = "lease";
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token);
        var text = await output;
        return (p.ExitCode, text.Length == 0 ? [] : [.. text.TrimEnd('\n').Split('\n')], await error);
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
                _asked = c.Request.Url!.AbsolutePath == "/api/harness/affected" && c.Request.Headers["X-Harness-Token"] == "lease" ? await reader.ReadToEndAsync() : "";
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
