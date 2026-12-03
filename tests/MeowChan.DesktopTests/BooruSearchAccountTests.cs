using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;
using MeowChan.Secrets;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruSearchAccountTests : IDisposable
{
    public void Dispose() => Texts.SetLanguage("en");

    [Fact]
    public void SearchFailureOffersOnlyTheExactLocalAccountAndHttpFailuresStillOfferRetry() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.SetLanguage("de");
        BooruWorkbenchServices other = Source("danbooru", "Danbooru");
        BooruWorkbenchServices gel = Source("gelbooru", "Gelbooru");
        var gelAccount = Account(gel);
        BooruAccountManagement[] accounts = [Account(other), gelAccount];
        using BooruPage page = new(other, [other, gel]);
        BooruWorkbenchView view = page.View;
        var opened = new List<BooruAccountScope>();
        Func<bool>? pendingReveal = null;
        view.ResolveSearchAccount = state => BooruAccountManagement.ResolveForegroundScope(state, page.Model.Sources, accounts);
        view.OpenSearchAccount = (scope, stillRequested) =>
        {
            opened.Add(scope);
            pendingReveal = stillRequested;
        };
        Window window = new() { Content = page, Width = 1200, Height = 800 };
        window.Show();
        try
        {
            window.PlatformImpl!.Activated?.Invoke();
            FailSearch(gel, "account_required");
            Assert.True(view.TryShowQueryInNewTab("cat", gel.Search));
            BooruComponentDispatcher.Wait(view.SubmitSearchAsync());
            Dispatcher.UIThread.RunJobs();
            int gelTab = view.SearchTabs.ActiveId!.Value;

            var status = view.SearchRepairForTests;
            Button manage = SearchAccountButton(view);
            Assert.Equal("Gelbooru · Konto erforderlich", status.Text.Text);
            Assert.Equal("Konto verwalten", manage.Content);
            Assert.Equal("Konto für Gelbooru verwalten", AutomationProperties.GetName(manage));
            Assert.True(manage.IsEffectivelyVisible && manage.Focusable && manage.IsTabStop);
            Assert.False(status.Retry.IsVisible);
            Assert.Empty(opened);

            manage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(gelAccount.Scope, Assert.Single(opened));
            Assert.True(pendingReveal!());
            Assert.Single(((FakeBooruSearchPort)gel.Search).Searches); // Opening a local page does not retry.

            // A revoked scope retires an already-rendered action as well as a queued reveal.
            accounts = [Account(other)];
            Assert.False(pendingReveal!());
            manage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(opened);
            accounts = [Account(other), gelAccount];

            // HTTP errors do not become account errors even when that source has a matching account.
            FailSearch(other, "http-status", 523);
            Assert.True(view.TryShowQueryInNewTab("dog", other.Search));
            BooruComponentDispatcher.Wait(view.SubmitSearchAsync());
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("HTTP 523", status.Text.Text);
            Assert.DoesNotContain("diagnostic text", status.Text.Text);
            Assert.False(manage.IsVisible);
            Assert.True(status.Retry.IsVisible);
            Assert.Equal("Erneut suchen", status.Retry.Content);
            status.Retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { ("dog", 1), ("dog", 1) }, ((FakeBooruSearchPort)other.Search).Searches);
            Assert.False(pendingReveal!()); // The scope exists again, but the originating tab was left.

            accounts = [Account(other)];
            Assert.True(view.SearchTabs.Select(gelTab));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Gelbooru · Konto erforderlich", status.Text.Text);
            Assert.False(manage.IsVisible);
            Assert.False(status.Retry.IsVisible);
            Assert.Single(opened);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void AnExecutedPostOffersItsInstanceInLocalSettingsWithoutResubmitting() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        MissingSecrets secrets = new();
        BooruAccountBinding binding = new(lease, secrets);
        BooruWorkbenchServices site = Source("gelbooru", "Gelbooru East", "east");
        BooruWorkbenchServices sibling = Source("gelbooru", "Gelbooru West", "west");
        var exact = Account(site, BooruAccountOperations.ReadPost, binding: binding);
        var other = Account(sibling, BooruAccountOperations.ReadPost, binding: binding);
        BooruAccountManagement[] accounts = [other, exact];
        using BooruPage page = new(site, [site, sibling]);
        using SettingsEditor settings = new(new Config()) { IsAvailable = true };
        settings.SetBooruAccountsSource(() => accounts, null);
        Grid settingsSurface = new();
        settingsSurface.Children.AddRange([page, settings]);
        settings.IsVisible = false;
        Window window = new() { Content = settingsSurface, Width = 1200, Height = 800 };
        BooruWorkbenchView view = page.View;
        view.ResolveSearchAccount = state => BooruAccountManagement.ResolveForegroundScope(state, page.Model.Sources, accounts);
        view.OpenSearchAccount = (scope, stillRequested) =>
        {
            Assert.Equal(exact.Scope, scope);
            page.IsVisible = false;
            settings.IsVisible = true;
            Assert.True(stillRequested());
            settings.RevealBooruAccount(scope);
        };
        var postPort = (FakeBooruSearchPort)site.Search;
        postPort.OnPost = (id, _) => Task.FromResult(BooruSdkMapper.Map(
            new BooruPostFailure(new(site.Search.ProviderId, id), new FailureDetail("account_required", "diagnostic text"))));
        window.Show();
        try
        {
            window.PlatformImpl!.Activated?.Invoke();
            Assert.True(BooruComponentDispatcher.Wait(view.OpenExactInputAsync(site.Search, BooruInputMode.Post, "103")));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal<BooruPostKey?>(new BooruPostKey(site.Search.ProviderId, site.Search.InstanceId, "103"),
                page.Model.Search.View.ExecutedPostIdentity);
            Button manage = SearchAccountButton(view);
            Assert.True(manage.IsEffectivelyVisible);
            Assert.False(view.SearchRepairForTests.Retry.IsVisible);

            manage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ComboBox selected = Assert.Single(settings.GetLogicalDescendants().OfType<ComboBox>(),
                control => AutomationProperties.GetAutomationId(control) == "BooruAccountSource");
            Assert.True(selected.IsEffectivelyVisible);
            Assert.Equal("Gelbooru East · east.fixture.invalid", selected.SelectedItem?.ToString());
            Assert.Equal("103", Assert.Single(postPort.PostReads));
            Assert.Empty(postPort.Searches);
            Assert.Empty(((FakeBooruSearchPort)sibling.Search).PostReads);
            Assert.Equal(0, secrets.MutationAttempts);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(BooruAccountOperations.Search, false, true)]
    [InlineData(BooruAccountOperations.Search, true, false)]
    [InlineData(BooruAccountOperations.ReadPost, true, true)]
    [InlineData(BooruAccountOperations.Watcher, false, false)]
    public void AccountRouteRequiresTheRegisteredOwnerSourceInstanceAndExecutedOperation(
        BooruAccountOperations operations, bool executedPost, bool supported)
    {
        BooruWorkbenchServices gel = Source("gelbooru", "Gelbooru");
        BooruSearchView failure = new(gel.Search.ProviderId, gel.Search.ProviderName,
            executedPost ? BooruInputMode.Tags : BooruInputMode.Post, "", new(BooruInputKind.Empty),
            BooruSearchStatus.Failed, executedPost ? null : "cat", executedPost ? "42" : null, 1, true,
            [], null, "account_required", null);
        var account = Account(gel, operations);
        var otherAccounts = new[]
        {
            Account(gel, owner: "fixture.other-owner"),
            Account(gel, instance: "other"),
            Account(Source("danbooru", "Danbooru"))
        };

        Assert.False(failure.CanRetry);
        Assert.Null(BooruAccountManagement.ResolveForegroundScope(failure, [gel], otherAccounts));
        Assert.Null(BooruAccountManagement.ResolveForegroundScope(failure, [], [account]));
        Assert.Equal(supported ? account.Scope : null,
            BooruAccountManagement.ResolveForegroundScope(failure, [gel], [.. otherAccounts, account]));
    }

    [Fact]
    public void AServerFailureStaysHttpEvenWithAConflictingAccountCode()
    {
        var result = BooruSdkMapper.Map(new BooruPostFailure(new("gelbooru", "103"),
            new FailureDetail("account_required", "diagnostic text", 523)));
        Assert.Equal((BooruCallStatus.Failed, "http-523", (int?)523), (result.Status, result.Code, result.HttpStatus));
    }

    private static Button SearchAccountButton(BooruWorkbenchView view) =>
        Assert.Single(view.SearchContent.GetLogicalDescendants().OfType<Button>(), button =>
            AutomationProperties.GetAutomationId(button) == BooruWorkbenchView.ManageSearchAccountName);

    private static BooruWorkbenchServices Source(string sourceId, string name, string instance = BooruPostKey.DefaultInstance)
    {
        BooruUiHarness harness = new();
        FakeBooruSearchPort port = new() { ProviderId = sourceId, ProviderName = name, InstanceId = instance };
        return new(port, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { PluginId = "fixture.owner" };
    }

    private static BooruAccountManagement Account(BooruWorkbenchServices source,
        BooruAccountOperations operations = BooruAccountOperations.Search, string? owner = null, string? instance = null,
        BooruAccountBinding? binding = null)
    {
        instance ??= source.Search.InstanceId;
        Uri origin = new($"https://{instance}.fixture.invalid/");
        var scope = BooruAccountScope.Create(owner ?? source.PluginId!, "rev1", source.Search.ProviderId,
            instance, origin);
        BooruAccountDescriptor descriptor = new(BooruAccountAccess.Required, BooruAccountScheme.Query,
            [new BooruAccountField("api_key", BooruAccountFieldKind.ApiKey, "API key", Required: true, QueryParameter: "api_key")], operations);
        SourceDescription description = new(source.Search.ProviderId, source.Search.ProviderName, origin,
            SourceCapabilities.PostSearch, [], [], new SettingsSchema("1", [])) { Account = descriptor };
        return new(description, descriptor, scope, binding!, null!);
    }

    private sealed class MissingSecrets : IBooruSecretStore
    {
        private int _mutationAttempts;
        internal int MutationAttempts => Volatile.Read(ref _mutationAttempts);

        public SecretStoreRead Read(string target, CancellationToken cancellationToken) => new(SecretStoreStatus.Missing);
        public SecretStoreStatus Write(string target, byte[] secret, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _mutationAttempts);
            return SecretStoreStatus.Disabled;
        }

        public SecretStoreStatus Delete(string target, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _mutationAttempts);
            return SecretStoreStatus.Disabled;
        }
    }

    private static void FailSearch(BooruWorkbenchServices source, string code, int? http = null) =>
        ((FakeBooruSearchPort)source.Search).OnSearch = (_, _, _) => Task.FromResult(
            BooruSdkMapper.Map(new BooruSearchFailure(source.Search.ProviderId, new FailureDetail(code, "diagnostic text", http))));
}
