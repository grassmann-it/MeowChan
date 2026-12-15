using System.Diagnostics.Tracing;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using MeowChan.Http;
using MeowChan.PluginHost.Secrets;

namespace MeowChan.PluginHost.Http;

/// <summary>Keeps the credential out of the request that the runtime can trace.</summary>
internal sealed class BooruCredentialTransport : DelegatingHandler
{
    internal const string HttpDiagnosticsName = "Private.InternalDiagnostics.System.Net.Http";
    private static readonly ConditionalWeakTable<HttpRequestMessage, BooruCredentials> Credentials = new();
    private static EventSource? s_httpDiagnostics;

    private BooruCredentialTransport(HttpMessageHandler inner) : base(inner) { }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Each delegating handler owns its inner handler, and failed construction disposes the remaining owner.")]
    internal static HttpClient Create(bool singleAttempt = false,
        Func<CancellationToken, Task>? beforeConnect = null)
    {
        int attempts = 0;
        SocketsHttpHandler? sockets = new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ActivityHeadersPropagator = null,
            PooledConnectionLifetime = TimeSpan.Zero,
            MaxConnectionsPerServer = singleAttempt ? 1 : int.MaxValue,
            ConnectCallback = ConnectAsync,
            PlaintextStreamFilter = OpenAuthenticatedStreamAsync
        };
        MeteringHandler? metering = null;
        BooruCredentialTransport? credentialHandler = null;
        try
        {
            credentialHandler = new BooruCredentialTransport(sockets);
            sockets = null;
            metering = new MeteringHandler(credentialHandler);
            credentialHandler = null;
            var client = new HttpClient(metering, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            metering = null;
            return client;
        }
        finally
        {
            metering?.Dispose();
            credentialHandler?.Dispose();
            sockets?.Dispose();
        }

        async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
        {
            if (singleAttempt && Interlocked.Exchange(ref attempts, 1) != 0)
                throw new HttpRequestException("The account test already attempted a connection.");
            RejectVerboseTracing();
            if (beforeConnect is not null) await beforeConnect(token).ConfigureAwait(false);
            Stream stream = await ConnectSocketAsync(context.DnsEndPoint, token).ConfigureAwait(false);
            try
            {
                RejectVerboseTracing();
                return stream;
            }
            catch
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The returned NetworkStream owns the socket. The catch disposes it if the handoff fails.")]
    private static async ValueTask<Stream> ConnectSocketAsync(DnsEndPoint endpoint, CancellationToken token)
    {
        Socket socket = new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, token).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "SocketsHttpHandler owns the stream returned by its plaintext filter.")]
    private static ValueTask<Stream> OpenAuthenticatedStreamAsync(SocketsHttpPlaintextStreamFilterContext context,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RejectVerboseTracing();
        if (!Credentials.TryGetValue(context.InitialRequestMessage, out BooruCredentials? credential))
            throw new HttpRequestException("The authenticated connection has no host credential.");
        return ValueTask.FromResult<Stream>(new AuthenticatedStream(context.PlaintextStream, context.InitialRequestMessage.RequestUri!, credential));
    }

    private static void RejectVerboseTracing()
    {
        EventSource? source = s_httpDiagnostics ??= EventSource.GetSources().FirstOrDefault(candidate => candidate.Name == HttpDiagnosticsName);
        if (source?.IsEnabled() == true)
            throw new HttpRequestException("Authenticated Booru transport is unavailable while verbose network tracing is active.");
    }

    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request,
        BooruCredentials credential, CancellationToken token)
    {
        Credentials.Add(request, credential);
        try { return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false); }
        finally { Credentials.Remove(request); }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            RejectVerboseTracing();
            if (!Credentials.TryGetValue(request, out _) || request.Method != HttpMethod.Get || request.Content is not null)
                throw new HttpRequestException("Authenticated Booru transport requires a host credential and a GET without content.");
            request.Version = HttpVersion.Version11;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            request.Headers.ConnectionClose = true;
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception)
        {
            throw new HttpRequestException("Authenticated Booru metadata transport failed.");
        }
    }

    internal static async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, BooruCredentials? credential,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, CancellationToken token)
    {
        if (credential is null) return await send(request, token).ConfigureAwait(false);
        Uri canonical = request.RequestUri!;
        try
        {
            RejectVerboseTracing();
            credential.Apply(request);
            Uri wireUri = request.RequestUri!;
            HttpResponseMessage response = await send(request, token).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri is { } actual && actual != wireUri)
            {
                response.Dispose();
                throw new BooruCredentialRedirectException();
            }
            response.RequestMessage = request;
            return response;
        }
        catch (OperationCanceledException)
        {
            throw new OperationCanceledException(token);
        }
        catch (Exception error) when (error is not BooruCredentialRedirectException)
        {
            throw new HttpRequestException("Authenticated Booru metadata transport failed.");
        }
        finally
        {
            request.RequestUri = canonical;
            request.Headers.Authorization = null;
        }
    }

    // HTTP/1.1 serializes the canonical request line before its headers. Match even a split
    // line before replacing it on the connection. The runtime always sees the canonical GET.
    private sealed class AuthenticatedStream(Stream inner, Uri uri, BooruCredentials credential) : Stream
    {
        private readonly byte[] _requestLine = Encoding.ASCII.GetBytes("GET " + TargetOf(uri) + " HTTP/1.1\r\n");
        private int _matched;
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
            Justification = "The attempt owns the credential for response echo checks. This stream borrows it until the first write.")]
        private BooruCredentials? _credential = credential;

        private static string TargetOf(Uri target) => target.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            RejectVerboseTracing();
            if (_credential is { } current)
            {
                int length = Math.Min(buffer.Length, _requestLine.Length - _matched);
                if (!buffer.Span[..length].SequenceEqual(_requestLine.AsSpan(_matched, length)))
                    throw new IOException("The authenticated HTTP request line was unexpected.");
                _matched += length;
                if (_matched < _requestLine.Length) return;

                _credential = null;
                string target = current.AppendQuery(TargetOf(uri), uri.Query.Length != 0);
                string authentication = current.Basic is { } basic ? "Authorization: Basic " + basic + "\r\n" : "";
                byte[] wireLine = Encoding.ASCII.GetBytes("GET " + target + " HTTP/1.1\r\n" + authentication);
                try
                {
                    RejectVerboseTracing();
                    await inner.WriteAsync(wireLine, cancellationToken).ConfigureAwait(false);
                }
                finally { CryptographicOperations.ZeroMemory(wireLine); }
                buffer = buffer[length..];
            }
            if (!buffer.IsEmpty) await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            RejectVerboseTracing();
            int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            try { RejectVerboseTracing(); }
            catch (HttpRequestException)
            {
                CryptographicOperations.ZeroMemory(buffer.Span[..read]);
                throw;
            }
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override bool CanRead => inner.CanRead;
        public override bool CanWrite => inner.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        protected override void Dispose(bool disposing)
        {
            _credential = null;
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

internal sealed class BooruCredentialRedirectException : Exception;
