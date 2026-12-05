// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Npgsql;
using NSail.Data;

namespace NSail.Background.Tests;

/// <summary>The Data tests' Postgres behind a relay the test restarts under a running host, in
/// the order a real restart goes: every session ended with <c>57P01</c> (the server's own
/// terminate), then connections refused, then refused at authentication with <c>57P03</c> (the
/// database system is starting up), then served again. The server itself keeps running for the
/// suites beside this one.</summary>
sealed class RestartingPostgres : IAsyncDisposable
{
    const int SslRequest = 80877103;
    const int GssEncRequest = 80877104;

    readonly string _database;
    readonly string _targetHost;
    readonly int _targetPort;
    readonly List<Socket> _relayed = [];

    TcpListener? _listener;
    volatile bool _startingUp;
    volatile bool _down;
    int _refusedStartingUp;

    public RestartingPostgres(string database)
    {
        _database = database;

        var target = new NpgsqlConnectionStringBuilder(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={database}"));

        _targetHost = target.Host!;
        _targetPort = target.Port;

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();

        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        ConnectionString = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Host = "127.0.0.1", Port = Port }.ConnectionString;

        _ = Accept(_listener);
    }

    public int Port { get; }

    public string ConnectionString { get; }

    /// <summary>How many connections were refused with 57P03 while starting up.</summary>
    public int RefusedStartingUp => Volatile.Read(ref _refusedStartingUp);

    /// <summary>Ends every session on the database and refuses every new connection.</summary>
    public async Task Down()
    {
        _down = true;
        _listener?.Stop();
        _listener = null;

        await Harness.Terminate(_database);

        Close();
    }

    /// <summary>Accepts connections again and refuses each at authentication with 57P03.</summary>
    public void StartingUp()
    {
        _startingUp = true;
        _down = false;

        var listener = new TcpListener(IPAddress.Loopback, Port);

        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start();

        _listener = listener;

        _ = Accept(listener);
    }

    /// <summary>Serves again.</summary>
    public void Up()
    {
        _startingUp = false;
    }

    public ValueTask DisposeAsync()
    {
        _down = true;
        _listener?.Stop();
        _listener = null;

        Close();

        return ValueTask.CompletedTask;
    }

    async Task Accept(TcpListener listener)
    {
        while (true)
        {
            Socket client;

            try
            {
                client = await listener.AcceptSocketAsync();
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = _startingUp ? Refuse(client) : Relay(client);
        }
    }

    async Task Relay(Socket client)
    {
        var server = new Socket(SocketType.Stream, ProtocolType.Tcp);

        try
        {
            await server.ConnectAsync(_targetHost, _targetPort);
        }
        catch (SocketException)
        {
            client.Dispose();
            server.Dispose();

            return;
        }

        lock (_relayed)
        {
            if (_down)
            {
                client.Dispose();
                server.Dispose();

                return;
            }

            _relayed.Add(client);
            _relayed.Add(server);
        }

        await using var fromClient = new NetworkStream(client, ownsSocket: true);
        await using var fromServer = new NetworkStream(server, ownsSocket: true);

        await Task.WhenAny(Pump(fromClient, fromServer), Pump(fromServer, fromClient));
    }

    static async Task Pump(Stream from, Stream to)
    {
        try
        {
            await from.CopyToAsync(to);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException)
        {
        }
    }

    // What a starting server answers a startup message with: encryption declined, then a FATAL
    // ErrorResponse carrying 57P03, then the socket closed.
    async Task Refuse(Socket client)
    {
        try
        {
            await using var stream = new NetworkStream(client, ownsSocket: true);

            var header = new byte[8];

            while (true)
            {
                await stream.ReadExactlyAsync(header);

                var length = BinaryPrimitives.ReadInt32BigEndian(header);
                var code = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));

                if (code is SslRequest or GssEncRequest)
                {
                    await stream.WriteAsync("N"u8.ToArray());

                    continue;
                }

                await stream.ReadExactlyAsync(new byte[length - header.Length]);

                break;
            }

            var fields = Encoding.UTF8.GetBytes("SFATAL\0VFATAL\0C57P03\0Mthe database system is starting up\0\0");
            var message = new byte[1 + 4 + fields.Length];

            message[0] = (byte)'E';
            BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(1), 4 + fields.Length);
            fields.CopyTo(message, 5);

            await stream.WriteAsync(message);

            Interlocked.Increment(ref _refusedStartingUp);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException or EndOfStreamException)
        {
        }
    }

    void Close()
    {
        lock (_relayed)
        {
            foreach (var socket in _relayed)
            {
                socket.Dispose();
            }

            _relayed.Clear();
        }
    }
}
