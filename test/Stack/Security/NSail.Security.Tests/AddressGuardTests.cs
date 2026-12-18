// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NSail.Security.Tests;

// The guard judges what a name resolves to when the connection opens. The resolver is the test's,
// so a public name can answer any address; where a test needs a socket that really opens, it
// lets loopback through and keeps every other range, and its server is on 127.0.0.1.
public sealed class AddressGuardTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("169.254.169.254")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("64:ff9b::a00:1")]
    public async Task RefusesASocketToANameThatResolvesPrivate(string address)
    {
        var refusal = await Assert.ThrowsAsync<PrivateAddressException>(
            () => AddressGuard.Connect("smtp.example.com", 25, Resolving(address), PrivateHost.Is, CancellationToken.None));

        Assert.Equal(IPAddress.Parse(address), refusal.Address);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    [InlineData("169.254.169.254")]
    public async Task RefusesAPrivateLiteralWithoutResolvingIt(string host)
    {
        await Assert.ThrowsAsync<PrivateAddressException>(() => AddressGuard.Connect(host, 25,
            (_, _) => throw new InvalidOperationException("a literal is not resolved"), PrivateHost.Is, CancellationToken.None));
    }

    [Fact]
    public async Task RefusesANameWhenAnyOfItsAddressesIsPrivate()
    {
        await Assert.ThrowsAsync<PrivateAddressException>(
            () => AddressGuard.Connect("smtp.example.com", 25, Resolving("8.8.8.8", "10.0.0.5"), PrivateHost.Is, CancellationToken.None));
    }

    // The rebinding shape: the second answer for the name is private, and the socket must be on
    // the first, the one judged.
    [Fact]
    public async Task OpensTheSocketToTheAddressItChecked()
    {
        using var server = new Server(_ => "");
        var resolved = 0;

        using var socket = await AddressGuard.Connect("smtp.example.com", server.Port, (_, _) =>
        {
            resolved++;

            return Task.FromResult(new[] { resolved == 1 ? IPAddress.Loopback : IPAddress.Parse("10.0.0.5") });
        }, ExceptLoopback, CancellationToken.None);

        Assert.Equal(1, resolved);
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, server.Port), socket.RemoteEndPoint);
    }

    [Fact]
    public async Task AGuardedClientSendsNothingToANameThatResolvesPrivate()
    {
        using var server = new Server(_ => Ok);
        using var client = new HttpClient(AddressGuard.Handler(Resolving("127.0.0.1"), PrivateHost.Is));

        var failure = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync($"http://api.example.com:{server.Port}/"));

        Assert.IsType<PrivateAddressException>(failure.InnerException);
        Assert.Equal(0, server.Connections);
    }

    [Fact]
    public async Task AGuardedClientDialsTheAddressItChecked()
    {
        using var server = new Server(_ => Ok);
        var resolved = 0;
        using var client = new HttpClient(AddressGuard.Handler((_, _) =>
        {
            resolved++;

            return Task.FromResult(new[] { resolved == 1 ? IPAddress.Loopback : IPAddress.Parse("10.0.0.5") });
        }, ExceptLoopback));

        using var response = await client.GetAsync($"http://api.example.com:{server.Port}/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, resolved);
    }

    [Fact]
    public async Task AGuardedClientRefusesARedirectToANameThatResolvesPrivate()
    {
        using var server = new Server(path => path == "/"
            ? $"HTTP/1.1 302 Found\r\nLocation: http://metadata.example.com/latest\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            : Ok);
        using var client = new HttpClient(AddressGuard.Handler(
            (host, _) => Task.FromResult(new[] { IPAddress.Parse(host == "metadata.example.com" ? "169.254.169.254" : "127.0.0.1") }),
            ExceptLoopback));

        var failure = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync($"http://api.example.com:{server.Port}/"));

        Assert.IsType<PrivateAddressException>(failure.InnerException);
        Assert.Equal(["/"], server.Paths);
    }

    [Fact]
    public void AGuardedHandlerUsesNoProxy()
    {
        Assert.False(AddressGuard.Handler().UseProxy);
    }

    const string Ok = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";

    static bool ExceptLoopback(IPAddress address)
    {
        return !IPAddress.IsLoopback(address) && PrivateHost.Is(address);
    }

    static Func<string, CancellationToken, Task<IPAddress[]>> Resolving(params string[] addresses)
    {
        return (_, _) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray());
    }

    // An HTTP/1.1 server on a loopback port: it records each request's path and answers what the
    // test says, closing the connection after.
    sealed class Server : IDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        readonly Func<string, string> _answer;
        readonly CancellationTokenSource _stop = new();
        int _connections;

        public Server(Func<string, string> answer)
        {
            _answer = answer;
            _listener.Start();
            _ = Task.Run(Accept);
        }

        public int Port
        {
            get { return ((IPEndPoint)_listener.LocalEndpoint).Port; }
        }

        public int Connections
        {
            get { return Volatile.Read(ref _connections); }
        }

        public List<string> Paths { get; } = [];

        async Task Accept()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient connection;

                try
                {
                    connection = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception)
                {
                    return;
                }

                Interlocked.Increment(ref _connections);

                using (connection)
                {
                    try
                    {
                        var stream = connection.GetStream();
                        var head = new StringBuilder();
                        var one = new byte[1];

                        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)
                            && await stream.ReadAsync(one, _stop.Token) > 0)
                        {
                            head.Append((char)one[0]);
                        }

                        if (head.Length == 0)
                        {
                            continue;
                        }

                        var path = head.ToString().Split(' ')[1];

                        lock (Paths)
                        {
                            Paths.Add(path);
                        }

                        await stream.WriteAsync(Encoding.ASCII.GetBytes(_answer(path)), _stop.Token);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }
}
