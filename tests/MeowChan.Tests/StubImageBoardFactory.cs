namespace MeowChan.Tests;

internal static class StubImageBoardFactory
{
    public static StubImageBoard Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response)
    {
#pragma warning disable CA2000 // The board's HttpClient takes ownership on success. The finally disposes the handler on failure.
        DelegateHandler? handler = new(response);
#pragma warning restore CA2000
        try
        {
            StubImageBoard board = new(handler);
            handler = null;
            return board;
        }
        finally { handler?.Dispose(); }
    }
}
