using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;

namespace Hc2000.App.Network;

/// <summary>An explicit, bounded host check. The selected machine's gateway owns the TCP connections.</summary>
internal static class PackageIndexHttps
{
    internal const string IndexUrl = "https://github.com/mteletin/hc2026/releases/latest/download/INDEX.PKG";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    internal static Task<string> CheckAsync(OutboundGateway gateway,
        Func<CancellationToken, Task<byte[]?>> snapshot, CancellationToken cancellation) =>
        CheckAsync(new Uri(IndexUrl), gateway, snapshot, cancellation);

    internal static async Task<string> CheckAsync(Uri address, OutboundGateway gateway,
        Func<CancellationToken, Task<byte[]?>> snapshot, CancellationToken cancellation,
        SslClientAuthenticationOptions? tls = null)
    {
        if (address.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("HTTPS required.", nameof(address));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(Deadline);
        var connections = new List<OutboundConnection>();
        var finished = false;
        try
        {
            using var handler = new SocketsHttpHandler
            {
                MaxAutomaticRedirections = 4,
                MaxResponseHeadersLength = 16,
                UseCookies = false,
                MaxResponseDrainSize = 0,
                ConnectCallback = async (context, token) =>
                {
                    var endpoint = context.DnsEndPoint;
                    var connection = await gateway.ConnectAsync(endpoint.Host, endpoint.Port,
                        "CP/M package index", Deadline, token).ConfigureAwait(false);
                    if (!connection.Connected) throw new HttpRequestException(connection.Refusal);
                    lock (connections)
                    {
                        if (!finished)
                        {
                            connections.Add(connection);
                            return connection.Stream!;
                        }
                    }
                    connection.Dispose();
                    throw new OperationCanceledException(token);
                },
            };
            if (tls is not null) handler.SslOptions = tls;
            using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            HttpResponseMessage? response = null;
            try
            {
                return await PackageUpdateCheck.RunAsync(async token =>
                {
                    response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                }, snapshot, deadline.Token).ConfigureAwait(false);
            }
            finally { response?.Dispose(); }
        }
        finally
        {
            lock (connections) finished = true;
            foreach (var connection in connections) connection.Dispose();
        }
    }
}
