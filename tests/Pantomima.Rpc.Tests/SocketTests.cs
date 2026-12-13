using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Pantomima.Engine;
using Pantomima.Ports;
using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// The socket transport (ADR 0006, "Входной порт и сессии"): many clients on one engine, refs per
/// connection, and `$/cancel` for a running or a queued call. Real time here: cancellation is about
/// not waiting out a deadline.
[NonParallelizable]
public sealed class SocketTests
{
    /// Wall-clock time, so a 30 s wait would really take 30 s.
    private sealed class RealClock : IClock
    {
        public TimeSpan Now => Stopwatch.GetElapsedTime(0);

        public void Sleep(TimeSpan duration) => Thread.Sleep(duration);
    }

    private sealed class Client : IDisposable
    {
        private readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly NetworkStream _stream;
        private readonly StreamReader _reader;

        public Client(string path)
        {
            _socket.Connect(new UnixDomainSocketEndPoint(path));
            _stream = new NetworkStream(_socket, ownsSocket: false);
            _reader = new StreamReader(_stream, new UTF8Encoding(false));
        }

        public void Send(string line)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            _stream.Write(bytes);
            _stream.Flush();
        }

        public void Request(int id, string method, string @params = "{}") =>
            Send($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{{@params}}}""");

        public void Cancel(int id) => Send($$$"""{"jsonrpc":"2.0","method":"$/cancel","params":{"id":{{{id}}}}}""");

        /// The next reply, within `seconds`.
        public JsonElement Reply(double seconds = 5)
        {
            var read = _reader.ReadLineAsync();
            Assert.That(read.Wait(TimeSpan.FromSeconds(seconds)), Is.True, $"no reply within {seconds} s");
            return JsonElement.Parse(read.Result ?? throw new InvalidOperationException("the driver hung up"));
        }

        public JsonElement Call(int id, string method, string @params = "{}")
        {
            Request(id, method, @params);
            return Reply();
        }

        public void HangUp() => _socket.Shutdown(SocketShutdown.Both);

        public void Dispose()
        {
            _reader.Dispose();
            _stream.Dispose();
            _socket.Dispose();
        }
    }

    private string _path = "";
    private EngineHost _host = null!;
    private SocketServer _server = null!;
    private string _app = "";

    [SetUp]
    public void Start()
    {
        _path = Path.Combine(Path.GetTempPath(), $"pantomima-{Environment.ProcessId}-{Guid.NewGuid():N}"[..40] + ".sock");
        var clock = new RealClock();
        var scene = new ScenePlatform(clock);
        _host = new EngineHost(new Automation(scene, scene.Processes, clock, EngineOptions.Default), TextWriter.Null);
        _server = SocketServer.Start(_host, _path);
        using var c = new Client(_path);
        _app = c.Call(1, "app.launch", $$"""{"path":"{{ScenePlatform.ScenePath}}"}""").GetProperty("result").GetProperty("appId").GetString()!;
    }

    [TearDown]
    public void Stop()
    {
        _server.Dispose();
        _host.Shutdown(TimeSpan.FromSeconds(10), "test");
        _host.Dispose();
    }

    private string Missing(int timeoutMs) => $$"""{"appId":"{{_app}}","selector":{"role":"button","name":"No such button"},"timeoutMs":{{timeoutMs}}}""";

    private static void AssertCancelled(JsonElement reply, int id)
    {
        Assert.That(reply.GetProperty("id").GetInt32(), Is.EqualTo(id));
        var error = reply.GetProperty("error");
        Assert.That(error.GetProperty("code").GetInt32(), Is.EqualTo(JsonRpcServer.RequestCancelled));
        Assert.That(error.GetProperty("data").GetProperty("kind").GetString(), Is.EqualTo("cancelled"));
    }

    [Test]
    public void Two_clients_share_the_apps_and_each_has_its_own_refs()
    {
        using var a = new Client(_path);
        using var b = new Client(_path);
        var refA = a.Call(1, "snapshot", $$"""{"appId":"{{_app}}","depth":0}""").GetProperty("result").GetProperty("tree").GetProperty("ref").GetString();
        var refB = b.Call(1, "snapshot", $$"""{"appId":"{{_app}}","depth":0}""").GetProperty("result").GetProperty("tree").GetProperty("ref").GetString();
        Assert.That((refA, refB), Is.EqualTo(("e1", "e1")), "each connection counts its own refs");
    }

    [Test]
    public void Cancel_stops_a_running_call_long_before_its_deadline()
    {
        using var c = new Client(_path);
        var t = Stopwatch.StartNew();
        c.Request(7, "locator.click", Missing(30_000));
        Thread.Sleep(300);
        c.Cancel(7);
        AssertCancelled(c.Reply(), 7);
        Assert.That(t.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
        Assert.That(c.Call(8, "hello").TryGetProperty("result", out _), Is.True, "the connection keeps serving");
    }

    [Test]
    public void Cancel_answers_a_call_queued_behind_another_clients_call_at_once()
    {
        using var a = new Client(_path);
        a.Request(1, "locator.click", Missing(30_000));
        Thread.Sleep(200);
        // B connects while A's call holds the engine: opening its session must not wait for that call.
        using var b = new Client(_path);
        b.Request(2, "locator.count", $$$"""{"appId":"{{{_app}}}","selector":{"role":"button"}}""");
        Thread.Sleep(200);
        b.Cancel(2);
        AssertCancelled(b.Reply(3), 2);
        a.Cancel(1);
        AssertCancelled(a.Reply(), 1);
    }

    [Test]
    public void A_client_that_hangs_up_cancels_its_calls()
    {
        using var a = new Client(_path);
        using var b = new Client(_path);
        a.Request(1, "locator.click", Missing(30_000));
        Thread.Sleep(200);
        a.HangUp();
        var t = Stopwatch.StartNew();
        Assert.That(b.Call(1, "locator.count", $$$"""{"appId":"{{{_app}}}","selector":{"role":"button"}}""").TryGetProperty("result", out _), Is.True);
        Assert.That(t.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), "the other client did not wait for the 30 s deadline");
    }

    [Test]
    public void Cancel_with_an_id_is_an_invalid_request()
    {
        using var c = new Client(_path);
        var reply = c.Call(3, "$/cancel", """{"id":1}""");
        Assert.That(reply.GetProperty("error").GetProperty("code").GetInt32(), Is.EqualTo(JsonRpcServer.InvalidRequest));
    }

    [Test]
    public void Cancel_of_an_unknown_id_is_ignored()
    {
        using var c = new Client(_path);
        c.Cancel(99);
        Assert.That(c.Call(4, "hello").GetProperty("id").GetInt32(), Is.EqualTo(4));
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "Unix file modes")]
    public void The_socket_file_is_the_users_alone()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.That(File.GetUnixFileMode(_path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    [Test]
    public void A_socket_a_driver_listens_on_is_not_taken_over()
    {
        var e = Assert.Throws<IOException>(() => SocketServer.Start(_host, _path));
        Assert.That(e!.Message, Does.Contain("another driver"));
    }

    [Test]
    public void A_socket_file_left_behind_is_replaced()
    {
        var stale = _path + ".old";
        File.WriteAllText(stale, "");
        using var server = SocketServer.Start(_host, stale);
        using var c = new Client(stale);
        Assert.That(c.Call(1, "hello").TryGetProperty("result", out _), Is.True);
    }
}

public sealed class DriverCommandTests
{
    private static string[] Args(string line) => line.Length == 0 ? [] : line.Split(' ');

    [TestCase("", DriverMode.Rpc, null)]
    [TestCase("rpc", DriverMode.Rpc, null)]
    [TestCase("mcp", DriverMode.Mcp, null)]
    [TestCase("--socket /tmp/p.sock", DriverMode.Rpc, "/tmp/p.sock")]
    [TestCase("mcp --socket /tmp/p.sock", DriverMode.Mcp, "/tmp/p.sock")]
    public void Parses(string line, DriverMode mode, string? socket) =>
        Assert.That(DriverCommand.Parse(Args(line)), Is.EqualTo(new DriverCommand(mode, socket)));

    [TestCase("serve")]
    [TestCase("--socket")]
    [TestCase("--socket a --socket b")]
    [TestCase("--socket a mcp")]
    public void Refuses(string line) => Assert.That(DriverCommand.Parse(Args(line)), Is.Null);

    [Test]
    public void Refuses_an_empty_socket_path() => Assert.That(DriverCommand.Parse(["--socket", ""]), Is.Null);
}
