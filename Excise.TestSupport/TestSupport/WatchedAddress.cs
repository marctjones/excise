using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// A web address on this computer that a file can name, and that nothing should visit. Any program may
/// try a port that is open (#2834), so the address holds a word nobody else can know: a request with
/// that word was made by something that followed the address, and other visitors are not counted.
/// </summary>
internal sealed class WatchedAddress : IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _word = Guid.NewGuid().ToString("N");

    public WatchedAddress()
    {
        _listener.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/{_word}";
    }

    /// <summary>The address to put in a file, without a slash at the end.</summary>
    public string Url { get; }

    /// <summary>The visits so far that followed <see cref="Url"/>, or that stayed connected without saying why.</summary>
    public IReadOnlyList<string> TakeVisits()
    {
        var visits = new List<string>();
        while (_listener.Pending())
        {
            using var client = _listener.AcceptTcpClient();
            var (request, silent) = Read(client);
            var visit = $"{client.Client.RemoteEndPoint} sent \"{request}\"";
            if (silent || request.Contains(_word, StringComparison.Ordinal))
                visits.Add(visit);
            else
                Console.WriteLine($"Not counted: another program tried {Url}: {visit}");
        }
        return visits;
    }

    public void Dispose() => _listener.Dispose();

    /// <summary>The first line of the request; silent if the visitor stays connected and sends no whole line.</summary>
    private static (string Request, bool Silent) Read(TcpClient client)
    {
        client.ReceiveTimeout = (int)RequestTimeout.TotalMilliseconds;
        var request = new StringBuilder();
        var buffer = new byte[1024];
        try
        {
            while (request.Length < 16 * 1024)
            {
                var count = client.GetStream().Read(buffer);
                request.Append(Encoding.Latin1.GetString(buffer, 0, count));
                var text = request.ToString();
                if (count == 0 || text.Contains('\n', StringComparison.Ordinal))
                    return (text.Split('\r', '\n')[0], false);
            }
            return (request.ToString(), false);
        }
        catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: not SocketError.ConnectionReset })
        {
            return (request.ToString(), true);
        }
        catch (IOException)
        {
            return (request.ToString(), false); // the visitor hung up
        }
    }
}
