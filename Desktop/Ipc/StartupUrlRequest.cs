using System;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Desktop;

internal sealed class StartupUrlRequest(UrlCommand[] commands, Action<UrlResult[]> report, UrlResult[]? problems = null)
{
    private int _taken;
    private int _reported;
    internal UrlCommand? FirstCommand => commands.Length > 0 ? commands[0] : null;

    // The launcher that won the lease keeps its request until startup and first-run setup have settled.
    internal async Task RunAsync(Task<UrlResult?> readiness, Func<UrlCommand[], Task<UrlResult[]>> dispatch)
    {
        if (Interlocked.Exchange(ref _taken, 1) != 0) return;
        try
        {
            if (await readiness is { } problem) Fail(problem);
            else if (Volatile.Read(ref _reported) == 0) Complete(await dispatch(commands));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Fail(UrlResult.Failed);
        }
    }

    internal void Fail(UrlResult reason)
    {
        var results = new UrlResult[commands.Length];
        for (int index = 0; index < results.Length; index++)
            results[index] = problems is not null && problems[index] != default ? problems[index] : reason;
        Complete(results);
    }

    internal void Complete(UrlResult[] results)
    {
        if (Interlocked.Exchange(ref _reported, 1) == 0) report(results);
    }
}
