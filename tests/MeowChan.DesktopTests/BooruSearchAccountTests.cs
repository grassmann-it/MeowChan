using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class BooruSearchAccountTests
{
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
            Button manage = Assert.Single(view.SearchContent.GetLogicalDescendants().OfType<Button>(), button =>
                AutomationProperties.GetAutomationId(button) == BooruWorkbenchView.ManageSearchAccountName);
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
            Assert.Equal("Erneut versuchen", status.Retry.Content);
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

    private static BooruWorkbenchServices Source(string sourceId, string name)
    {
        BooruUiHarness harness = new();
        FakeBooruSearchPort port = new() { ProviderId = sourceId, ProviderName = name };
        return new(port, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { PluginId = "fixture.owner" };
    }

    private static BooruAccountManagement Account(BooruWorkbenchServices source,
        BooruAccountOperations operations = BooruAccountOperations.Search, string? owner = null, string? instance = null)
    {
        var scope = BooruAccountScope.Create(owner ?? source.PluginId!, "rev1", source.Search.ProviderId,
            instance ?? BooruPostKey.DefaultInstance, new Uri("https://fixture.invalid/"));
        // This is only registered metadata. No secret store, account values or provider services are used.
        return new(null!, new(BooruAccountAccess.Required, BooruAccountScheme.Basic, [], operations), scope, null!, null!);
    }

    private static void FailSearch(BooruWorkbenchServices source, string code, int? http = null) =>
        ((FakeBooruSearchPort)source.Search).OnSearch = (_, _, _) => Task.FromResult(
            BooruSdkMapper.Map(new BooruSearchFailure(source.Search.ProviderId, new FailureDetail(code, "diagnostic text", http))));
}
