using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Installation;
using MeowChan.PluginSdk;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class PluginProbeOperationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyRoutedSourcesCanStartProbesAndStaleResultsStayCleared(bool mixed) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            string folder = Directory.CreateDirectory(Path.Combine(profile.Path, "plugins")).FullName;
            await File.WriteAllTextAsync(Path.Combine(folder, "probe.cs"), "// fixture");
            PluginInstallationInventory inventory = new();
            string key = Assert.Single((await inventory.ScanAsync(folder)).Candidates).CandidateId;
            await using Fixture fixture = new(mixed);
            int starts = 0;
            using PluginsPage page = new();
            page.Attach(new(new PluginProfileStore(profile.Path), fixture, inventory, folder,
                (_, _) => Task.FromResult(fixture.Description),
                (_, _, _) => { starts++; return Task.FromResult<IPluginWorkerClient>(fixture); }, PluginProbe.ReadAsync));
            page.SetFilter(SourcesPluginsFilter.AllPlugins);
            await page.RefreshAsync();
            page.Select(key);
            await page.BuildAndTestAsync();
            Assert.Equal(1, starts);
            Button probe = page.FindControl<Button>("PluginProbe")!;
            Assert.Equal(mixed, probe.IsEnabled);
            if (!mixed) Assert.Equal(Texts.T("plugins.reason.noProbeRoutes"), AutomationProperties.GetHelpText(probe));
            TextBox url = page.FindControl<TextBox>("PluginProbeUrl")!;
            TextBox output = page.FindControl<TextBox>("PluginProbeResult")!;
            TextBlock status = page.FindControl<TextBlock>("PluginTestStatus")!;
            TextBlock error = page.FindControl<TextBlock>("PluginPageError")!;
            url.Text = "https://example.test/g/thread/42";
            await page.ProbeAsync();
            if (!mixed)
            {
                Assert.Equal(1, starts);
                return;
            }

            Assert.Equal(2, starts);
            Assert.Equal(Texts.T("plugins.unchanged"), output.Text);
            url.Text = "https://foreign.test/g/thread/42";
            await page.ProbeAsync();
            Assert.Equal(2, starts);
            Texts.SetLanguage("de");
            BooruComponentDispatcher.DrainJobs();
            Assert.Equal(Texts.T("plugins.invalidUrl"), error.Text);
            Assert.Empty(output.Text!);
            Assert.Empty(status.Text!);

            url.Text = "https://example.test/g/thread/fail";
            await page.ProbeAsync();
            Assert.Equal(Texts.T("plugins.error.probe"), error.Text);
            Assert.Empty(status.Text!);
            url.Text = "https://example.test/g/thread/42";
            await page.ProbeAsync();
            Assert.NotEmpty(output.Text!);
            url.Text = "https://example.test/g/thread/wait";
            Task pending = page.ProbeAsync();
            Assert.Equal(Texts.T("plugins.probing"), status.Text);
            Assert.Empty(output.Text!);
            page.FindControl<Button>("PluginCancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            fixture.Late.SetException(new IOException("late failure"));
            await pending;
            Texts.SetLanguage("en");
            BooruComponentDispatcher.DrainJobs();
            Assert.Equal(Texts.T("plugins.cancelled"), status.Text);
            Assert.True(string.IsNullOrEmpty(error.Text));
            Assert.Empty(output.Text!);
        });

    private sealed class Fixture(bool mixed) : IPluginCompilationService, IPluginWorkerClient
    {
        private static readonly SourceDescription Search = new("search", "Search", new("https://search.test/"),
            SourceCapabilities.PostSearch, [], [new("search.test", HttpHostPurpose.Metadata)], new("1", []));
        private static readonly SourceDescription Threads = new("threads", "Threads", new("https://example.test/"),
            SourceCapabilities.ThreadRead, [new(SourceResourceKind.Thread, "example.test", "/{board}/thread/{thread}", IsCanonical: true)],
            [new("example.test", HttpHostPurpose.Metadata)], new("1", []));
        public PluginDescription Description { get; } = new("test.probe", "Probe", "1.0.0", SdkContract.Version,
            "Probe fixture", mixed ? [Search, Threads] : [Search], [], new("1", []), []);
        public TaskCompletionSource<ThreadReadResult> Late { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ThreadReadResult> ReadThreadAsync(ThreadReadRequest request, PluginOperationContext operation, CancellationToken cancellationToken) =>
            request.Thread.ThreadId switch
            {
                "fail" => throw new IOException("worker failed"),
                "wait" => Late.Task,
                _ => Task.FromResult<ThreadReadResult>(new ThreadUnchanged(request.Thread, new()))
            };
        public Task<PluginBuildResult> BuildAsync(string sourcePath, IReadOnlyList<PluginResourceInput>? resources, CancellationToken cancellationToken) =>
            Task.FromResult(new PluginBuildResult(PluginBuildStatus.Success,
                new("compile", "execution", sourcePath + ".dll", "assembly", "sdk", "compiler", []), false, null, null, []));
        public Task<IReadOnlyList<FieldValidationError>> ValidateSettingsAsync(SettingsValidationRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FieldValidationError>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public PluginWorkerIdentity Identity => throw new NotSupportedException();
        public PluginWorkerSnapshot Snapshot => throw new NotSupportedException();
        public Task RetryAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CatalogReadResult> ReadCatalogAsync(CatalogReadRequest request, PluginOperationContext operation, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ImageFilterResult> EvaluateAsync(ImageFilterRequest request, PluginOperationContext operation, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PluginArtifact?> FindArtifactAsync(string executionRevision, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PluginCacheCleanupResult> CleanupAsync(IReadOnlySet<string> retainedExecutionRevisions, IReadOnlySet<string> retainedCompilationFingerprints, TimeSpan minimumAge, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
