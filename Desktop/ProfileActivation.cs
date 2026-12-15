using System;
using System.IO;
using System.Diagnostics;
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

/// <summary>Local same-user IPC for a single command: bring the window owning this profile forward.</summary>
internal sealed class ProfileActivation : IDisposable
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const byte Activate = 1;
    private const byte Acknowledged = 2;
    private readonly NamedPipeServerStream _pipe;
    private volatile bool _disposed;

    private ProfileActivation(string name, Func<CancellationToken, Task<bool>> activate)
    {
        _pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options | PipeOptions.FirstPipeInstance);
        OpenActions.Start(() => ListenAsync(activate), "profile.activation.listen");
    }

    internal static ProfileActivation? TryListen(string workingProfile, Func<CancellationToken, Task<bool>> activate)
    {
        try { return new(PipeName(workingProfile), activate); }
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
            // Windows can deny a background process foreground focus. The launching process
            // can pass its own foreground permission to this pipe's server, if it has any.
            if (OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint owner))
                _ = AllowSetForegroundWindow(owner);
            await pipe.WriteAsync(new byte[] { Activate }, token).ConfigureAwait(false);
            byte[] reply = new byte[1];
            return await pipe.ReadAsync(reply, token).ConfigureAwait(false) == 1 && reply[0] == Acknowledged;
        }
        catch (Exception error) when (IsUnavailable(error) || error is OperationCanceledException or TimeoutException)
        {
            return false;
        }
    }

    private async Task ListenAsync(Func<CancellationToken, Task<bool>> activate)
    {
        try
        {
            byte[] request = new byte[1];
            byte[] reply = [Acknowledged];
            while (!_disposed)
            {
                await _pipe.WaitForConnectionAsync().ConfigureAwait(false);
                try
                {
                    // A same-user peer that connects but doesn't send a command must not occupy the listener indefinitely.
                    using CancellationTokenSource deadline = new(Config.ProfileActivationTimeoutMillisecondsMaximum);
                    CancellationToken token = deadline.Token;
                    if (await _pipe.ReadAsync(request, token).ConfigureAwait(false) == 1 && request[0] == Activate &&
                        !_disposed && await activate(token).ConfigureAwait(false))
                        await _pipe.WriteAsync(reply, token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // A failing window callback fails only this request; the listener must keep serving later ones.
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
