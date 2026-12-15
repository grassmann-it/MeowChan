using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

/// <summary>
/// R15 modal shell: the platform manners table (button order per platform), the footer in both orders, the shared dialog parts
/// (<see cref="DialogSections"/>), the frame fixes (body inset, bare error text), the structured prompt, the overlay modal card and the
/// central style rules. The table is pure, so every platform is checked on any machine.
/// </summary>
[Collection("Avalonia global state")]
public sealed class PlatformMannersAndModalShellTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    [Theory]
    [InlineData(false, true, null)]
    [InlineData(false, true, "KDE")]
    [InlineData(true, false, null)]
    [InlineData(true, false, "GNOME")]
    [InlineData(false, false, "GNOME")]
    [InlineData(false, false, "ubuntu:GNOME")]
    [InlineData(false, false, "KDE")]
    [InlineData(false, false, "ubuntu:KDE")]
    [InlineData(false, false, "kde")]
    [InlineData(false, false, "X-Cinnamon:KDE:foo")]
    [InlineData(false, false, "KDEPlasma")]
    [InlineData(false, false, null)]
    [InlineData(false, false, "")]
    public void TheDefaultFooterPlacesThePrimaryActionLast(bool windows, bool mac, string? desktop)
    {
        DialogButtonOrder order = PlatformManners.ResolveDialogButtonOrder(windows, mac, desktop);
        Button primary = new(), cancel = new();
        Border footer = DialogFooter.Build(primary, [cancel], order: order);
        WrapPanel actions = Assert.IsType<WrapPanel>(footer.Child);
        Assert.Equal(new Control[] { cancel, primary }, actions.Children.ToArray());
    }

    [Fact]
    public void TheOverrideScopeRestoresThePreviousOrder()
    {
        DialogButtonOrder before = PlatformManners.CurrentDialogButtonOrder;
        using (IDisposable scope = PlatformManners.Override(DialogButtonOrder.PrimaryLeft))
        {
            Assert.Equal(DialogButtonOrder.PrimaryLeft, PlatformManners.CurrentDialogButtonOrder);
            Button primary = new(), cancel = new();
            Assert.Equal(new Control[] { primary, cancel }, DialogFooter.Order(primary, [cancel])); // the default follows the platform
        }
        Assert.Equal(before, PlatformManners.CurrentDialogButtonOrder);
    }

    [Fact]
    public void TheFooterKeepsLeadingActionsLeftAndTabFollowsTheVisualOrderInBothOrders()
    {
        foreach (DialogButtonOrder order in new[] { DialogButtonOrder.PrimaryRight, DialogButtonOrder.PrimaryLeft })
        {
            Button rename = new(), close = new(), save = new();
            Border footer = DialogFooter.Build(save, [close], new TextBlock { Text = "Saved." }, leading: [rename], order: order);
            DialogFooterRow row = Assert.IsType<DialogFooterRow>(footer.Child);
            WrapPanel actions = Assert.IsType<WrapPanel>(row.Children[0]);
            Control[] expected = order == DialogButtonOrder.PrimaryRight ? [close, save] : [save, close];
            Assert.Equal(expected, actions.Children.ToArray());
            // The managing actions are the left group on every platform, outside the primary/secondary swap.
            DockPanel group = Assert.IsType<DockPanel>(row.Children[1]);
            Assert.Equal(new Control[] { rename }, Assert.IsType<WrapPanel>(group.Children[0]).Children.ToArray());
        }
    }

    [Fact]
    public void FillAppliesTheRequestedOrderToo()
    {
        Button close = new(), save = new();
        Border host = new();
        DialogFooter.Fill(host, save, [close], order: DialogButtonOrder.PrimaryLeft);
        Assert.Equal(new Control[] { save, close }, Assert.IsType<WrapPanel>(host.Child).Children.ToArray());
    }

    [Fact]
    public void SectionsBuildSurfacesAndLabelledFieldsFromClassesOnly()
    {
        TextBlock subtitle = DialogSections.Subtitle("Choose what to export.");
        Assert.Contains("dialog-subtitle", subtitle.Classes);
        Assert.Equal(Avalonia.Media.TextWrapping.Wrap, subtitle.TextWrapping);

        Border card = Assert.IsType<Border>(DialogSections.Section("Filters", new TextBlock(), "Narrow the list."));
        Assert.Contains("dialog-section-card", card.Classes);
        StackPanel stack = Assert.IsType<StackPanel>(card.Child);
        Assert.Equal(8, stack.Spacing);
        Assert.Contains("section-title", Assert.IsType<TextBlock>(stack.Children[0]).Classes);
        Assert.Contains("workspace-help", Assert.IsType<TextBlock>(stack.Children[1]).Classes);
        Assert.IsType<StackPanel>(DialogSections.Section(null, new TextBlock(), elevated: false));

        TextBox input = new();
        StackPanel field = DialogSections.Field("Name", input, "Shown in the list.", "NameLabel");
        TextBlock label = Assert.IsType<TextBlock>(field.Children[0]);
        Assert.Contains("workspace-field-label", label.Classes);
        Assert.Equal("NameLabel", AutomationProperties.GetAutomationId(label));
        Assert.Same(label, AutomationProperties.GetLabeledBy(input));
        Assert.Same(input, field.Children[1]);
        Assert.Contains("workspace-help", field.Children[2].Classes);

        Grid facts = DialogSections.FactList([("Size", "1.2 MB"), ("Files", "42")]);
        Assert.Equal(2, facts.RowDefinitions.Count);
        Assert.Equal(16, facts.ColumnSpacing);
        Assert.Equal(8, facts.RowSpacing);
        Assert.Contains("workspace-meta", facts.Children[0].Classes);
        Assert.IsType<SelectableTextBlock>(facts.Children[1]);
        Assert.Contains("tnum", facts.Children[1].Classes);
        Assert.IsType<TextBlock>(DialogSections.FactList([("A", "b")], selectableValues: false).Children[1]);

        Assert.Contains("workspace-warning", DialogSections.WarningCard(new TextBlock()).Classes);
        Assert.Contains("workspace-info", DialogSections.InfoCard(new TextBlock()).Classes);
        Assert.Contains("dialog-banner", DialogSections.WarningBanner("Careful").Classes);
        Assert.IsType<Grid>(DialogSections.Header("Intro", new Button(), new Border()));
    }

    [Fact]
    public void TheFrameKeepsItsPartNamesWrapsABareErrorTextAndKeepsTheBodyInsetSingle() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TextBlock bare = new();
        Grid frame = DialogFrame.Build(null, DialogFrame.Body(new TextBlock()), DialogFooter.Build(new Button()), bare, subtitle: "Intro");
        Assert.Equal(new[] { DialogFrame.HeaderName, DialogFrame.ErrorStripName, DialogFrame.BodyName, DialogFrame.FooterName },
            frame.Children.Select(child => ((Control)child).Name).ToArray());
        Border errorHost = frame.Children.OfType<Border>().Single(b => b.Name == DialogFrame.ErrorStripName);
        var strip = Assert.IsType<WorkspaceBanner>(errorHost.Child);
        Assert.True(strip.ShowSeverityIcon);
        Assert.False(errorHost.IsVisible);
        bare.Text = "Failed.";
        Assert.True(strip.IsVisible);
        Assert.True(errorHost.IsVisible);
        bare.Text = "  ";
        Assert.False(strip.IsVisible);
        Assert.False(errorHost.IsVisible);
        Assert.Contains("workspace-error", bare.Classes);
        ScrollViewer scroll = frame.Children.OfType<ScrollViewer>().Single();
        Border body = Assert.IsType<Border>(scroll.Content);
        Assert.Contains("workspace-dialog-body", body.Classes);

        Grid withoutHeader = DialogFrame.Build(null, new TextBlock(), null, bodyPadding: new Thickness(16, 0, 16, 16));
        Window window = new() { Width = 480, Height = 350, Content = new StackPanel { Children = { frame, withoutHeader } } };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Assert.Equal(default, frame.Margin);
            Assert.Equal(new Thickness(16, 0, 16, 16), body.Padding);
            Assert.Equal(new Thickness(0, 16, 0, 0), withoutHeader.Margin);
            Assert.Equal(new Thickness(16, 0, 16, 16), Assert.IsType<Border>(withoutHeader.Children.OfType<ScrollViewer>().Single().Content).Padding);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ThePromptStaysCompatibleAndOffersDetailThirdActionAndRememberBox() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            DialogPrompt.Parts plain = DialogPrompt.Build("Title", "Sure?", "Yes", "No", danger: true);
            Assert.Null(plain.Secondary);
            Assert.Null(plain.Remember);
            Assert.Contains("danger", plain.Accept.Classes);
            Assert.Equal(new Control[] { plain.Cancel, plain.Accept },
                Assert.IsType<WrapPanel>(plain.Accept.Parent).Children.ToArray());
            var left = DialogPrompt.Build("Title", "Sure?", "Yes", "No", danger: false, order: DialogButtonOrder.PrimaryLeft);
            Assert.Equal(new Control[] { left.Accept, left.Cancel },
                Assert.IsType<WrapPanel>(left.Accept.Parent).Children.ToArray());

            DialogPrompt.Parts rich = DialogPrompt.Build("Title", "Save changes?", "Save", "Cancel", danger: false, "Prompt",
                detail: "Unsaved changes are lost.", secondaryActionLabel: "Discard", checkBoxLabel: "Don't ask again");
            Assert.NotNull(rich.Secondary);
            Assert.NotNull(rich.Remember);
            Assert.False(rich.Remember!.IsChecked == true);
            Assert.Equal("Prompt.secondary", AutomationProperties.GetAutomationId(rich.Secondary!));
            Assert.Equal(DialogPrompt.Choice.Cancel, rich.SecondaryChosen);
            Assert.Contains("primary", rich.Accept.Classes);
        });

    [Fact]
    public void TheModalCardIsTheE5ScrimWithAHeaderFrameAndFocusScope()
    {
        int closed = 0;
        Button save = new() { Content = "Save" };
        OverlayFrame.ModalCard card = OverlayFrame.BuildModalCard("Export", new TextBlock(), DialogFooter.Build(save), () => closed++, "Close",
            subtitle: "Pick a format.", errorStrip: new TextBlock { Text = "" });
        Assert.Contains("workspace-scrim", card.Scrim.Classes);
        Assert.False(card.Scrim.IsVisible);
        Assert.Same(card.Card, card.Scrim.Child);
        Assert.Contains("workspace-overlay", card.Card.Classes);
        Assert.Contains("workspace-modal-card", card.Card.Classes);
        Assert.Equal(680, card.Card.MaxWidth);
        Assert.Equal(OverlayFrame.HeaderName, card.Header.Name);
        Button cross = Assert.IsType<Button>(Assert.Single(card.Header.EndChildren));
        Assert.Equal(Avalonia.Input.KeyboardNavigationMode.Cycle, Avalonia.Input.KeyboardNavigation.GetTabNavigation(card.Scrim));
        Grid frame = Assert.IsType<Grid>(card.Card.Child);
        Assert.Contains(frame.Children, child => child is Border { Name: DialogFrame.FooterName });
        cross.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, closed);
    }

    [Fact]
    public void TheCentralStylesFixTheHeaderTypographyTheOpenTriggerAndDefinePopoverAndCardClasses()
    {
        string source = File.ReadAllText(Root("Desktop/WorkspaceStyles.axaml"));
        XElement[] styles = XDocument.Load(Root("Desktop/WorkspaceStyles.axaml")).Root!.Elements(A + "Style").ToArray();
        string[] selectors = styles.Select(style => (string?)style.Attribute("Selector") ?? "").ToArray();

        // The header rule no longer inflates a section-title; a section heading keeps its 14.
        Assert.DoesNotContain(selectors, selector => selector.Contains("Border#DialogFrameHeader TextBlock.section-title"));
        Assert.Contains(selectors, selector => selector.Contains("TextBlock.dialog-title"));

        // An open trigger keeps its outline: no rule sets a one-sided border thickness for popup-open any more.
        foreach (XElement style in styles.Where(s => ((string?)s.Attribute("Selector") ?? "").Contains(".popup-open:not(.bar-flat)")))
            Assert.DoesNotContain(style.Elements(A + "Setter"), setter => (string?)setter.Attribute("Property") == "BorderThickness");

        foreach (string selector in new[] { "TextBlock.dialog-subtitle, SelectableTextBlock.dialog-subtitle", "Border.dialog-section-card", "Border.dialog-banner",
                     "Border.workspace-scrim", "Border.workspace-modal-card", "FlyoutPresenter.workspace-popover", "FlyoutPresenter.confirm-popover" })
            Assert.Contains(selector, selectors);

        XElement popover = styles.Single(s => (string?)s.Attribute("Selector") == "FlyoutPresenter.workspace-popover");
        Assert.Equal("440", (string?)popover.Elements(A + "Setter").Single(s => (string?)s.Attribute("Property") == "MaxWidth").Attribute("Value"));
        XElement confirm = styles.Single(s => (string?)s.Attribute("Selector") == "FlyoutPresenter.confirm-popover");
        Assert.Equal("380", (string?)confirm.Elements(A + "Setter").Single(s => (string?)s.Attribute("Property") == "MaxWidth").Attribute("Value"));
        Assert.Contains("Workspace.Inset.Popover", source);
    }

    private static string Root(string relative, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative));
}
