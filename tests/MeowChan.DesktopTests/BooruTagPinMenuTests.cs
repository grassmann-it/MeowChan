using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruTagPinMenuTests
{
    [Fact]
    public void TagChipMenuPinsTagShowsConfirmationAndRespectsLimitAndPrivacy() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            BooruSearchMemoryStore store = new(lease);
            BooruUiHarness harness = new();
            harness.Previews.OnPreview = _ => null;
            BooruSearchMemoryScope scope = new(harness.Search.ProviderId, harness.Search.InstanceId);

            using BooruWorkbenchModel model = new(harness.Services);
            using BooruWorkbenchView view = new(model, ownsModel: false);

            ContextMenuModel withoutStore = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu("blue_eyes")).ToModel();
            Assert.DoesNotContain(withoutStore.Entries, entry => entry.Id == BooruWorkbenchView.MenuTagPin);

            bool isPrivate = false;
            view.AttachSearchMemory(store);
            model.Search.SearchMemoryIsPrivate = () => isPrivate;

            TextBlock note = view.GetLogicalDescendants().OfType<TextBlock>()
                .Single(control => AutomationProperties.GetAutomationId(control) == BooruWorkbenchView.LinkNoteName);

            ContextMenuModel menu = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu("blue_eyes")).ToModel();
            Assert.Empty(menu.OversizedSections);
            ContextMenuEntry pin = Assert.Single(menu.Entries, entry => entry.Id == BooruWorkbenchView.MenuTagPin);
            Assert.Equal(Texts.T("booru.searchMemory.pin"), pin.Label);
            Assert.Equal("tag", pin.Icon);
            Assert.True(pin.Available);

            pin.Invoke!();

            string expectedPinnedNote = Texts.T("booru.searchMemory.pinned", "blue_eyes");
            await BooruTestSupport.WaitAsync(() => note.IsVisible && note.Text == expectedPinnedNote, "the pinned tag note");
            Assert.DoesNotContain("workspace-error", note.Classes);
            Assert.Contains("blue_eyes", await store.ReadAsync(scope, pins: true));

            for (int i = 1; i < BooruSearchMemoryLimits.DefaultPins; i++)
                await store.PinAsync(scope, "tag_" + i);

            ContextMenuModel fullMenu = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu("extra_tag")).ToModel();
            ContextMenuEntry fullPin = Assert.Single(fullMenu.Entries, entry => entry.Id == BooruWorkbenchView.MenuTagPin);
            fullPin.Invoke!();

            string expectedLimitNote = Texts.T("booru.searchMemory.pinLimit", BooruSearchMemoryLimits.DefaultPins);
            await BooruTestSupport.WaitAsync(
                () => note.IsVisible && note.Text == expectedLimitNote && note.Classes.Contains("workspace-error"),
                "the pin limit note");
            string[] stored = await store.ReadAsync(scope, pins: true);
            Assert.Equal(BooruSearchMemoryLimits.DefaultPins, stored.Length);
            Assert.DoesNotContain("extra_tag", stored);

            isPrivate = true;
            ContextMenuModel privateMenu = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu("cat")).ToModel();
            Assert.DoesNotContain(privateMenu.Entries, entry => entry.Id == BooruWorkbenchView.MenuTagPin);
            Assert.Empty(privateMenu.OversizedSections);

            isPrivate = false;
            foreach (string invalid in new[] { "artist:foo", "-cat", "two tags", string.Empty, "   " })
            {
                ContextMenuModel invalidMenu = Assert.IsType<ContextMenuBuilder>(view.ComposeTagMenu(invalid)).ToModel();
                Assert.DoesNotContain(invalidMenu.Entries, entry => entry.Id == BooruWorkbenchView.MenuTagPin);
            }
        }
        finally
        {
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void PinnedConfirmationExistsInBuiltInCatalogsAndAllBundledLanguagePacks()
    {
        const string key = "booru.searchMemory.pinned";
        Texts.Initialize();
        string previousLanguage = Texts.Language;
        try
        {
            Assert.Empty(Texts.ValidateBuiltInCatalogs());
            string english = BuiltInCatalog.English[key];
            string german = BuiltInCatalog.German[key];
            Assert.False(string.IsNullOrWhiteSpace(english));
            Assert.False(string.IsNullOrWhiteSpace(german));
            Assert.Contains("{0}", english, StringComparison.Ordinal);
            Assert.Contains("{0}", german, StringComparison.Ordinal);
            Assert.NotEqual(english, german);

            foreach (string code in Texts.BundledPackCodes())
            {
                Texts.SetLanguage(code);
                string? localized = Texts.Own(key);
                Assert.False(string.IsNullOrWhiteSpace(localized), $"Missing {key} in {code}");
                Assert.Contains("{0}", localized!, StringComparison.Ordinal);
                Assert.NotEqual(english, localized);
            }
        }
        finally
        {
            Texts.SetLanguage(previousLanguage);
        }
    }
}
