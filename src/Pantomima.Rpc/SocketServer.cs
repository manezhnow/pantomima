using System.Net.Sockets;

namespace Pantomima.Rpc;

/// JSON-RPC on a local (Unix domain) socket, next to stdio: any number of clients, each connection a
/// session of the engine with its own refs, the same protocol as stdio (ADR 0006, "Входной порт и
/// сессии"). A client that hangs up cancels its open requests. AF_UNIX works on macOS, Linux and
/// Windows 10 1803+. On macOS and Linux the socket file is readable and writable by the user only:
/// whoever can connect can drive the desktop.
public sealed class SocketServer : IDisposable
{
    private readonly JsonRpcServer _server;
    private readonly Socket _listener;
    private readonly List<Socket> _clients = [];
    private readonly Thread _accept;
    private bool _stopped;

    public string Path { get; }

    private SocketServer(JsonRpcServer server, string path, Socket listener)
    {
        _server = server;
        Path = path;
        _listener = listener;
        _accept = new Thread(Accept) { IsBackground = true, Name = "pantomima-socket" };
    }

    /// Binds `path` and starts accepting. A socket file left by a driver that is gone is replaced; one
    /// that a running driver still listens on is an error.
    public static SocketServer Start(EngineHost host, string path)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrEmpty(path);
        var full = System.IO.Path.GetFullPath(path);
        if (File.Exists(full))
        {
            if (Listening(full)) throw new IOException($"{full}: another driver is listening on this socket");
            File.Delete(full);
        }
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(full));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(full, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(16);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
        var server = new SocketServer(new JsonRpcServer(host, Stream.Null, Stream.Null), full, listener);
        server._accept.Start();
        host.Log.WriteLine($"listening on {full}");
        return server;
    }

    private static bool Listening(string path)
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(path));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private void Accept()
    {
        while (true)
        {
            Socket client;
            try
            {
                client = _listener.Accept();
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                return; // stopped
            }
            lock (_clients)
            {
                if (_stopped)
                {
                    client.Dispose();
                    return;
                }
                _clients.Add(client);
            }
            new Thread(() => Serve(client)) { IsBackground = true, Name = "pantomima-socket-client" }.Start();
        }
    }

    private void Serve(Socket client)
    {
        try
        {
            using var stream = new NetworkStream(client, ownsSocket: false);
            _server.Serve(stream, stream, cancelOnEnd: true);
        }
#pragma warning disable CA1031 // one client's broken connection must not end the driver
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
#pragma warning restore CA1031
        {
            _server.Host.Log.WriteLine($"socket client: {e.Message}");
        }
        finally
        {
            lock (_clients) _clients.Remove(client);
            client.Dispose();
        }
    }

    /// Stops accepting, hangs up on every client (their open requests are cancelled) and removes the
    /// socket file.
    public void Dispose()
    {
        lock (_clients)
        {
            if (_stopped) return;
            _stopped = true;
            foreach (var c in _clients)
            {
                try
                {
                    c.Shutdown(SocketShutdown.Both);
                }
                catch (SocketException)
                {
                    // already gone
                }
            }
        }
        _listener.Dispose();
        try
        {
            File.Delete(Path);
        }
        catch (IOException)
        {
            // best effort
        }
    }
}
