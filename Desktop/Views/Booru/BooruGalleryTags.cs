using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

/// <summary>Copyable source tags from the displayed post, in the provider's order within each category.</summary>
internal sealed class BooruGalleryTags : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    private const double DockWidth = 224;
    private const double StackBreakpoint = 560;
    private readonly StackPanel _groups = new() { Spacing = 8 };
    private BooruPostView? _post;
    private string? _language;

    internal BooruGalleryTags()
    {
        Name = "BooruGalleryTags";
        Width = DockWidth;
        Focusable = true;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Content = _groups;
        IsVisible = false;
    }

    internal void StackWhenNarrow(Grid stage, Control dock, int column, bool inline)
    {
        stage.RowDefinitions = new RowDefinitions(inline ? "Auto,Auto" : "*,Auto");
        bool compact = false;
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
                stage.RowSpacing = stack ? 8 : 0;
            }
            if (!inline) MaxHeight = stack ? args.NewSize.Height / 3 : double.PositiveInfinity;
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

    internal void Present(BooruPostView? post)
    {
        if (ReferenceEquals(_post, post) && _language == Texts.Language) return;
        bool changedPost = !ReferenceEquals(_post, post);
        _post = post;
        _language = Texts.Language;
        _groups.Children.Clear();
        IsVisible = post is { Tags.IsEmpty: false };
        if (!IsVisible || post is null) return;
        string title = Texts.T("booru.ui.tags.label");
        AutomationProperties.SetName(this, title);
        _groups.Children.Add(new TextBlock { Text = title, Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap });
        foreach (var group in post.Tags.GroupBy(tag => tag.Category).OrderBy(group => group.Key))
        {
            string category = BooruText.TagCategory(group.Key);
            SelectableTextBlock tags = new()
            {
                Text = string.Join(' ', group.Select(tag => tag.Name)),
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetName(tags, category + ": " + tags.Text);
            _groups.Children.Add(new StackPanel
            {
                Spacing = 4,
                Children = { new TextBlock { Text = category, Classes = { "workspace-meta" } }, tags }
            });
        }
        if (changedPost) ScrollToHome();
    }
}
