namespace MeowChan.Tests;

internal static class StubImageBoardFactory
{
    public static StubImageBoard Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response)
        => new(response);
}
