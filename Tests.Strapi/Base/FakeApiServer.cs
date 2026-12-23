using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Tests.Strapi.Base;

/// <summary>Local server that answers with prepared JSON, so event tests never call the real API.</summary>
public sealed class FakeApiServer : IDisposable
{
    private readonly HttpListener listener = new();
    private readonly Func<string, string> getResponse;

    /// <param name="getResponse">Returns the JSON for a decoded path and query.</param>
    public FakeApiServer(Func<string, string> getResponse)
    {
        this.getResponse = getResponse;
        Url = $"http://127.0.0.1:{GetFreePort()}";
        listener.Prefixes.Add($"{Url}/");
        listener.Start();
        _ = ListenAsync();
    }

    public string Url { get; }

    public ConcurrentQueue<(string PathAndQuery, string Body)> Requests { get; } = new();

    public void Dispose() => listener.Close();

    private async Task ListenAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            var pathAndQuery = Uri.UnescapeDataString(context.Request.RawUrl!);
            using var reader = new StreamReader(context.Request.InputStream);
            Requests.Enqueue((pathAndQuery, await reader.ReadToEndAsync()));

            var response = Encoding.UTF8.GetBytes(getResponse(pathAndQuery));
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(response);
            context.Response.Close();
        }
    }

    private static int GetFreePort()
    {
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        return ((IPEndPoint)reservation.LocalEndpoint).Port;
    }
}
