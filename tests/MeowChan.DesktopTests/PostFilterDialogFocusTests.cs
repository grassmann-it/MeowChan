using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

// Post filters: refreshing the two lists keeps the lines (and so the keyboard focus) a user is working in, and when a line goes away the
// focus lands on the same action of the neighbouring line. Everything is driven with real Tab, Space and Enter key events on the dialog.
[Collection("Localization")]
public sealed class PostFilterDialogFocusTests
{
    private static readonly ResourceId Thread = new("4chan", "g", "100");

    private sealed class Keys(PostFilterDialog dialog)
    {
        internal void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            dialog.KeyPress(key, modifiers, physical, null);
            dialog.KeyRelease(key, modifiers, physical, null);
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
        }

        internal IInputElement? Focused => dialog.FocusManager!.GetFocusedElement();

        // Tab (or Shift+Tab) until the control has the focus; fails if it is not reachable by keyboard.
        internal void TabTo(Control target, bool back = false)
        {
            for (int step = 0; step < 60; step++)
            {
                if (ReferenceEquals(Focused, target)) return;
                Press(Key.Tab, PhysicalKey.Tab, back ? RawInputModifiers.Shift : RawInputModifiers.None);
            }
            Assert.Fail("The keyboard never reached " + (AutomationProperties.GetName(target) ?? target.GetType().Name) + "; focused " + Focused);
        }
    }

    private static List<Button> Buttons(PostFilterDialog dialog, string key) =>
        dialog.GetVisualDescendants().OfType<Button>().Where(button => AutomationProperties.GetName(button)?.StartsWith(Texts.T(key) + ": ", StringComparison.Ordinal) == true).ToList();

    private static List<CheckBox> Checks(PostFilterDialog dialog) =>
        dialog.GetVisualDescendants().OfType<CheckBox>().Where(box => AutomationProperties.GetName(box)?.StartsWith(Texts.T("postFilter.enabled") + ": ", StringComparison.Ordinal) == true).ToList();

    private static async Task<PostFilterDialogModel> Open(TempDirectory directory, ProfileLease lease, string[] rules, string[] posts)
    {
        (PostFilterSession session, _) = PostFilterDialogModelTests.Open(lease, directory.Path);
        await session.LoadAsync();
        PostFilterDialogModel model = new(session, Thread);
        foreach (string pattern in rules)
        {
            model.Pattern = pattern;
            Assert.True(await model.AddAsync());
        }
        foreach (string post in posts) await session.HidePostAsync(Thread, post, replies: false);
        return model;
    }

    // The store as the session host would run it, but a rule is only removed once the test lets it: the dialog is busy (its lines
    // disabled) all that time, which is when the model already reports the removed rule.
    private sealed class SlowRemoveService(IPostFilterService inner) : IPostFilterService
    {
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile bool Started;

        public Task<PostFilterSnapshot> LoadAsync(CancellationToken token) => inner.LoadAsync(token);
        public Task<PostFilterSnapshot> RecoverAsync(long revision, CancellationToken token) => inner.RecoverAsync(revision, token);
        public Task<PostFilterSnapshot> AddRuleAsync(Guid id, PostFilterRuleDraft draft, long revision, CancellationToken token) =>
            inner.AddRuleAsync(id, draft, revision, token);
        public Task<PostFilterSnapshot> ReplaceRuleAsync(Guid id, PostFilterRuleDraft draft, long revision, CancellationToken token) =>
            inner.ReplaceRuleAsync(id, draft, revision, token);
        public Task<PostFilterSnapshot> SetRuleEnabledAsync(Guid id, bool enabled, long revision, CancellationToken token) =>
            inner.SetRuleEnabledAsync(id, enabled, revision, token);
        public async Task<PostFilterSnapshot> RemoveRuleAsync(Guid id, long revision, CancellationToken token)
        {
            Started = true;
            await Release.Task;
            return await inner.RemoveRuleAsync(id, revision, token);
        }
        public Task<PostFilterSnapshot> SetHiddenPostsActionAsync(HiddenPostsAction action, long revision, CancellationToken token) =>
            inner.SetHiddenPostsActionAsync(action, revision, token);
        public Task<PostFilterSnapshot> HidePostAsync(ResourceId thread, string post, bool replies, DateTimeOffset added, long revision, CancellationToken token) =>
            inner.HidePostAsync(thread, post, replies, added, revision, token);
        public Task<PostFilterSnapshot> UnhidePostAsync(ResourceId thread, string post, long revision, CancellationToken token) =>
            inner.UnhidePostAsync(thread, post, revision, token);
    }

    [Fact]
    public void SwitchingARuleKeepsItsCheckBoxAndTheFocusOnIt() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize(); Texts.SetLanguage("en");
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        PostFilterDialogModel model = await Open(directory, lease, ["alpha", "bravo", "charlie"], []);
        PostFilterDialog dialog = new(model);
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();
            Keys keys = new(dialog);
            List<CheckBox> before = Checks(dialog);
            Assert.Equal(3, before.Count);
            CheckBox second = before[1];
            Guid id = model.Rules[1].Rule.Id;
            bool enabled = model.Rules[1].Rule.Enabled;

            keys.TabTo(second);
            keys.Press(Key.Space, PhysicalKey.Space);
            await BooruTestSupport.WaitAsync(() => model.Rules.Single(row => row.Rule.Id == id).Rule.Enabled != enabled && !model.IsBusy, "the rule to switch");
            Dispatcher.UIThread.RunJobs();

            List<CheckBox> after = Checks(dialog);
            Assert.Equal(before, after); // same controls, none rebuilt
            Assert.Same(second, keys.Focused);
            Assert.Equal(!enabled, second.IsChecked);

            // The same key again toggles it back from where the keyboard still is.
            keys.Press(Key.Space, PhysicalKey.Space);
            await BooruTestSupport.WaitAsync(() => model.Rules.Single(row => row.Rule.Id == id).Rule.Enabled == enabled && !model.IsBusy, "the rule to switch back");
            Dispatcher.UIThread.RunJobs();
            Assert.Same(second, keys.Focused);
            Assert.Equal(enabled, second.IsChecked);

            // A changed draft or language refresh does not rebuild the lines either.
            dialog.Refresh();
            Assert.Equal(before, Checks(dialog));
            Assert.Same(second, keys.Focused);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void RemovingARuleMovesTheFocusToTheSameActionOfTheNextThenPreviousLineThenTheTab() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize(); Texts.SetLanguage("en");
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        PostFilterDialogModel model = await Open(directory, lease, ["alpha", "bravo", "charlie"], []);
        PostFilterDialog dialog = new(model);
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();
            Keys keys = new(dialog);
            List<Button> removes = Buttons(dialog, "postFilter.remove");
            List<Button> edits = Buttons(dialog, "postFilter.edit");
            Assert.Equal(3, removes.Count);

            // Middle line: its "Remove" goes, the next line's "Remove" takes the focus (and is the very same control as before).
            keys.TabTo(removes[1]);
            keys.Press(Key.Enter, PhysicalKey.Enter);
            await BooruTestSupport.WaitAsync(() => model.Rules.Count == 2 && !model.IsBusy, "the rule to go");
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            List<Button> now = Buttons(dialog, "postFilter.remove");
            Assert.Equal(new[] { removes[0], removes[2] }, now);
            Assert.Same(removes[2], keys.Focused);

            // Last line: the previous line's "Remove" takes the focus.
            keys.Press(Key.Enter, PhysicalKey.Enter);
            await BooruTestSupport.WaitAsync(() => model.Rules.Count == 1 && !model.IsBusy, "the last-but-one rule to go");
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            Assert.Equal(new[] { removes[0] }, Buttons(dialog, "postFilter.remove"));
            Assert.Same(removes[0], keys.Focused);

            // No line left: the tab itself.
            keys.Press(Key.Enter, PhysicalKey.Enter);
            await BooruTestSupport.WaitAsync(() => model.Rules.Count == 0 && !model.IsBusy, "the last rule to go");
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            Assert.Empty(Buttons(dialog, "postFilter.remove"));
            TabItem tab = dialog.GetVisualDescendants().OfType<TabItem>().Single(item => item.Name == "PostFilterRulesTab");
            Assert.Same(tab, keys.Focused);
            Assert.Equal(3, edits.Count);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void RemovingTheMiddleRuleWithASlowSaveStillMovesTheFocusToTheNextLineAndEnterActsOnIt() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize(); Texts.SetLanguage("en");
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        SlowRemoveService service = new(new PostFilterDialogModelTests.StoreService(new PostFilterStore(directory.Path, lease)));
        PostFilterSession session = new(service, () => new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));
        await session.LoadAsync();
        PostFilterDialogModel model = new(session, Thread);
        foreach (string pattern in new[] { "alpha", "bravo", "charlie" })
        {
            model.Pattern = pattern;
            Assert.True(await model.AddAsync());
        }
        Guid alpha = model.Rules[0].Rule.Id, charlie = model.Rules[2].Rule.Id;
        PostFilterDialog dialog = new(model);
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();
            Keys keys = new(dialog);
            List<Button> removes = Buttons(dialog, "postFilter.remove");
            Assert.Equal(3, removes.Count);

            keys.TabTo(removes[1]);
            keys.Press(Key.Enter, PhysicalKey.Enter);
            await BooruTestSupport.WaitAsync(() => service.Started && model.IsBusy, "the slow removal to start");
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            Assert.Equal(3, model.Rules.Count);
            Assert.All(removes, button => Assert.False(button.IsEffectivelyEnabled)); // busy: the lines wait

            service.Release.SetResult();
            await BooruTestSupport.WaitAsync(() => model.Rules.Count == 2 && !model.IsBusy, "the middle rule to go");
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            Assert.Equal(new[] { removes[0], removes[2] }, Buttons(dialog, "postFilter.remove"));
            Assert.Same(removes[2], keys.Focused); // the line that took its place, not the first one

            // Enter now acts on the third rule, the one the focus was promised to.
            keys.Press(Key.Enter, PhysicalKey.Enter);
            await BooruTestSupport.WaitAsync(() => model.Rules.Count == 1 && !model.IsBusy, "the next rule to go");
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            Assert.Equal(alpha, model.Rules.Single().Rule.Id);
            Assert.NotEqual(charlie, model.Rules.Single().Rule.Id);
            Assert.Same(removes[0], keys.Focused);
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void ShowingAHiddenPostAgainMovesTheFocusToTheNeighbouringShowButtonThenTheTab() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize(); Texts.SetLanguage("en");
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        PostFilterDialogModel model = await Open(directory, lease, [], ["101", "102", "103"]);
        PostFilterDialog dialog = new(model);
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            dialog.UpdateLayout();
            Keys keys = new(dialog);
            TabItem rules = dialog.GetVisualDescendants().OfType<TabItem>().Single(item => item.Name == "PostFilterRulesTab");
            TabItem posts = dialog.GetVisualDescendants().OfType<TabItem>().Single(item => item.Name == "PostFilterPostsTab");
            // The keyboard switches the tab: onto the tab strip, then the arrow key.
            keys.TabTo(rules);
            keys.Press(Key.Right, PhysicalKey.ArrowRight);
            Assert.True(posts.IsSelected);
            dialog.UpdateLayout();

            List<Button> shows = Buttons(dialog, "command.post.unhide");
            Assert.Equal(3, shows.Count);
            // Rows are newest first; take the first one from the keyboard.
            keys.TabTo(shows[0]);
            keys.Press(Key.Enter, PhysicalKey.Enter);
            await BooruTestSupport.WaitAsync(() => model.HiddenPosts.Count == 2 && !model.IsBusy, "the first post to show again");
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            List<Button> left = Buttons(dialog, "command.post.unhide");
            Assert.Equal(new[] { shows[1], shows[2] }, left);
            Assert.Same(shows[1], keys.Focused); // the next line took the place

            keys.TabTo(shows[2]);
            keys.Press(Key.Space, PhysicalKey.Space);
            await BooruTestSupport.WaitAsync(() => model.HiddenPosts.Count == 1 && !model.IsBusy, "the last line to show again");
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            Assert.Equal(new[] { shows[1] }, Buttons(dialog, "command.post.unhide"));
            Assert.Same(shows[1], keys.Focused); // last line: the previous one

            keys.Press(Key.Enter, PhysicalKey.Enter);
            await BooruTestSupport.WaitAsync(() => model.HiddenPosts.Count == 0 && !model.IsBusy, "the last post to show again");
            Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
            Assert.Empty(Buttons(dialog, "command.post.unhide"));
            Assert.Same(posts, keys.Focused); // nothing left: the tab
        }
        finally { dialog.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DraftFormUsesEqualThreeColumnGridAndRuleActionsShareEqualWidthAtRightEdge(bool minimum) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("de");
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        PostFilterDialogModel model = await Open(directory, lease, ["kurz", "ein etwas längerer suchtext", "dritte regel"], []);
        PostFilterDialog dialog = new(model);
        if (minimum)
        {
            dialog.Width = dialog.MinWidth;
            dialog.Height = dialog.MinHeight;
        }
        try
        {
            dialog.Show();
            dialog.PlatformImpl!.Activated?.Invoke();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();

            T Find<T>(string name) where T : Control =>
                dialog.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

            Rect BoundsInDialog(Control control) => new(control.TranslatePoint(default, dialog)!.Value, control.Bounds.Size);

            Border draftCard = Find<Border>("PostFilterDraftCard");
            TextBox pattern = Find<TextBox>("PostFilterPattern");
            Grid formGrid = Find<Grid>("PostFilterFormGrid");
            ComboBox field = Find<ComboBox>("PostFilterField");
            ComboBox match = Find<ComboBox>("PostFilterMatch");
            ComboBox action = Find<ComboBox>("PostFilterAction");
            ComboBox scope = Find<ComboBox>("PostFilterScope");
            CheckBox replies = Find<CheckBox>("PostFilterReplies");
            Button add = Find<Button>("PostFilterAdd");
            EqualWidthWrapPanel editActions = Find<EqualWidthWrapPanel>("PostFilterEditActions");
            Button cancelEdit = Find<Button>("PostFilterCancelEdit");
            Button save = Find<Button>("PostFilterSave");

            Assert.Equal(3, formGrid.ColumnDefinitions.Count);
            Assert.All(formGrid.ColumnDefinitions, col => Assert.Equal(GridUnitType.Star, col.Width.GridUnitType));

            Rect patternRect = BoundsInDialog(pattern);
            Rect fieldRect = BoundsInDialog(field);
            Rect matchRect = BoundsInDialog(match);
            Rect actionRect = BoundsInDialog(action);
            Rect scopeRect = BoundsInDialog(scope);
            Rect repliesRect = BoundsInDialog(replies);
            Rect addRect = BoundsInDialog(add);
            Rect cardRect = BoundsInDialog(draftCard);

            Assert.True(patternRect.Width > 0 && fieldRect.Width > 0);
            Assert.Equal(patternRect.Left, fieldRect.Left, 1);
            Assert.Equal(patternRect.Right, actionRect.Right, 1);
            double onePixel = 1 / dialog.RenderScaling;
            Assert.InRange(Math.Abs(fieldRect.Width - matchRect.Width), 0, onePixel);
            Assert.InRange(Math.Abs(matchRect.Width - actionRect.Width), 0, onePixel);
            Assert.Equal(fieldRect.Top, matchRect.Top, 1);
            Assert.Equal(matchRect.Top, actionRect.Top, 1);

            Assert.True(scopeRect.Top > fieldRect.Bottom);
            Assert.Equal(fieldRect.Left, scopeRect.Left, 1);
            Assert.Equal(fieldRect.Width, scopeRect.Width, 1);
            Assert.Equal(matchRect.Left, repliesRect.Left, 1);
            Assert.Equal(actionRect.Left, addRect.Left, 1);
            Assert.Equal(actionRect.Right, addRect.Right, 1);
            Assert.Equal(actionRect.Width, addRect.Width, 1);
            Assert.Contains("primary", add.Classes);
            Assert.Equal(scopeRect.Bottom, addRect.Bottom, 1);
            Assert.Equal(scopeRect.Bottom, repliesRect.Bottom, 1);
            Assert.False(editActions.IsVisible);

            Assert.Equal(Texts.T("postFilter.pattern"), AutomationProperties.GetName(pattern));
            Assert.Equal(Texts.T("postFilter.replies"), AutomationProperties.GetName(replies));
            Assert.Equal(Texts.T("postFilter.add"), AutomationProperties.GetName(add));
            Assert.NotNull(AutomationProperties.GetLabeledBy(field));
            Assert.NotNull(AutomationProperties.GetLabeledBy(match));
            Assert.NotNull(AutomationProperties.GetLabeledBy(action));
            Assert.NotNull(AutomationProperties.GetLabeledBy(scope));

            List<Button> edits = Buttons(dialog, "postFilter.edit");
            List<Button> removes = Buttons(dialog, "postFilter.remove");
            Assert.Equal(3, edits.Count);
            Assert.Equal(3, removes.Count);
            for (int index = 0; index < edits.Count; index++)
            {
                Rect editRect = BoundsInDialog(edits[index]);
                Rect removeRect = BoundsInDialog(removes[index]);
                Assert.True(editRect.Width > 0 && removeRect.Width > 0);
                Assert.Equal(editRect.Width, removeRect.Width, 1);
                Assert.Equal(editRect.Height, removeRect.Height, 1);
                Assert.Equal(editRect.Top, removeRect.Top, 1);
                Assert.True(editRect.Right < removeRect.Left);
                Assert.Equal(cardRect.Right, removeRect.Right, 1);
            }

            // Editing replaces the single Add button with symmetric Cancel/Save actions and Escape leaves edit mode.
            Keys keys = new(dialog);
            keys.TabTo(edits[0]);
            keys.Press(Key.Enter, PhysicalKey.Enter);
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.True(model.IsEditing);
            Assert.False(add.IsVisible);
            Assert.True(editActions.IsVisible);
            Assert.Contains("primary", save.Classes);
            Rect cancelRect = BoundsInDialog(cancelEdit);
            Rect saveRect = BoundsInDialog(save);
            Assert.Equal(cancelRect.Width, saveRect.Width, 1);
            Assert.Equal(cancelRect.Height, saveRect.Height, 1);
            Assert.True(cancelRect.Right < saveRect.Left);
            Assert.Same(pattern, keys.Focused);

            keys.Press(Key.Escape, PhysicalKey.Escape);
            Assert.False(model.IsEditing);
            Assert.True(dialog.IsVisible);
            Assert.True(add.IsVisible);
            Assert.False(editActions.IsVisible);
            Assert.Same(pattern, keys.Focused);
        }
        finally
        {
            dialog.Close();
            Texts.SetLanguage("en");
        }
    });
}
