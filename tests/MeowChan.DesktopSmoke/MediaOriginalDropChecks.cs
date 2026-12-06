using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Persistence;

namespace MeowChan.DesktopSmoke;

internal static class MediaOriginalDropChecks
{
    private sealed record Ready(int ProcessId, long Handle, int X, int Y);
    private sealed record FileSnapshot(RegularProfileFileIdentity Identity, string Sha256);
    private sealed record Drop(int ProcessId, int Count, string? Path, FileSnapshot? Source, FileSnapshot? Copy, string Effect);

    internal static async Task RunAsync(MainWindow window)
    {
        using MediaNativeInput native = new(window);
        var screen = window.Screens.ScreenFromWindow(window)
            ?? throw new PlatformNotSupportedException("AJ requires a visible desktop screen.");
        var area = screen.WorkingArea;
        window.WindowState = WindowState.Normal;
        window.Position = new PixelPoint(area.X + 16, area.Y + 20);
        window.Width = Math.Min(980, area.Width / screen.Scaling - 245);
        window.Height = Math.Min(720, area.Height / screen.Scaling - 60);
        window.FindControl<Button>("MediaNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => window.MediaPageForTests is { IsEffectivelyVisible: true });
        MediaPage page = window.MediaPageForTests!;
        await page.BuildTask.WaitAsync(TimeSpan.FromSeconds(15));

        var asset = ExifOrientationFixture.Entries[0].Asset;
        MediaLibraryTileView? tile = null;
        await Program.WaitUntilAsync(() => (tile = page.GetVisualDescendants().OfType<MediaLibraryTileView>()
            .SingleOrDefault(view => view.DataContext is MediaLibraryTileRow row
                && row.Entry.Name == asset.OriginalFileName && view.HasThumbnail)) != null);
        Image image = tile!.GetVisualDescendants().OfType<Image>().Single();
        string path = asset.Path;
        FileSnapshot before = Snapshot(path);

        string directory = Directory.CreateTempSubdirectory("meowchan-aj-").FullName;
        try
        {
            Write(directory, "position", new[] { area.Right - (int)(190 * screen.Scaling), area.Y + 60 });
            ProcessStartInfo start = new("dotnet") { UseShellExecute = false };
            start.ArgumentList.Add(typeof(MediaOriginalDropChecks).Assembly.Location);
            start.ArgumentList.Add("--aj-native-receiver");
            start.ArgumentList.Add(directory);
            using Process receiver = Process.Start(start) ?? throw new InvalidOperationException("AJ receiver did not start.");
            try
            {
                await Program.WaitUntilAsync(() => receiver.HasExited || File.Exists(Path.Combine(directory, "ready")));
                if (receiver.HasExited) throw new InvalidOperationException("AJ receiver exited before publishing its window.");
                Ready ready = Read<Ready>(directory, "ready");
                if (ready.ProcessId != receiver.Id || ready.Handle == 0)
                    throw new InvalidOperationException("AJ receiver window identity did not match the child process.");

                window.Activate();
                await Program.WaitUntilAsync(native.OwnerHasInputFocus);
                await native.DragToReceiverAsync(image, new PixelPoint(ready.X, ready.Y), receiver, ready.Handle,
                    () => File.Exists(Path.Combine(directory, "copy-over")));

                await Program.WaitUntilAsync(() => receiver.HasExited || File.Exists(Path.Combine(directory, "drop")));
                if (!File.Exists(Path.Combine(directory, "drop")))
                    throw new InvalidOperationException("AJ receiver exited without a native drop.");
                Drop drop = Read<Drop>(directory, "drop");
                FileSnapshot after = Snapshot(path);
                FileSnapshot copy = Snapshot(Path.Combine(directory, "received-original"));
                bool unchanged = before == after;
                Console.WriteLine("AJ receipt: " + JsonSerializer.Serialize(new
                {
                    Backend = native.Backend, Sender = Environment.ProcessId, Receiver = drop,
                    SourceBefore = before, SourceAfter = after, PersistedCopy = copy, SourceUnchanged = unchanged
                }));
                if (drop.ProcessId != receiver.Id || drop.Count != 1 || drop.Path != path
                    || drop.Source != before || drop.Copy != copy || drop.Effect != "Copy" || !unchanged
                    || copy.Identity.Size != before.Identity.Size || copy.Sha256 != before.Sha256
                    || FileId(copy.Identity) == FileId(before.Identity))
                    throw new InvalidOperationException("AJ receiver did not copy exactly the unchanged profile original into an independent file.");
                File.WriteAllText(Path.Combine(directory, "done"), "");
                await receiver.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
                if (receiver.ExitCode != 0) throw new InvalidOperationException("AJ receiver exit was nonzero.");
            }
            finally
            {
                if (!receiver.HasExited)
                {
                    receiver.Kill();
                    await receiver.WaitForExitAsync();
                }
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    internal static int RunReceiver(string directory)
    {
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)
            || (OperatingSystem.IsLinux()
                ? Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1"
                : Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_NATIVE_ALLOWED") != "1"))
            throw new InvalidOperationException("AJ receiver requires its own temporary directory and a disposable smoke desktop.");
        ReceiverApp.Directory = directory;
        AppBuilder builder = AppBuilder.Configure<ReceiverApp>().UsePlatformDetect();
        if (OperatingSystem.IsLinux())
            builder.With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] });
        return builder.StartWithClassicDesktopLifetime([], ShutdownMode.OnMainWindowClose);
    }

    public sealed class ReceiverApp : Application
    {
        internal static string Directory { get; set; } = null!;

        public override void OnFrameworkInitializationCompleted()
        {
            var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime
                ?? throw new InvalidOperationException("Desktop smoke requires a classic desktop lifetime.");
            int[] position = Read<int[]>(Directory, "position");
            Border surface = new() { Background = Brushes.DarkSlateBlue };
            Window window = new()
            {
                Position = new PixelPoint(position[0], position[1]), Width = 160, Height = 125,
                ShowActivated = false, Topmost = true, Title = "MeowChan AJ receiver",
                Template = new FuncControlTemplate<Window>((_, _) => surface)
            };
            DragDrop.SetAllowDrop(surface, true);
            DragDrop.AddDragOverHandler(surface, (_, e) =>
            {
                e.DragEffects &= DragDropEffects.Copy;
                if (e.DragEffects == DragDropEffects.Copy && !File.Exists(Path.Combine(Directory, "copy-over")))
                    Write(Directory, "copy-over", Environment.ProcessId);
                e.Handled = true;
            });
            DragDrop.AddDropHandler(surface, (_, e) =>
            {
                var files = e.DataTransfer.TryGetFiles() ?? [];
                string? path = files.Length == 1 ? files[0].TryGetLocalPath() : null;
                FileSnapshot? source = null, copy = null;
                if (path != null && IsFixturePath(path) && e.DragEffects == DragDropEffects.Copy)
                {
                    string destination = Path.Combine(Directory, "received-original");
                    using FileStream stream = RegularProfileFile.OpenRead(path);
                    source = Snapshot(path, stream);
                    stream.Position = 0;
                    using (FileStream output = new(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        stream.CopyTo(output);
                    stream.Position = 0;
                    if (source != Snapshot(path, stream))
                        throw new IOException("AJ original changed while the receiver copied it.");
                    copy = Snapshot(destination);
                }
                Write(Directory, "drop", new Drop(Environment.ProcessId, files.Length, path, source, copy, e.DragEffects.ToString()));
                e.Handled = true;
            });
            DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
            window.Opened += (_, _) => timer.Start();
            window.Closed += (_, _) => timer.Stop();
            timer.Tick += (_, _) =>
            {
                if (File.Exists(Path.Combine(Directory, "done")))
                    window.Close();
                else if (!File.Exists(Path.Combine(Directory, "ready")) && surface.Bounds.Width > 0)
                {
                    PixelPoint center = surface.PointToScreen(surface.Bounds.Center);
                    Write(Directory, "ready", new Ready(Environment.ProcessId, window.TryGetPlatformHandle()!.Handle.ToInt64(), center.X, center.Y));
                }
            };
            desktop.MainWindow = window;
            base.OnFrameworkInitializationCompleted();
        }

        private static bool IsFixturePath(string path)
        {
            string? profile = Environment.GetEnvironmentVariable("MEOWCHAN_PROFILE");
            if (profile == null) return false;
            string relative = Path.GetRelativePath(profile, path);
            return relative == Path.Combine("media", "exif", "orientation-6.jpg");
        }
    }

    private static FileSnapshot Snapshot(string path)
    {
        using FileStream stream = RegularProfileFile.OpenRead(path);
        return Snapshot(path, stream);
    }

    private static FileSnapshot Snapshot(string path, FileStream stream)
    {
        RegularProfileFileIdentity identity = RegularProfileFile.TryGetIdentity(stream)
            ?? throw new IOException("AJ requires native file identity from an open regular file.");
        string sha256 = Convert.ToHexString(SHA256.HashData(stream));
        if (RegularProfileFile.TryGetIdentity(stream) != identity || RegularProfileFile.TryGetIdentity(path) != identity)
            throw new IOException("AJ could not bind the measured bytes to the current file path.");
        return new FileSnapshot(identity, sha256);
    }

    private static (long Device, long Inode, long InodeHigh) FileId(RegularProfileFileIdentity identity) =>
        (identity.Device, identity.Inode, identity.InodeHigh);

    private static T Read<T>(string directory, string name) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(directory, name)))!;

    private static void Write<T>(string directory, string name, T value)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
        File.Move(path + ".tmp", path);
    }
}
