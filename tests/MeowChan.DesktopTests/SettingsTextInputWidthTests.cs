using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Http;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Secrets;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsTextInputWidthTests
{
    [Theory]
    [InlineData("en", 1920, 1040)]
    [InlineData("de", 1380, 860)]
    [InlineData("ru", 960, 700)]
    [InlineData("en", 360, 700)]
    public void FormTextInputsKeepReadableMinimumWidthWithoutExceedingCeilingOrColumn(string language, int width, int height) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            string previous = Texts.Language;
            Texts.Initialize();
            Texts.SetLanguage(language);
            Config config = new()
            {
                DownloadPath = profile.Path,
                WorkspaceMode = "Advanced",
                MascotLicense = string.Empty,
                ExportFilenameTemplate = string.Empty,
                SystemNotifyDownloads = true,
                SystemNotificationQuietHoursEnabled = true
            };
            using SettingsEditor editor = new(config, _ => throw new InvalidOperationException("Layout check must not save."))
            {
                IsAvailable = true
            };
            Window window = new() { Width = width, Height = height, Content = editor };
            try
            {
                window.Show();
                ContextGestures.Settle(window);

                Grid content = editor.FindControl<Grid>("SettingsContentLayout")!;
                double contentWidth = content.Bounds.Width;
                double expectedMin = Math.Min(320, contentWidth);

                // Interface: empty MascotLicenseInput must not collapse to ~26 DIP.
                TextBox license = editor.FindControl<TextBox>("MascotLicenseInput")!;
                OpenTopics(license, expectClosed: true);
                AssertFieldWidth(license, expectedMin, contentWidth, "MascotLicenseInput");
                license.Text = new string('L', 180);
                ContextGestures.Settle(window);
                AssertFieldWidth(license, expectedMin, contentWidth, "MascotLicenseInput(long)");

                // Reading & media: BooruTabTitleFormatInput & BooruTabSourcePrefixInput + 120 DIP NumericUpDown contract.
                editor.SelectCategory("settings.reading-media");
                editor.FindControl<Expander>("SettingsReadingMediaGroup")!.IsExpanded = true;
                ContextGestures.Settle(window);

                TextBox titleFormat = editor.FindControl<TextBox>("BooruTabTitleFormatInput")!;
                TextBox sourcePrefix = editor.FindControl<TextBox>("BooruTabSourcePrefixInput")!;
                OpenTopics(titleFormat, expectClosed: true);
                titleFormat.Text = string.Empty;
                sourcePrefix.Text = string.Empty;
                ContextGestures.Settle(window);
                AssertFieldWidth(titleFormat, expectedMin, contentWidth, "BooruTabTitleFormatInput(empty)");
                AssertFieldWidth(sourcePrefix, expectedMin, contentWidth, "BooruTabSourcePrefixInput(empty)");

                NumericUpDown readerFont = editor.FindControl<NumericUpDown>("ReaderFontDipInput")!;
                Assert.Equal(120d, readerFont.Bounds.Width, precision: 1);

                // Downloads: ExportFilenameTemplateInput (empty and long) + 120 DIP BandwidthInput.
                editor.SelectCategory("settings.downloads");
                ContextGestures.Settle(window);
                TextBox exportTemplate = editor.FindControl<TextBox>("ExportFilenameTemplateInput")!;
                OpenTopics(exportTemplate, expectClosed: true);
                AssertFieldWidth(exportTemplate, expectedMin, contentWidth, "ExportFilenameTemplateInput(empty)");
                exportTemplate.Text = "{source}_{board}_{thread}_{post}_{hash}.{ext}";
                ContextGestures.Settle(window);
                AssertFieldWidth(exportTemplate, expectedMin, contentWidth, "ExportFilenameTemplateInput(long)");
                Assert.Equal(120d, editor.FindControl<NumericUpDown>("BandwidthInput")!.Bounds.Width, precision: 1);

                // Notifications: Quiet hours time inputs + localized validation error wrapping inside column.
                editor.SelectCategory("settings.notifications");
                editor.FindControl<Expander>("SettingsSystemNotificationsGroup")!.IsExpanded = true;
                ContextGestures.Settle(window);
                TextBox quietStart = editor.FindControl<TextBox>("SystemNotificationQuietHoursStartInput")!;
                TextBox quietEnd = editor.FindControl<TextBox>("SystemNotificationQuietHoursEndInput")!;
                OpenTopics(quietStart, expectClosed: true);
                AssertFieldWidth(quietStart, expectedMin, contentWidth, "SystemNotificationQuietHoursStartInput");
                AssertFieldWidth(quietEnd, expectedMin, contentWidth, "SystemNotificationQuietHoursEndInput");
                quietStart.Text = "99:99";
                quietEnd.Text = "bad";
                ContextGestures.Settle(window);
                AssertErrorFitsInColumn(editor.FindControl<TextBlock>("SystemNotificationQuietHoursStartInputError")!, quietStart);
                AssertErrorFitsInColumn(editor.FindControl<TextBlock>("SystemNotificationQuietHoursEndInputError")!, quietEnd);

                // Work views: WorkViewOverviewTextFilter keeps MinWidth = 0.
                editor.SelectCategory("settings.workviews");
                ContextGestures.Settle(window);
                TextBox overviewFilter = Assert.Single(editor.GetVisualDescendants().OfType<TextBox>(),
                    control => control.Name == "WorkViewOverviewTextFilter");
                Assert.Equal(0d, overviewFilter.MinWidth);

                void OpenTopics(Control control, bool expectClosed)
                {
                    Expander[] groups = control.GetLogicalAncestors().OfType<Expander>().Reverse().ToArray();
                    if (expectClosed) Assert.Contains(groups, group => !group.IsExpanded);
                    foreach (Expander group in groups) group.IsExpanded = true;
                    ContextGestures.Settle(window);
                }

                void AssertFieldWidth(TextBox box, double minExpected, double maxColumn, string label)
                {
                    Assert.True(box.IsEffectivelyVisible, label);
                    double actual = box.Bounds.Width;
                    Grid? row = box.GetLogicalAncestors().OfType<Grid>()
                        .FirstOrDefault(candidate => candidate.Classes.Contains("settings-row"));
                    double usable = row == null ? maxColumn : row.ColumnDefinitions[1].Width.Value > 0
                        ? row.ColumnDefinitions[1].Width.Value : row.Bounds.Width;
                    double upper = Math.Min(400, usable);
                    minExpected = Math.Min(minExpected, usable);
                    Assert.InRange(actual, minExpected - 1, upper + 1);
                    Rect boxRect = Box(box);
                    Rect hostRect = Box(content);
                    Assert.True(boxRect.Left >= hostRect.Left - 1 && boxRect.Right <= hostRect.Right + 1,
                        $"{language} {width}x{height} {label}: {boxRect} exceeds content {hostRect}");
                }

                void AssertErrorFitsInColumn(TextBlock error, TextBox box)
                {
                    Assert.True(error.IsEffectivelyVisible);
                    Assert.False(string.IsNullOrWhiteSpace(error.Text));
                    Rect errorRect = Box(error);
                    Rect parentRect = Box(Assert.IsType<StackPanel>(box.Parent));
                    Assert.True(errorRect.Width > 0 && errorRect.Height > 0);
                    Assert.True(errorRect.Left >= parentRect.Left - 1 && errorRect.Right <= parentRect.Right + 1,
                        $"{language} {width}x{height}: error {errorRect} overflows column {parentRect}");
                    Assert.All(error.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
                }

                Rect Box(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
            }
            finally
            {
                window.Close();
                Texts.SetLanguage(previous);
            }
        });

    [Theory]
    [InlineData("en", 960, 700)]
    [InlineData("de", 960, 700)]
    [InlineData("ru", 960, 700)]
    [InlineData("de", 512, 700)]
    [InlineData("ru", 512, 700)]
    [InlineData("de", 1440, 860)]
    [InlineData("ru", 1440, 860)]
    [InlineData("en", 1920, 1040)]
    public void YtDlpPathAndBrowseButtonStayInsideColumnWithoutOverlapOrDeadGap(
        string language, int width, int height) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            string previous = Texts.Language;
            Texts.Initialize();
            Texts.SetLanguage(language);
            Config config = new()
            {
                DownloadPath = profile.Path,
                WorkspaceMode = "Advanced"
            };
            using SettingsEditor editor = new(config, _ => throw new InvalidOperationException("Layout check must not save."))
            {
                IsAvailable = true
            };
            Window window = new() { Width = width, Height = height, Content = editor };
            try
            {
                window.Show();
                editor.SelectCategory("settings.worker-budgets");
                TextBox pathInput = editor.FindControl<TextBox>("YtDlpExecutablePathInput")!;
                foreach (Expander expander in pathInput.GetLogicalAncestors().OfType<Expander>())
                    expander.IsExpanded = true;
                ContextGestures.Settle(window);

                Button browse = editor.FindControl<Button>("YtDlpExecutablePathBrowseButton")!;
                Grid rowGrid = Assert.IsType<Grid>(pathInput.Parent);
                Assert.True(pathInput.IsEffectivelyVisible && browse.IsEffectivelyVisible);

                Rect inputRect = Box(pathInput);
                Rect browseRect = Box(browse);
                Rect rowRect = Box(rowGrid);
                Rect contentRect = Box(editor.FindControl<Grid>("SettingsContentLayout")!);

                Assert.True(inputRect.Width >= 160 && inputRect.Width <= 400 + 1,
                    $"{language} {width}x{height}: yt-dlp input width {inputRect.Width} out of range (row width {rowRect.Width}).");
                Assert.InRange(browseRect.Left - inputRect.Right, WorkspaceMetrics.Space8 - 1, WorkspaceMetrics.Space8 + 1);
                Assert.True(browseRect.Right <= rowRect.Right + 1,
                    $"{language} {width}x{height}: browse {browseRect} overflows row {rowRect}.");
                Assert.True(browseRect.Right <= contentRect.Right + 1,
                    $"{language} {width}x{height}: browse {browseRect} overflows content {contentRect}.");

                TextBlock buttonLabel = Assert.Single(browse.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text));
                Assert.All(buttonLabel.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));

                Rect Box(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
            }
            finally
            {
                window.Close();
                Texts.SetLanguage(previous);
            }
        });

    [Theory]
    [InlineData(1920)]
    [InlineData(1380)]
    [InlineData(500)]
    public void BooruAccountsAndDanbooruUserAgentTextInputsStayWithinBounds(int width) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            using StubHttpHandler handler = new();
            using HttpClient transport = new(handler, disposeHandler: false);

            var descriptor = new BooruAccountDescriptor(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
                [new("login", BooruAccountFieldKind.LoginName, "Username", true), new("key", BooruAccountFieldKind.ApiKey, "API key", true)],
                BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher,
                new Uri("https://danbooru.donmai.us/profile"));
            var source = new SourceDescription("danbooru", "Danbooru", new Uri("https://danbooru.donmai.us/"),
                SourceCapabilities.PostSearch, [], [new("danbooru.donmai.us", HttpHostPurpose.Metadata)], new("1", []))
                { Account = descriptor };
            BooruAccountScope scope = BooruAccountScope.Create("meowchan.official.danbooru", "revision",
                source.SourceId, "default", source.BaseUri);
            BooruAccountBinding accounts = new(lease, new NoOpSecretStore());
            using BooruHostHttp http = new(transport, new RequestPolicyState(), [source]);
            var services = new BooruHostServices(new UnusedServices(), http, accounts, _ => scope);

            using SettingsEditor editor = new(new Config { DownloadPath = profile.Path }) { IsAvailable = true };
            editor.DanbooruUserAgent = new DanbooruUserAgentPreference(lease, new object());
            editor.SetBooruAccountsSource(() => [new(source, descriptor, scope, accounts, services)], null);
            Window window = new() { Content = editor, Width = width, Height = 850 };
            try
            {
                window.Show();
                editor.SelectCategory("settings.booru-accounts");
                ContextGestures.Settle(window);

                Grid content = editor.FindControl<Grid>("SettingsContentLayout")!;
                TextBox login = ById<TextBox>(editor, "BooruAccountField-login");
                TextBox key = ById<TextBox>(editor, "BooruAccountField-key");
                Expander danbooru = editor.FindControl<Expander>("SettingsDanbooruAgentTopic")!;
                Assert.True(danbooru.IsVisible);
                Assert.False(danbooru.IsExpanded);
                danbooru.IsExpanded = true;
                ContextGestures.Settle(window);
                TextBox userAgent = ById<TextBox>(editor, "DanbooruUserAgentId");
                Button enable = ById<Button>(editor, "DanbooruUserAgentEnable");

                Assert.InRange(login.Bounds.Width, 320 - 1, 400 + 1);
                Assert.InRange(key.Bounds.Width, 320 - 1, 400 + 1);
                Assert.InRange(userAgent.Bounds.Width, Math.Min(320, content.Bounds.Width) - 1, 400 + 1);
                Assert.InRange(enable.Bounds.Width - userAgent.Bounds.Width, -1, 1);
                Assert.True(login.Bounds.Width <= content.Bounds.Width + 1);
                Assert.True(userAgent.Bounds.Width <= content.Bounds.Width + 1);
            }
            finally { window.Close(); }

            static T ById<T>(Control root, string id) where T : Control =>
                Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);
        });

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedServices : IPluginHostServices
    {
        public Task<ImageAssetChunk> ReadImageAsync(string assetToken, long offset, int count, PluginOperationContext operation,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoOpSecretStore : IBooruSecretStore
    {
        public SecretStoreStatus Write(string target, byte[] secret, CancellationToken cancellationToken) => SecretStoreStatus.Available;
        public SecretStoreRead Read(string target, CancellationToken cancellationToken) => new(SecretStoreStatus.Missing);
        public SecretStoreStatus Delete(string target, CancellationToken cancellationToken) => SecretStoreStatus.Available;
    }
}
