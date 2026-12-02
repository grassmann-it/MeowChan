namespace MeowChan.Tests;

internal static class StubImageBoardFactory
{
    public static StubImageBoard Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response)
    {
        DelegateHandler? handler = new(response);
        try
        {
            StubImageBoard board = new(handler);
            handler = null;
            return board;
        }
        finally { handler?.Dispose(); }
    }
}
