using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal sealed class UrlLaunch(UrlCommand[] commands, bool json, bool status, string? error)
{
    internal static UrlLaunch? Parse(string[] args)
    {
        bool json = args.Contains("--json", StringComparer.Ordinal);
        string[] operands = args.Where(arg => arg != "--json").ToArray();
        if (operands.Length == 0) return null;
        bool command = UrlCommandParser.TryAction(operands[0], out UrlAction action);
        bool link = !command && operands.Any(UrlCommandParser.IsSchemeArgument);
        bool status = operands[0] == "status";
        if (!link && !status && !command) return null;
        if (args.Length - operands.Length > 1) return new([], json, status, "usage");
        if (status) return new([], json, true, json && operands.Length == 1 ? null : "usage");
        if (link)
        {
            if (operands.Length != 1) return new([], json, false, "usage");
            UrlCommandParser.TryParseLaunchLink(operands[0], UrlCommandLimits.Maximum, out UrlCommand[] parsed, out string? problem);
            return new(parsed, json, false, problem);
        }
        if (operands.Length < 2 || action == UrlAction.Open && operands.Length != 2 ||
            operands.Skip(1).Any(arg => arg.StartsWith("--", StringComparison.Ordinal)))
            return new([], json, false, "usage");
        if (operands.Length - 1 > UrlCommandLimits.Maximum.Count) return new([], json, false, "tooManyUrls");
        return new(operands.Skip(1).Select(url => new UrlCommand(action, url)).ToArray(), json, false, null);
    }

    internal static bool TryReportJsonUsage(string[] args)
    {
        if (!args.Contains("--json", StringComparer.Ordinal)) return false;
        string? verb = Array.Find(args, arg => arg == "status" || UrlCommandParser.TryAction(arg, out _) ||
            UrlCommandParser.IsSchemeArgument(arg));
        if (verb == null) return false;
        var invalid = new UrlLaunch([], json: true, status: verb == "status", error: "usage");
        invalid.Prepare();
        return true;
    }

    internal int? ExitCode { get; private set; }

    internal StartupUrlRequest? Prepare(bool conflictingStartupOptions = false)
    {
        // The Windows desktop apphost is a GUI executable. A terminal launch can use its parent console.
        if (OperatingSystem.IsWindows()) _ = AttachConsole(AttachParentProcess);
        if (error != null || conflictingStartupOptions)
        {
            Finish([], error ?? "usage");
            return null;
        }

        long started = Stopwatch.GetTimestamp();
        using var deadline = new CancellationTokenSource(UrlCommandLimits.Maximum.TimeoutMilliseconds);
        CancellationToken token = deadline.Token;
        try
        {
            return Task.Run(() => PrepareAsync(started, token), token)
                .WaitAsync(token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            Finish(ProfileActivation.Repeat(status ? UrlResult.Unavailable : UrlResult.OutcomeUnknown, Math.Max(1, commands.Length)));
            return null;
        }
    }

    private async Task<StartupUrlRequest?> PrepareAsync(long started, CancellationToken token)
    {
        string working;
        try { working = ProfileUpgrade.WorkingDirectoryFor(Config.GetConfigDirectory()); }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Finish(ProfileActivation.Repeat(UrlResult.Unavailable, Math.Max(1, commands.Length)));
            return null;
        }

        UrlCommandLimits limits = Config.ReadProfileUrlLimits(working);
        token.ThrowIfCancellationRequested();
        if (ProfileActivation.HasContendingLease(working))
        {
            UrlResult[] results = await ProfileActivation.ForwardAsync(working, commands, limits, started, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Finish(results);
            return null;
        }

        token.ThrowIfCancellationRequested();
        if (status)
        {
            Finish([UrlResult.NotRunning]);
            return null;
        }
        if (commands.Length > limits.Count)
        {
            Finish(ProfileActivation.Repeat(UrlResult.TooManyUrls, commands.Length));
            return null;
        }

        var problems = new UrlResult[commands.Length];
        for (int index = 0; index < commands.Length; index++)
            problems[index] = UrlCommandParser.Validate(commands[index].Url, limits) ?? default;
        if (Array.TrueForAll(problems, result => result != default))
        {
            Finish(problems);
            return null;
        }
        return new StartupUrlRequest(commands, results => Finish(results), problems);
    }

    private readonly object _reportLock = new();

    private void Finish(UrlResult[] results, string? problem = null)
    {
        lock (_reportLock)
        {
            if (ExitCode.HasValue) return;
            if (status)
            {
                string state = results.Length == 1 ? Code(results[0]) : "unavailable";
                if (json) Console.WriteLine(JsonSerializer.Serialize(new { schemaVersion = 1, status = state, error = problem }));
                else Console.Error.WriteLine(problem ?? state);
                ExitCode = problem != null ? 2 : results[0] is UrlResult.Unavailable or UrlResult.NotRunning ? 3 : 0;
                return;
            }

            var entries = new List<object>(results.Length);
            for (int index = 0; index < results.Length; index++)
            {
                UrlResult result = results[index];
                bool accepted = IsAccepted(result);
                string action = commands[index].Action == UrlAction.Add ? "add" : "open";
                string code = Code(result);
                if (json) entries.Add(new { index = index + 1, action, accepted, code });
                else Console.WriteLine("{0}\t{1}\t{2}", index + 1, action, code);
            }
            if (json) Console.WriteLine(JsonSerializer.Serialize(new { schemaVersion = 1, results = entries, error = problem }));
            else if (problem != null) Console.Error.WriteLine(problem);
            ExitCode = problem != null ? 2 : results.Any(result => result is UrlResult.Unavailable or UrlResult.OutcomeUnknown or UrlResult.StartupFailed)
                ? 3 : results.All(IsAccepted) ? 0 : 1;
        }
    }

    private static bool IsAccepted(UrlResult result) =>
        result is UrlResult.Added or UrlResult.AlreadyPresent or UrlResult.Opened or UrlResult.Preview;

    private static string Code(UrlResult result) => JsonNamingPolicy.CamelCase.ConvertName(result.ToString());

    private const uint AttachParentProcess = uint.MaxValue;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);
}
