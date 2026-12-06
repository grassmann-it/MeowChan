using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
public sealed class BooruAccountsPanelUxTests : IDisposable
{
    public BooruAccountsPanelUxTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void BooruAccountsPanelMasksOnlyApiKeysExplainsDisabledActionsAndSavesOnEnter() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using StubHttpHandler handler = new();
        using HttpClient transport = new(handler, disposeHandler: false);

        Uri helpUri = new("https://danbooru.donmai.us/profile");
        var danbooruDescriptor = new BooruAccountDescriptor(BooruAccountAccess.Optional, BooruAccountScheme.Basic,
            [new("login", BooruAccountFieldKind.LoginName, "Username", true), new("key", BooruAccountFieldKind.ApiKey, "API key", true)],
            BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher,
            helpUri);
        var danbooruSource = new SourceDescription("danbooru", "Danbooru", new Uri("https://danbooru.donmai.us/"),
            SourceCapabilities.PostSearch, [], [new("danbooru.donmai.us", HttpHostPurpose.Metadata)], new("1", []))
            { Account = danbooruDescriptor };

        var gelbooruDescriptor = new BooruAccountDescriptor(BooruAccountAccess.Required, BooruAccountScheme.Query,
            [new("api_key", BooruAccountFieldKind.ApiKey, "API key", true, "api_key"),
             new("user_id", BooruAccountFieldKind.UserId, "User ID", true, "user_id")],
            BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher,
            new Uri("https://gelbooru.com/index.php?page=account&s=options"));
        var gelbooruSource = new SourceDescription("gelbooru", "Gelbooru", new Uri("https://gelbooru.com/"),
            SourceCapabilities.PostSearch, [], [new("gelbooru.com", HttpHostPurpose.Metadata)], new("1", []))
            { Account = gelbooruDescriptor };

        BooruAccountScope danbooruScope = BooruAccountScope.Create("meowchan.official.danbooru", "revision",
            danbooruSource.SourceId, "default", danbooruSource.BaseUri);
        BooruAccountScope gelbooruScope = BooruAccountScope.Create("meowchan.official.gelbooru", "revision",
            gelbooruSource.SourceId, "default", gelbooruSource.BaseUri);
        BooruAccountBinding accounts = new(lease, new InMemoryAccountStore());
        using BooruHostHttp http = new(transport, new RequestPolicyState(), [danbooruSource, gelbooruSource]);
        var danbooruServices = new BooruHostServices(new UnusedServices(), http, accounts, _ => danbooruScope);
        var gelbooruServices = new BooruHostServices(new UnusedServices(), http, accounts, _ => gelbooruScope);

        using BooruAccountsPanel panel = new();
        Window window = new() { Content = panel, Width = 760, Height = 560 };
        window.Show();
        try
        {
            panel.ShowSources([
                new(danbooruSource, danbooruDescriptor, danbooruScope, accounts, danbooruServices),
                new(gelbooruSource, gelbooruDescriptor, gelbooruScope, accounts, gelbooruServices)
            ]);
            window.UpdateLayout();

            TextBox login = ById<TextBox>(panel, "BooruAccountField-login");
            TextBox key = ById<TextBox>(panel, "BooruAccountField-key");
            Assert.Equal('\0', login.PasswordChar);
            Assert.True(login.IsUndoEnabled);
            Assert.Equal('●', key.PasswordChar);
            Assert.False(key.IsUndoEnabled);

            Button save = ById<Button>(panel, "BooruAccountSave");
            Button test = ById<Button>(panel, "BooruAccountTest");
            Button grant = ById<Button>(panel, "BooruAccountGrant");
            Button grantWatcher = ById<Button>(panel, "BooruAccountGrantWatcher");
            Button revoke = ById<Button>(panel, "BooruAccountRevoke");
            Button help = ById<Button>(panel, "BooruAccountHelp");

            Assert.Contains("primary", save.Classes);
            Assert.Contains("subtle", revoke.Classes);
            Assert.Equal(helpUri.AbsoluteUri, ToolTip.GetTip(help));
            WrapPanel actions = Assert.Single(panel.Children.OfType<WrapPanel>());
            Assert.Contains("workspace-toolbar", actions.Classes);
            Assert.All(actions.Children.OfType<Button>(), button => Assert.Equal(default, button.Margin));

            Assert.True(ToolTip.GetShowOnDisabled(test));
            Assert.True(ToolTip.GetShowOnDisabled(grant));
            Assert.True(ToolTip.GetShowOnDisabled(grantWatcher));

            await BooruTestSupport.WaitAsync(
                () => Equals(ToolTip.GetTip(test), Texts.T("booru.accounts.requiredMissing")),
                "anonymous disabled tooltips");
            Assert.False(test.IsEnabled);
            Assert.False(grant.IsEnabled);
            Assert.False(grantWatcher.IsEnabled);
            Assert.Equal(Texts.T("booru.accounts.requiredMissing"), ToolTip.GetTip(grant));
            Assert.Equal(Texts.T("booru.accounts.requiredMissing"), ToolTip.GetTip(grantWatcher));

            // Pressing Enter with missing required fields surfaces the validation error in workspace-error styling.
            login.Text = "test-user";
            PressEnter(login, KeyModifiers.Control);
            Assert.DoesNotContain(panel.Children.OfType<TextBlock>(),
                block => block.Classes.Contains("workspace-error") && block.IsVisible);

            PressEnter(login);
            await BooruTestSupport.WaitAsync(
                () => save.IsEnabled && panel.Children.OfType<TextBlock>()
                    .Any(block => block.IsVisible && block.Text == Texts.T("booru.accounts.invalidFields")),
                "invalid fields error feedback");
            TextBlock feedback = Assert.Single(panel.Children.OfType<TextBlock>(),
                block => block.Text == Texts.T("booru.accounts.invalidFields"));
            Assert.Contains("workspace-error", feedback.Classes);

            // Completing the required fields and pressing Enter saves the account.
            key.Text = "valid-api-key-123";
            PressEnter(key);
            await BooruTestSupport.WaitAsync(() => save.IsEnabled && test.IsEnabled && !feedback.IsVisible, "account saved on Enter");
            Assert.DoesNotContain("workspace-error", feedback.Classes);
            Assert.Null(ToolTip.GetTip(test));
            Assert.Equal(Texts.T("booru.accounts.saved"), ToolTip.GetTip(grant));
            Assert.Equal(Texts.T("booru.accounts.saved"), ToolTip.GetTip(grantWatcher));

            // Granting foreground access disables the button and explains why via ShowOnDisabled tooltip.
            Click(grant);
            await BooruTestSupport.WaitAsync(() => HasOwnedWindow(window, "BooruAccountConsent"), "foreground consent dialog");
            Click(ById<Button>(OwnedWindow(window, "BooruAccountConsent"), "BooruAccountConsent.accept"));
            await BooruTestSupport.WaitAsync(
                () => save.IsEnabled && !grant.IsEnabled && grantWatcher.IsEnabled
                    && Equals(ToolTip.GetTip(grant), Texts.T("booru.accounts.foregroundOn")),
                "foreground granted tooltip");
            Assert.Null(ToolTip.GetTip(grantWatcher));

            // Granting watcher access disables the watcher button and shows watcherOn in its tooltip.
            Click(grantWatcher);
            await BooruTestSupport.WaitAsync(() => HasOwnedWindow(window, "BooruAccountConsent"), "watcher consent dialog");
            Click(ById<Button>(OwnedWindow(window, "BooruAccountConsent"), "BooruAccountConsent.accept"));
            await BooruTestSupport.WaitAsync(
                () => save.IsEnabled && !grantWatcher.IsEnabled
                    && Equals(ToolTip.GetTip(grantWatcher), Texts.T("booru.accounts.watcherOn")),
                "watcher granted tooltip");

            // Switching language refreshes disabled tooltips cleanly.
            Texts.SetLanguage("de");
            panel.RefreshText();
            Assert.Equal(Texts.T("booru.accounts.foregroundOn"), ToolTip.GetTip(grant));
            Assert.Equal(Texts.T("booru.accounts.watcherOn"), ToolTip.GetTip(grantWatcher));

            // Switching to a Gelbooru-style source keeps User ID in plaintext with undo enabled and masks only API key.
            panel.FocusSource(gelbooruScope);
            window.UpdateLayout();
            TextBox gelbooruKey = ById<TextBox>(panel, "BooruAccountField-api_key");
            TextBox gelbooruUserId = ById<TextBox>(panel, "BooruAccountField-user_id");
            Assert.Equal('●', gelbooruKey.PasswordChar);
            Assert.False(gelbooruKey.IsUndoEnabled);
            Assert.Equal('\0', gelbooruUserId.PasswordChar);
            Assert.True(gelbooruUserId.IsUndoEnabled);
            Assert.Equal("https://gelbooru.com/index.php?page=account&s=options", ToolTip.GetTip(help));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DanbooruUserAgentPanelTrimsInputSubmitsOnEnterShowsActiveUserIdAndSeparatesTopBorder() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        DanbooruUserAgentPreference preference = new(lease, new object());
        using DanbooruUserAgentPanel panel = new(preference);

        Assert.Equal(new Thickness(0, 1, 0, 0), panel.BorderThickness);
        Assert.Equal(new Thickness(0, WorkspaceMetrics.Space12, 0, 0), panel.Padding);

        Window window = new() { Content = panel, Width = 760, Height = 360 };
        window.Show();
        try
        {
            window.UpdateLayout();
            TextBox input = ById<TextBox>(panel, "DanbooruUserAgentId");
            TextBlock status = ById<TextBlock>(panel, "DanbooruUserAgentStatus");
            Button disable = ById<Button>(panel, "DanbooruUserAgentDisable");
            TextBlock feedback = Assert.Single(panel.GetLogicalDescendants().OfType<TextBlock>(),
                block => block.Classes.Contains("workspace-error"));
            Assert.False(feedback.IsVisible);
            Assert.Equal(Texts.T("booru.accounts.uaOff"), status.Text);

            // Invalid input via Enter shows workspace-error feedback without opening consent.
            input.Text = " 00 ";
            PressEnter(input);
            await BooruTestSupport.WaitAsync(
                () => feedback.IsVisible && feedback.Text == Texts.T("booru.accounts.uaInvalid"),
                "invalid user id error");
            Assert.Empty(window.OwnedWindows);

            // Pasted ID with surrounding whitespace is trimmed and accepted via Enter.
            input.Text = " 42 ";
            PressEnter(input, KeyModifiers.Control);
            Assert.Empty(window.OwnedWindows);

            PressEnter(input);
            await BooruTestSupport.WaitAsync(() => HasOwnedWindow(window, "DanbooruUserAgentConsent"), "user-agent consent dialog");
            Window consent = OwnedWindow(window, "DanbooruUserAgentConsent");
            string prompt = ById<TextBlock>(consent, "DanbooruUserAgentConsent.message").Text!;
            Assert.Equal(Texts.T("booru.accounts.uaConfirm", "42", BooruUserAgent.DanbooruMetadataHost), prompt);
            Click(ById<Button>(consent, "DanbooruUserAgentConsent.accept"));

            await BooruTestSupport.WaitAsync(() => preference.UserId == "42" && disable.IsVisible, "enabled user-agent ID");
            Assert.False(feedback.IsVisible);
            Assert.Equal(Texts.T("booru.accounts.uaOn") + " (" + Texts.T("booru.accounts.userId") + ": 42)", status.Text);

            Texts.SetLanguage("de");
            panel.RefreshText();
            Assert.Equal(Texts.T("booru.accounts.uaOn") + " (" + Texts.T("booru.accounts.userId") + ": 42)", status.Text);
            Assert.Contains("Benutzer-ID: 42", status.Text, StringComparison.Ordinal);

            Click(disable);
            Assert.Null(preference.UserId);
            Assert.Equal(Texts.T("booru.accounts.uaOff"), status.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ReusedAccountAndUserAgentLocalizationKeysExistInAllBundledLanguages()
    {
        string[] keys =
        [
            "booru.accounts.foregroundOn",
            "booru.accounts.watcherOn",
            "booru.accounts.saved",
            "booru.accounts.requiredMissing",
            "booru.accounts.invalidFields",
            "booru.accounts.uaOn",
            "booru.accounts.uaOff",
            "booru.accounts.uaInvalid",
            "booru.accounts.userId"
        ];
        string[] languages = new[] { "en", "de" }.Concat(Texts.BundledPackCodes()).ToArray();
        Assert.Equal(12, languages.Length);
        foreach (string code in languages)
        {
            Texts.SetLanguage(code);
            foreach (string key in keys)
            {
                string value = Texts.T(key);
                Assert.True(value != key && !string.IsNullOrWhiteSpace(value), code + ": missing " + key);
            }
        }
    }

    private static bool HasOwnedWindow(Window owner, string automationId) =>
        owner.OwnedWindows.Any(child => AutomationProperties.GetAutomationId(child) == automationId);

    private static Window OwnedWindow(Window owner, string automationId) =>
        Assert.Single(owner.OwnedWindows, child => AutomationProperties.GetAutomationId(child) == automationId);

    private static T ById<T>(Control root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PressEnter(Control control, KeyModifiers modifiers = KeyModifiers.None) =>
        control.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Source = control,
            Key = Key.Enter,
            KeyModifiers = modifiers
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

    private sealed class InMemoryAccountStore : IBooruSecretStore
    {
        private readonly ConcurrentDictionary<string, byte[]> _secrets = new();

        public SecretStoreStatus Write(string target, byte[] secret, CancellationToken cancellationToken)
        {
            _secrets[target] = secret.ToArray();
            return SecretStoreStatus.Available;
        }

        public SecretStoreRead Read(string target, CancellationToken cancellationToken) =>
            _secrets.TryGetValue(target, out byte[]? secret)
                ? new(SecretStoreStatus.Available, secret.ToArray())
                : new(SecretStoreStatus.Missing);

        public SecretStoreStatus Delete(string target, CancellationToken cancellationToken) =>
            _secrets.TryRemove(target, out _) ? SecretStoreStatus.Available : SecretStoreStatus.Missing;
    }
}
