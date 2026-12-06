using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

/// <summary>Copyable source tags from the displayed post, in the provider's order within each category.</summary>
internal sealed class BooruGalleryTags : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    private const double DockWidth = 224;
    private const double StackBreakpoint = 560;
    private readonly StackPanel _groups = new() { Spacing = WorkspaceTokens.Space(12) };
    private BooruPostView? _post;
    private string? _language;

    internal BooruGalleryTags()
    {
        Name = "BooruGalleryTags";
        Width = DockWidth;
        Focusable = true;
        this[!FocusAdornerProperty] = new DynamicResourceExtension("Workspace.InsetViewportFocusAdorner");
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Content = new Border
        {
            Classes = { "dialog-section-card" },
            Child = _groups
        };
        IsVisible = false;
    }

    internal void StackWhenNarrow(Grid stage, Control dock, int column, bool inline)
    {
        stage.RowDefinitions = new RowDefinitions(inline ? "Auto,Auto" : "*,Auto");
        bool compact = false;
        Thickness sideGap = new(WorkspaceTokens.Space(8), 0, 0, 0);
        dock.Margin = sideGap;
        stage.SizeChanged += (_, args) =>
        {
            bool stack = args.NewSize.Width < StackBreakpoint;
            if (stack != compact)
            {
                compact = stack;
                Width = stack ? double.NaN : DockWidth;
                Grid.SetRow(dock, stack ? 1 : 0);
                Grid.SetColumn(dock, stack ? 0 : column);
                Grid.SetColumnSpan(dock, stack ? stage.ColumnDefinitions.Count : 1);
                stage.RowSpacing = stack && dock.IsVisible ? WorkspaceTokens.Space(8) : 0;
                dock.Margin = stack ? default : sideGap;
            }
            if (!inline) MaxHeight = stack ? args.NewSize.Height / 3 : double.PositiveInfinity;
        };
        dock.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty && compact)
                stage.RowSpacing = dock.IsVisible ? WorkspaceTokens.Space(8) : 0;
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Up: LineUp(); break;
            case Key.Down: LineDown(); break;
            case Key.PageUp: PageUp(); break;
            case Key.PageDown: PageDown(); break;
            case Key.Home: ScrollToHome(); break;
            case Key.End: ScrollToEnd(); break;
            default: return;
        }
        e.Handled = true;
    }

    internal void Present(BooruPostView? post, bool show = true)
    {
        bool hasTags = post is { Tags.IsEmpty: false };
        IsVisible = show && hasTags;
        if (ReferenceEquals(_post, post) && _language == Texts.Language) return;
        bool changedPost = !ReferenceEquals(_post, post);
        _post = post;
        _language = Texts.Language;
        _groups.Children.Clear();
        if (!hasTags || post is null) return;
        string title = Texts.T("booru.ui.tags.label");
        AutomationProperties.SetName(this, title);
        TextBlock heading = new() { Text = title, Classes = { "section-title" }, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(heading, 2);
        _groups.Children.Add(heading);
        foreach (var group in post.Tags.GroupBy(tag => tag.Category).OrderBy(group => group.Key))
        {
            string category = BooruText.TagCategory(group.Key);
            SelectableTextBlock tags = new()
            {
                Text = string.Join(' ', group.Select(tag => tag.Name)),
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetName(tags, category + ": " + tags.Text);
            TextBlock categoryLabel = new() { Text = category, Classes = { "workspace-field-label" }, TextWrapping = TextWrapping.Wrap };
            string color = group.Key == BooruTagCategory.Unknown ? nameof(BooruTagCategory.General) : group.Key.ToString();
            categoryLabel[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.TagCategory." + color);
            _groups.Children.Add(new StackPanel
            {
                Classes = { "workspace-field" },
                Children = { categoryLabel, tags }
            });
        }
        if (changedPost) ScrollToHome();
    }
}
