using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using Microsoft.Win32.SafeHandles;
using Serilog;

namespace MeowChan.Desktop;

/// <summary>Same-user IPC for the window holding a profile lease.</summary>
internal sealed class ProfileActivation : IDisposable
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const byte Activate = 1;
    private const byte Acknowledged = 2;
    private readonly NamedPipeServerStream _pipe;
    private volatile bool _disposed;

    private ProfileActivation(string name, Func<CancellationToken, Task<bool>> activate,
        Func<UrlCommandLimits>? limits, Func<UrlCommand[], CancellationToken, Task<UrlResult[]>>? dispatch)
    {
        _pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options | PipeOptions.FirstPipeInstance);
        try
        {
            // In .NET 10 CurrentUserOnly checks peer credentials but does not set the filesystem mode.
            // Use the existing socket path so old launchers can still activate this instance.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(UnixSocketPath(name), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            OpenActions.Start(() => ListenAsync(activate, limits, dispatch), "profile.activation.listen");
        }
        catch
        {
            _pipe.Dispose();
            throw;
        }
    }

    internal static ProfileActivation? TryListen(string workingProfile, Func<CancellationToken, Task<bool>> activate,
        Func<UrlCommandLimits>? limits = null, Func<UrlCommand[], CancellationToken, Task<UrlResult[]>>? dispatch = null)
    {
        try { return new(PipeName(workingProfile), activate, limits, dispatch); }
        catch (Exception error) when (IsUnavailable(error))
        {
            Log.Debug(error, "Could not open the profile activation channel.");
            return null;
        }
    }

    internal static string? ResolveStartupWorkingProfile()
    {
        try { return ProfileUpgrade.WorkingDirectoryFor(Config.GetConfigDirectory()); }
        catch (Exception error) when (IsUnavailable(error)) { return null; }
    }

    internal static bool HasContendingLease(string workingProfile)
    {
        try
        {
            // This read-only probe of the existing lock neither creates a file nor opens a profile for writing.
            using FileStream? probe = ProfileLease.LockUpgradeSource(workingProfile);
            return false;
        }
        catch (IOException error) when (ProfileLease.IsLockConflict(error)) { return true; }
        catch (Exception error) when (IsUnavailable(error)) { return false; }
    }

    /// <summary>
    /// The whole launcher handoff (profile lookup, lease probe, settings read and the pipe exchange) shares one
    /// budget that starts at the call. Synchronous profile access that hangs cannot be cancelled, so it runs off
    /// the caller's thread and the caller stops waiting when the budget is gone.
    /// </summary>
    internal static (bool Contended, bool Activated) TryHandOff()
    {
        long started = Stopwatch.GetTimestamp();
        Task<(bool, bool)> work = Task.Run(async () =>
        {
            if (ResolveStartupWorkingProfile() is not { } working || !HasContendingLease(working)) return (false, false);
            return (true, await TryActivateAsync(working, started).ConfigureAwait(false));
        });
        try { return work.WaitAsync(TimeSpan.FromMilliseconds(Config.ProfileActivationTimeoutMillisecondsMaximum)).GetAwaiter().GetResult(); }
        catch (TimeoutException) { return (true, false); }
        catch (Exception error) when (IsUnavailable(error)) { return (false, false); }
    }

    internal static Task<bool> TryActivateAsync(string workingProfile) => TryActivateAsync(workingProfile, Stopwatch.GetTimestamp());

    /// <param name="startedTimestamp">A <see cref="Stopwatch.GetTimestamp"/> value from when the overall attempt began.</param>
    internal static async Task<bool> TryActivateAsync(string workingProfile, long startedTimestamp)
    {
        TimeSpan remaining = Config.ReadProfileActivationTimeout(workingProfile) - Stopwatch.GetElapsedTime(startedTimestamp);
        if (remaining <= TimeSpan.Zero) return false;
        using CancellationTokenSource deadline = new(remaining);
        CancellationToken token = deadline.Token;
        try
        {
            using NamedPipeClientStream pipe = new(".", PipeName(workingProfile), PipeDirection.InOut, Options);
            await pipe.ConnectAsync(token).ConfigureAwait(false);
            AllowForegroundActivation(pipe);
            await pipe.WriteAsync(new byte[] { Activate }, token).ConfigureAwait(false);
            byte[] reply = new byte[1];
            return await pipe.ReadAsync(reply, token).ConfigureAwait(false) == 1 && reply[0] == Acknowledged;
        }
        catch (Exception error) when (IsUnavailable(error) || error is OperationCanceledException or TimeoutException)
        {
            return false;
        }
    }

    internal static async Task<UrlResult[]> ForwardAsync(string workingProfile, UrlCommand[] commands,
        UrlCommandLimits limits, long startedTimestamp, CancellationToken cancellation = default)
    {
        if (commands.Length == 0)
            return await ExchangeAsync(workingProfile, commands, limits, startedTimestamp, cancellation).ConfigureAwait(false);
        return await DispatchValidatedAsync(commands, limits, cancellation,
            (validated, token) => ExchangeAsync(workingProfile, validated, limits, startedTimestamp, token)).ConfigureAwait(false);
    }

    // Validation is also at the receiving boundary. The socket can be used without the launcher.
    internal static async Task<UrlResult[]> DispatchValidatedAsync(UrlCommand[] commands, UrlCommandLimits limits,
        CancellationToken token, Func<UrlCommand[], CancellationToken, Task<UrlResult[]>> dispatch)
    {
        if (commands.Length > limits.Count) return Repeat(UrlResult.TooManyUrls, commands.Length);
        if (commands.Length == 0) return await dispatch(commands, token).ConfigureAwait(false);
        var results = new UrlResult[commands.Length];
        var valid = new List<UrlCommand>();
        var positions = new List<int>();
        for (int index = 0; index < commands.Length; index++)
        {
            if (UrlCommandParser.Validate(commands[index].Url, limits) is { } problem)
                results[index] = problem;
            else
            {
                valid.Add(commands[index]);
                positions.Add(index);
            }
        }
        if (valid.Count > 0)
        {
            UrlResult[] received = await dispatch(valid.ToArray(), token).ConfigureAwait(false);
            for (int index = 0; index < received.Length; index++) results[positions[index]] = received[index];
        }
        return results;
    }

    private static async Task<UrlResult[]> ExchangeAsync(string workingProfile, UrlCommand[] commands,
        UrlCommandLimits limits, long startedTimestamp, CancellationToken cancellation)
    {
        int count = Math.Max(1, commands.Length);
        TimeSpan remaining = TimeSpan.FromMilliseconds(limits.TimeoutMilliseconds) - Stopwatch.GetElapsedTime(startedTimestamp);
        if (remaining <= TimeSpan.Zero) return Repeat(UrlResult.Unavailable, count);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(remaining);
        CancellationToken token = deadline.Token;
        bool sending = false;
        try
        {
            using NamedPipeClientStream pipe = new(".", PipeName(workingProfile), PipeDirection.InOut, Options);
            await pipe.ConnectAsync(token).ConfigureAwait(false);
            if (commands.Length != 0) AllowForegroundActivation(pipe);
            string? scheme = commands.Length == 0 ? null : commands[0].Scheme;
            byte marker = scheme != null ? UrlCommandProtocol.NamedSchemeRequest :
                commands.Length > 0 && commands[0].FromScheme ? UrlCommandProtocol.SchemeRequest : UrlCommandProtocol.Request;
            await pipe.WriteAsync(new byte[] { marker }, token).ConfigureAwait(false);
            byte[] handshake = new byte[1];
            if (await pipe.ReadAsync(handshake, token).ConfigureAwait(false) != 1 || handshake[0] != UrlCommandProtocol.Supported)
                return Repeat(UrlResult.Unavailable, count);
            if (scheme != null)
            {
                byte[] name = Encoding.ASCII.GetBytes(scheme);
                await pipe.WriteAsync(new byte[] { checked((byte)name.Length) }, token).ConfigureAwait(false);
                await pipe.WriteAsync(name, token).ConfigureAwait(false);
            }
            sending = true;
            await UrlCommandProtocol.WriteRequestAsync(pipe, commands, token).ConfigureAwait(false);
            if (scheme != null)
            {
                await pipe.ReadExactlyAsync(handshake, token).ConfigureAwait(false);
                if ((UrlAction)handshake[0] is not (UrlAction.Open or UrlAction.Add)) return Repeat(UrlResult.OutcomeUnknown, count);
                commands[0].Action = (UrlAction)handshake[0];
            }
            return await UrlCommandProtocol.ReadReplyAsync(pipe, count, token).ConfigureAwait(false)
                ?? Repeat(commands.Length == 0 ? UrlResult.Unavailable : UrlResult.OutcomeUnknown, count);
        }
        catch (Exception error) when (IsUnavailable(error) || error is OperationCanceledException or TimeoutException)
        {
            return Repeat(sending && commands.Length != 0 ? UrlResult.OutcomeUnknown : UrlResult.Unavailable, count);
        }
    }

    private async Task ListenAsync(Func<CancellationToken, Task<bool>> activate, Func<UrlCommandLimits>? limits,
        Func<UrlCommand[], CancellationToken, Task<UrlResult[]>>? dispatch)
    {
        try
        {
            byte[] request = new byte[1];
            byte[] reply = [Acknowledged];
            while (!_disposed)
            {
                try { await _pipe.WaitForConnectionAsync().ConfigureAwait(false); }
                catch (UnauthorizedAccessException) when (!_disposed)
                {
                    // A rejected peer leaves the pipe disconnected and ready to accept the next client.
                    continue;
                }
                try
                {
                    long connected = Stopwatch.GetTimestamp();
                    // A client must identify the protocol within the legacy activation budget.
                    using CancellationTokenSource deadline = new(Config.ProfileActivationTimeoutMillisecondsMaximum);
                    CancellationToken token = deadline.Token;
                    if (await _pipe.ReadAsync(request, token).ConfigureAwait(false) != 1 || _disposed) continue;
                    if (request[0] == Activate && await activate(token).ConfigureAwait(false))
                        await _pipe.WriteAsync(reply, token).ConfigureAwait(false);
                    else if (request[0] is UrlCommandProtocol.Request or UrlCommandProtocol.SchemeRequest or UrlCommandProtocol.NamedSchemeRequest && limits != null && dispatch != null)
                    {
                        UrlCommandLimits current = limits();
                        TimeSpan remaining = TimeSpan.FromMilliseconds(current.TimeoutMilliseconds) - Stopwatch.GetElapsedTime(connected);
                        if (remaining <= TimeSpan.Zero) continue;
                        deadline.CancelAfter(remaining);
                        await _pipe.WriteAsync(new byte[] { UrlCommandProtocol.Supported }, token).ConfigureAwait(false);
                        string? scheme = null;
                        if (request[0] == UrlCommandProtocol.NamedSchemeRequest)
                        {
                            scheme = await UrlCommandProtocol.ReadSchemeAsync(_pipe, token).ConfigureAwait(false);
                            if (scheme == null) continue;
                        }
                        if (await UrlCommandProtocol.ReadRequestAsync(_pipe, token, request[0] != UrlCommandProtocol.Request, scheme)
                            .ConfigureAwait(false) is { } commands)
                        {
                            UrlResult[] result = await DispatchValidatedAsync(commands, current, token, dispatch)
                                .WaitAsync(token).ConfigureAwait(false);
                            if (scheme != null)
                                await _pipe.WriteAsync(new byte[] { (byte)commands[0].Action }, token).ConfigureAwait(false);
                            await UrlCommandProtocol.WriteReplyAsync(_pipe, result, token).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Log.Debug(error, "A profile activation request failed.");
                }
                finally
                {
                    if (!_disposed)
                    {
                        try { _pipe.Disconnect(); }
                        catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException) { }
                    }
                }
            }
        }
        catch (Exception error)
        {
            if (!_disposed) Log.Debug(error, "The profile activation listener stopped.");
        }
    }

    internal static UrlResult[] Repeat(UrlResult code, int count)
    {
        var results = new UrlResult[count];
        Array.Fill(results, code);
        return results;
    }

    internal static string SocketPath(string workingProfile) => UnixSocketPath(PipeName(workingProfile));

    private static string UnixSocketPath(string name) => Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + name);

    private static void AllowForegroundActivation(NamedPipeClientStream pipe)
    {
        // The launcher can pass its foreground permission to the window owner on Windows.
        if (OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint owner))
            _ = AllowSetForegroundWindow(owner);
    }

    private static string PipeName(string workingProfile)
    {
        // A published upgrade and an explicit path to its working copy must target the same owner.
        // Use the actual directory identity (not the display name or spelling) and keep the Unix socket name short.
        using SafeFileHandle directory = ProfileDirectoryIdentity.OpenDirectory(workingProfile);
        string key = Environment.UserName + ":" + ProfileDirectoryIdentity.Capture(directory).RelocationToken;
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return "mca1-" + Convert.ToHexString(digest.AsSpan(0, 10));
    }

    private static bool IsUnavailable(Exception error) => error is IOException or UnauthorizedAccessException or
        ArgumentException or InvalidDataException or InvalidOperationException or NotSupportedException;

    public void Dispose()
    {
        _disposed = true;
        _pipe.Dispose();
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
