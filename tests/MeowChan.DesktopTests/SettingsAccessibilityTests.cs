using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Http;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class SettingsAccessibilityTests : IDisposable
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public SettingsAccessibilityTests()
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
    public void FooterLayoutEditorOrdersRowChildrenToMatchVisualColumnsAndSetsMoveHelpText() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        FooterLayoutEditor editor = new();
        Grid[] rows = editor.Rows.Children.OfType<Grid>().ToArray();
        Assert.NotEmpty(rows);

        foreach (Grid row in rows)
        {
            Assert.Equal(5, row.Children.Count);
            Assert.Equal(0, Grid.GetColumn(row.Children[0]));
            Assert.Equal(1, Grid.GetColumn(row.Children[1]));
            Assert.Equal(2, Grid.GetColumn(row.Children[2]));
            Assert.Equal(3, Grid.GetColumn(row.Children[3]));
            Assert.Equal(4, Grid.GetColumn(row.Children[4]));

            Button up = Assert.IsType<Button>(row.Children[2]);
            Button down = Assert.IsType<Button>(row.Children[3]);
            Assert.IsType<ToggleSwitch>(row.Children[4]);

            string upTip = Assert.IsType<string>(ToolTip.GetTip(up));
            string downTip = Assert.IsType<string>(ToolTip.GetTip(down));
            Assert.Equal(upTip, AutomationProperties.GetHelpText(up));
            Assert.Equal(downTip, AutomationProperties.GetHelpText(down));
        }
    });

    [Fact]
    public void DownloadStorageWindowNamesPrivateDestinationAndLinksHints() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string destination = Path.Combine(Path.GetTempPath(), "meowchan-a11y-storage");
        using DownloadStorageWindow dialog = new(destination, null, () => Task.CompletedTask);

        CheckBox privateDestination = Assert.Single(dialog.GetLogicalDescendants().OfType<CheckBox>(),
            control => AutomationProperties.GetAutomationId(control) == "DownloadStoragePrivateDestination");
        RadioButton newOnly = Assert.Single(dialog.GetLogicalDescendants().OfType<RadioButton>(),
            control => AutomationProperties.GetAutomationId(control) == "DownloadStorageNewOnly");

        Assert.Equal(Texts.T("downloadStorage.privateDestination"), AutomationProperties.GetName(privateDestination));
        Assert.Equal(Texts.T("downloadStorage.privateHint"), AutomationProperties.GetHelpText(privateDestination));
        Assert.Equal(Texts.T("downloadStorage.newOnlyHint"), AutomationProperties.GetHelpText(newOnly));
    });

    [Fact]
    public void DanbooruUserAgentPanelExposesHintAsInputHelpText() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        using var lease = MeowChan.Persistence.ProfileLease.Acquire(folder.Path);
        lease.Admission.CompleteStartup();
        DanbooruUserAgentPreference preference = new(lease, new object());
        using DanbooruUserAgentPanel panel = new(preference);

        TextBox input = Assert.Single(panel.GetLogicalDescendants().OfType<TextBox>(),
            control => AutomationProperties.GetAutomationId(control) == "DanbooruUserAgentId");
        Assert.Equal(Texts.T("booru.accounts.userId"), AutomationProperties.GetName(input));
        Assert.Equal(Texts.T("booru.accounts.uaHint", BooruUserAgent.DanbooruMetadataHost),
            AutomationProperties.GetHelpText(input));
    });

    [Fact]
    public void SettingsErrorDetailsAndAccountFolderPanelsWireAccessibleMetadata()
    {
        XDocument settings = XDocument.Load(Root("Desktop/Views/Settings/SettingsEditor.axaml"));
        XElement errorExpander = Assert.Single(settings.Descendants(A + "Expander"),
            el => (string?)el.Attribute(X + "Name") == "SettingsErrorDetails");
        XElement errorBox = Assert.Single(errorExpander.Descendants(A + "TextBox"));
        Assert.Equal("{Binding ErrorDetailsLabel}", (string?)errorBox.Attribute("AutomationProperties.Name"));

        string accounts = File.ReadAllText(Root("Desktop/Views/Settings/BooruAccountsPanel.cs"));
        Assert.Contains("AutomationProperties.SetLabeledBy(input, label);", accounts);

        string folders = File.ReadAllText(Root("Desktop/Views/Settings/FolderSourcesPanel.cs"));
        Assert.Contains("AutomationProperties.SetLiveSetting(_blocked, AutomationLiveSetting.Assertive);", folders);
        Assert.Contains("AutomationProperties.SetHelpText(yes, askText);", folders);
        Assert.Contains("AutomationProperties.SetHelpText(no, askText);", folders);
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
