using System.Diagnostics.Tracing;
using MeowChan.Http;
using MeowChan.PluginHost.Secrets;

namespace MeowChan.PluginHost.Http;

/// <summary>Injects at the transport boundary, after the public HTTP event reads the canonical URI.</summary>
internal sealed class BooruCredentialTransport : DelegatingHandler
{
    private static readonly HttpRequestOptionsKey<BooruCredentials> CredentialKey = new("MeowChan.Booru.Credential");

    private BooruCredentialTransport(HttpMessageHandler inner) : base(inner) { }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Each delegating handler owns its inner handler, and failed construction disposes the remaining owner.")]
    internal static HttpClient Create()
    {
        SocketsHttpHandler? sockets = new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ActivityHeadersPropagator = null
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
    }

    internal static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request,
        BooruCredentials credential, CancellationToken token)
    {
        request.Options.Set(CredentialKey, credential);
        return client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Options.TryGetValue(CredentialKey, out BooruCredentials? credential))
            throw new InvalidOperationException("Authenticated Booru transport requires a host credential.");
        ((IDictionary<string, object?>)request.Options).Remove(CredentialKey.Key);
        // The runtime's private verbose network tracing dumps complete requests and responses.
        if (EventSource.GetSources().Any(source => source.Name == "Private.InternalDiagnostics.System.Net.Http" && source.IsEnabled()))
            throw new HttpRequestException("Authenticated Booru transport is unavailable while verbose network tracing is active.");
        request.Headers.ConnectionClose = true;
        return SendAsync(request, credential, base.SendAsync, cancellationToken);
    }

    internal static async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, BooruCredentials? credential,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, CancellationToken token)
    {
        if (credential is null) return await send(request, token).ConfigureAwait(false);
        Uri canonical = request.RequestUri!;
        try
        {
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
}

internal sealed class BooruCredentialRedirectException : Exception;
