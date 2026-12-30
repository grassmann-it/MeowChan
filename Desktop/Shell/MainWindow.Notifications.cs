using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private readonly SessionFeedbackStore _feedback = new();
    private SessionFeedback? _shellFeedback;
    private sealed record BannerNotice(SessionFeedback Entry, IReadOnlyList<FeedbackToastAction>? Actions,
        Func<bool>? IsStillValid = null);
    private readonly List<BannerNotice> _bannerNotices = new();
    private bool _bannerSuspendedForGallery;
    private sealed class BannerCustomActionSlot(Button button, SessionFeedbackStore.FeedbackIdentity occurrence, int index,
        string? icon, FeedbackToastAction action)
    {
        public Button Button { get; } = button;
        public SessionFeedbackStore.FeedbackIdentity Occurrence { get; } = occurrence;
        public int Index { get; } = index;
        public string? Icon { get; } = icon;
        public FeedbackToastAction Action { get; set; } = action;
    }

    private readonly List<BannerCustomActionSlot> _bannerCustomActions = new();
    private readonly HashSet<(SessionFeedbackStore.FeedbackIdentity Occurrence, int Index)> _runningBannerActions = new();
    private bool _feedbackDismissWired;
    private ICommand? _feedbackDismissGesture;
    private readonly record struct FeedbackActionTarget(SessionFeedback? Entry, bool IsPluginRepair)
    {
        public bool Matches(FeedbackActionTarget other) =>
            IsPluginRepair == other.IsPluginRepair
            && (Entry == null && other.Entry == null
                || Entry != null && other.Entry != null && SessionFeedbackStore.SameOccurrence(Entry, other.Entry));
    }
    private sealed record FeedbackActionGesture(FeedbackActionTarget Target)
    {
        public bool Cancelled { get; set; }
    }
    private FeedbackActionGesture? _feedbackActionGesture;
    private sealed record PendingFeedback(string Title, string Message, NotificationType Type, FeedbackCategory Category,
        string Operation, SessionFeedback? Entry, IReadOnlyList<FeedbackToastAction>? Actions, bool Essential)
    {
        public Func<bool>? IsStillValid { get; init; }
        public Func<(string Title, string Message)>? GetText { get; init; }
    }
    private readonly LinkedList<PendingFeedback> _startupNotifications = new();

    internal int ActiveShellBannerCount => _bannerNotices.Count;

    // CallerMemberName is a safe fallback for future callers: even an unclassified error is retained.
    private void ShowNotification(string title, string message, NotificationType type,
        string? context = null, [CallerMemberName] string operation = "ui") =>
        ShowNotificationCore(title, message, type, context, operation,
            KnownNotificationFaultKey(type, operation, message));

    // A toast with action buttons (for example "Undo"). Choosing one runs it and closes the toast. The actions are only
    // offered while the toast is shown; the diagnostics history keeps the message, never the actions.
    private void ShowActionNotification(string title, string message, NotificationType type, FeedbackToastAction[] actions,
        string? context = null, [CallerMemberName] string operation = "ui") =>
        ShowNotificationCore(title, message, type, context, operation, actions: actions);

    // An Undo that is the only way back bypasses popup preferences and stays actionable in overflow.
    private void ShowEssentialActionNotification(string title, string message, NotificationType type, FeedbackToastAction[] actions,
        string? context = null, [CallerMemberName] string operation = "ui") =>
        ShowNotificationCore(title, message, type, context, operation, actions: actions, essential: true);

    // WV12: deliberately not queued at startup and not subject to ToastDuration.Action's ten-second floor.
    // The caller owns an occurrence lease; every kind of close (expiry, CloseAll, explicit dismissal) revokes it.
    private FeedbackToastContent? ShowTransientActionNotification(Func<(string Title, string Message)> getText, TimeSpan duration,
        FeedbackToastAction[] actions, Action onClose, string operation)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_allowClose || _isClosing || !_hasOpened || duration <= TimeSpan.Zero
            || !ToastPolicy.Allows(_config, operation, FeedbackCategory.Information, hasAction: true)) return null;
        TrackFeedbackReturnFocus();
        WorkspaceToasts.Configure(_config);
        var (title, message) = getText();
        FeedbackToastContent content = new(title, message, null, WorkspaceToasts.Close, actions, getText: getText);
        WorkspaceToasts.Show(content, NotificationType.Information, duration, onClose: () =>
        {
            onClose();
            if (!_isClosing && !ShellHidden && content.IsKeyboardFocusWithin) RestoreFeedbackDismissFocus();
        });
        return content;
    }

    // Separate helper preserves the five-parameter reflection entry point. Future structured
    // owners may supply a fault key, but disappearance/text changes never imply recovery.
    private void ShowNotificationCore(string title, string message, NotificationType type,
        string? context, string operation, string? faultKey = null, IReadOnlyList<FeedbackToastAction>? actions = null,
        bool essential = false, string? details = null, Func<bool>? isStillValid = null,
        Func<(string Title, string Message)>? getText = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowNotificationCore(title, message, type, context, operation, faultKey, actions, essential, details, isStillValid, getText));
            return;
        }
        if (_allowClose) return;
        FeedbackCategory category = type switch
        {
            NotificationType.Error => FeedbackCategory.Error,
            NotificationType.Warning => FeedbackCategory.Warning,
            NotificationType.Success => FeedbackCategory.Success,
            _ => FeedbackCategory.Information
        };
        // Capture first. Neither popup suppression nor a page rebuild can lose the error.
        SessionFeedback? entry = _feedback.Record(category, operation, context, message, details, faultKey: faultKey);
        IReadOnlyList<FeedbackToastAction>? bannerActions = actions;
        IReadOnlyList<FeedbackToastAction>? galleryActions = actions;
        if (entry != null)
        {
            // Capture/count repeats even when this occurrence has already been dismissed.
            if (_feedback.IsDismissed(entry)) return;
            if (operation == MediaTrashMoveFailureOperation)
            {
                FeedbackToastAction openTrash = new(() => Texts.T("mediaTrash.open"), () => OpenLegacyTrashAsync(), "trash-2");
                bannerActions = [openTrash];
                galleryActions = [openTrash, new(() => Texts.T("feedback.open"), () => OpenMediaTrashDiagnosticsAsync(entry), "list")];
                actions = galleryActions;
            }
            else if (operation == PluginStartupRepairOperation)
            {
                // ShellFeedbackDiagnosticsButton owns the repair action on the shell banner.
                bannerActions = null;
            }
            if (GallerySuppressesShellFeedback(operation, essential) && _gallery is { } viewer)
            {
                if (IsGalleryActionFault(operation)) ShowGalleryActionFeedback(viewer, title, message, type, entry, galleryActions);
                return;
            }
        }
        if (ToastPolicy.SelectChannel(category) == FeedbackChannel.Banner && entry != null)
        {
            // One channel per occurrence: close any matching popup and drop queued startup popups.
            WorkspaceToasts.CloseOccurrence(entry);
            RemoveStartupNotifications(entry);
            UpsertBannerNotice(entry, bannerActions, isStillValid);
            if (!_bannerSuspendedForGallery || !GallerySuppressesShellFeedback(operation, essential))
                PresentShellFeedbackBanner(announce: true);
            return;
        }
        PendingFeedback feedback = new(title, message, type, category, operation, entry, actions, essential)
        {
            IsStillValid = isStillValid,
            GetText = getText
        };
        if (!_hasOpened) QueueStartupNotification(feedback);
        else RenderNotification(feedback);
    }

    private void UpsertBannerNotice(SessionFeedback entry, IReadOnlyList<FeedbackToastAction>? actions, Func<bool>? isStillValid = null)
    {
        int existing = _bannerNotices.FindIndex(notice => SessionFeedbackStore.SameOccurrence(notice.Entry, entry));
        if (existing >= 0)
        {
            actions ??= _bannerNotices[existing].Actions;
            isStillValid ??= _bannerNotices[existing].IsStillValid;
            _bannerNotices.RemoveAt(existing);
        }
        _bannerNotices.Add(new BannerNotice(entry, actions, isStillValid));
    }

    private void RemoveStartupNotifications(SessionFeedback entry)
    {
        for (LinkedListNode<PendingFeedback>? node = _startupNotifications.First; node != null;)
        {
            LinkedListNode<PendingFeedback>? next = node.Next;
            if (node.Value.Entry is { } queued && SessionFeedbackStore.SameOccurrence(queued, entry))
                _startupNotifications.Remove(node);
            node = next;
        }
    }

    private bool IsBannerOccurrence(SessionFeedback entry) =>
        _bannerNotices.Any(notice => SessionFeedbackStore.SameOccurrence(notice.Entry, entry));

    private void PresentShellFeedbackBanner(bool announce)
    {
        if (_bannerNotices.Count == 0)
        {
            var banner = ShellActionErrorBanner;
            if (banner.IsKeyboardFocusWithin)
                RestoreFeedbackDismissFocus();
            _shellFeedback = null;
            InvalidateFeedbackActionGestureIfChanged();
            ClearShellFeedbackCustomActions();
            banner.IsVisible = false;
            return;
        }
        BannerNotice current = _bannerNotices[^1];
        SessionFeedback entry = current.Entry;
        _shellFeedback = entry;
        InvalidateFeedbackActionGestureIfChanged();
        bool focusReplacedAction = SyncShellFeedbackCustomActions(entry, current.Actions);
        LocalizeShellFeedbackAction();
        // Freeze the displayed identity in the command, not a mutable control's Tag/current ID.
        Button dismiss = ShellFeedbackDismissButton;
        WireFeedbackDismissGesture(dismiss);
        dismiss.Command = new DelegateCommand(() => DismissShellFeedback(entry));
        ApplyShellFeedbackText(entry, announce);
        ShellActionErrorBanner.IsVisible = true;
        if (focusReplacedAction) FocusRemainingBannerButton();
    }

    private void ApplyShellFeedbackText(SessionFeedback entry, bool announce)
    {
        NotificationType bannerType = _bannerNotices.Any(notice => notice.Entry.Category == FeedbackCategory.Error)
            ? NotificationType.Error : NotificationType.Warning;
        NotificationType type = entry.Category == FeedbackCategory.Error
            ? NotificationType.Error : NotificationType.Warning;
        string message = SessionFeedbackStore.FormatBannerMessage(entry, _bannerNotices.Count);
        TextBlock text = ShellActionError;
        AutomationProperties.SetLiveSetting(text, announce
            ? FeedbackToastContent.LiveSettingFor(entry)
            : AutomationLiveSetting.Off);
        // The icon keeps the highest severity across active notices; the screen reader hears the severity of the described entry.
        AutomationProperties.SetName(text, MeowChan.Desktop.Controls.WorkspaceBanner.AnnouncedText(type, message));
        text.Text = message;
        ShellActionErrorBanner.Type = bannerType;
    }

    private void RefreshShellFeedbackBanner()
    {
        LocalizeShellFeedbackAction();
        if (_bannerNotices.Count > 0 && ShellActionErrorBanner.IsVisible)
            ApplyShellFeedbackText(_bannerNotices[^1].Entry, announce: false);
    }

    private void ClearShellFeedbackCustomActions()
    {
        if (_bannerCustomActions.Count == 0) return;
        foreach (BannerCustomActionSlot slot in _bannerCustomActions)
            ShellFeedbackActions.Children.Remove(slot.Button);
        _bannerCustomActions.Clear();
    }

    private bool MatchesCurrentBannerCustomActions(SessionFeedbackStore.FeedbackIdentity occurrence,
        IReadOnlyList<FeedbackToastAction>? actions)
    {
        int count = actions?.Count ?? 0;
        if (_bannerCustomActions.Count != count) return false;
        if (count == 0) return true;
        for (int index = 0; index < count; index++)
        {
            BannerCustomActionSlot slot = _bannerCustomActions[index];
            if (slot.Occurrence != occurrence || !string.Equals(slot.Icon, actions![index].Icon, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private void SyncBannerCustomActionEnabled((SessionFeedbackStore.FeedbackIdentity Occurrence, int Index) key)
    {
        bool enabled = !_runningBannerActions.Contains(key);
        foreach (BannerCustomActionSlot slot in _bannerCustomActions)
            if (slot.Occurrence == key.Occurrence && slot.Index == key.Index)
                slot.Button.IsEnabled = enabled;
    }

    private void FocusRemainingBannerButton()
    {
        foreach (BannerCustomActionSlot slot in _bannerCustomActions)
            if (slot.Button.IsEffectivelyVisible && slot.Button.IsEffectivelyEnabled && slot.Button.Focus()) return;
        if (ShellFeedbackDiagnosticsButton.IsEffectivelyVisible && ShellFeedbackDiagnosticsButton.IsEffectivelyEnabled
            && ShellFeedbackDiagnosticsButton.Focus()) return;
        if (ShellFeedbackDismissButton.IsEffectivelyVisible && ShellFeedbackDismissButton.IsEffectivelyEnabled
            && ShellFeedbackDismissButton.Focus()) return;
        RestoreFeedbackDismissFocus();
    }

    private bool SyncShellFeedbackCustomActions(SessionFeedback entry, IReadOnlyList<FeedbackToastAction>? actions)
    {
        SessionFeedbackStore.FeedbackIdentity occurrence = SessionFeedbackStore.FeedbackIdentity.From(entry);
        int count = actions?.Count ?? 0;
        if (MatchesCurrentBannerCustomActions(occurrence, actions))
        {
            for (int index = 0; index < count; index++)
            {
                BannerCustomActionSlot slot = _bannerCustomActions[index];
                slot.Action = actions![index];
                slot.Button.IsEnabled = !_runningBannerActions.Contains((occurrence, index));
            }
            return false;
        }
        bool hadFocus = _bannerCustomActions.Any(slot => slot.Button.IsKeyboardFocusWithin);
        ClearShellFeedbackCustomActions();
        if (actions is { Count: > 0 })
        {
            for (int index = 0; index < actions.Count; index++)
            {
                FeedbackToastAction action = actions[index];
                var key = (occurrence, index);
                Button button = new()
                {
                    Name = index == 0 ? "ShellFeedbackActionButton" : "ShellFeedbackActionButton" + (index + 1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    IsEnabled = !_runningBannerActions.Contains(key)
                };
                AutomationProperties.SetAutomationId(button, button.Name);
                if (action.Icon is { } icon) CommandBindings.ShowIconBeforeText(button, icon, wrapLabel: true);
                BannerCustomActionSlot slot = new(button, occurrence, index, action.Icon, action);
                button.Command = new DelegateCommand(() => OpenActions.Start(async () =>
                {
                    if (_isClosing || !slot.Button.IsEnabled
                        || _shellFeedback == null || SessionFeedbackStore.FeedbackIdentity.From(_shellFeedback) != occurrence
                        || !_runningBannerActions.Add(key)) return;
                    SyncBannerCustomActionEnabled(key);
                    try { await slot.Action.Invoke(); }
                    finally
                    {
                        _runningBannerActions.Remove(key);
                        if (!_isClosing) SyncBannerCustomActionEnabled(key);
                    }
                }, "shell.feedback.action"));
                _bannerCustomActions.Add(slot);
                ShellFeedbackActions.Children.Insert(index, button);
            }
        }
        return hadFocus;
    }

    private void QueueStartupNotification(PendingFeedback feedback)
    {
        _startupNotifications.AddLast(feedback);
        PendingFeedback[] ordinary = _startupNotifications.Where(notice => !notice.Essential).ToArray();
        long bytes = ordinary.Sum(notice => ToastHost.EstimatedBytes(notice.Title, notice.Message));
        long limit = _config.ToastPopupMiB * 1048576L;
        for (int index = 0; index < ordinary.Length && (ordinary.Length - index > ToastHost.OrdinaryNoticeLimit || bytes > limit); index++)
        {
            PendingFeedback drop = ordinary[index];
            bytes -= ToastHost.EstimatedBytes(drop.Title, drop.Message);
            _startupNotifications.Remove(drop);
        }
    }

    // Narrow adapter for verified fixed-copy shell callers, avoiding edits to unrelated shell
    // owners. A different message under the same operation MUST retain its exact text identity.
    internal static string? KnownNotificationFaultKey(NotificationType type, string operation, string message)
    {
        string? key = (type, operation) switch
        {
            (NotificationType.Error, "clipboard.read") => "clipboard.readFailed",
            (NotificationType.Error, "clipboard.write") => "clipboard.writeFailed",
            (NotificationType.Error, "target.open") => "location.openFailed",
            (NotificationType.Warning, "directory.open") => "location.missing",
            (NotificationType.Error, "session.shutdown") => "shutdown.failed",
            _ => null
        };
        return key != null && message == Texts.T(key) ? key : null;
    }

    private void WireFeedbackDismissGesture(Button dismiss)
    {
        if (_feedbackDismissWired) return;
        _feedbackDismissWired = true;
        InitializeNotificationMenu();
        TrackFeedbackReturnFocus();
        // Button resolves Command on release. Freeze it on press as well, so publishing B
        // between pointer/Space down and up cannot turn the user's close of A into a close of B.
        dismiss.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(dismiss).Properties.IsLeftButtonPressed)
                _feedbackDismissGesture = dismiss.Command;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        dismiss.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) _feedbackDismissGesture ??= dismiss.Command;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        dismiss.Click += (_, e) =>
        {
            if (_feedbackDismissGesture is not { } captured) return;
            _feedbackDismissGesture = null;
            e.Handled = true; // Prevent Button from also executing the potentially newer Command.
            captured.Execute(null);
        };
        // Bubble runs after Button's release/click processing. Cancelled gestures leave no target.
        dismiss.AddHandler(PointerReleasedEvent, (_, _) => _feedbackDismissGesture = null,
            RoutingStrategies.Bubble, handledEventsToo: true);
        dismiss.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) _feedbackDismissGesture = null;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        dismiss.PointerCaptureLost += (_, _) => _feedbackDismissGesture = null;
        dismiss.LostFocus += (_, _) => _feedbackDismissGesture = null;

        Button action = ShellFeedbackDiagnosticsButton;
        action.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(action).Properties.IsLeftButtonPressed)
                _feedbackActionGesture = new(CurrentShellFeedbackActionTarget());
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        action.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space)
                _feedbackActionGesture ??= new(CurrentShellFeedbackActionTarget());
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        action.AddHandler(PointerReleasedEvent, (_, _) => _feedbackActionGesture = null,
            RoutingStrategies.Bubble, handledEventsToo: true);
        action.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) _feedbackActionGesture = null;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        action.PointerCaptureLost += (_, _) => _feedbackActionGesture = null;
        action.LostFocus += (_, _) => _feedbackActionGesture = null;
    }

    private FeedbackActionTarget CurrentShellFeedbackActionTarget() =>
        new(_shellFeedback, _shellFeedback?.Operation == PluginStartupRepairOperation);

    private void InvalidateFeedbackActionGestureIfChanged()
    {
        if (_feedbackActionGesture != null && !_feedbackActionGesture.Target.Matches(CurrentShellFeedbackActionTarget()))
            _feedbackActionGesture.Cancelled = true;
    }

    // Stable internal action for the shell close button and smoke coverage. A captured close for A
    // still suppresses A's pending toasts, but must never hide a newer banner B.
    internal void DismissShellFeedback(SessionFeedback entry)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => DismissShellFeedback(entry));
            return;
        }
        if (_allowClose) return;
        _feedback.Dismiss(entry);
        RemoveDismissedFeedbackPresentation(entry);
    }

    private void OnSessionFeedbackDismissed(SessionFeedback entry)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnSessionFeedbackDismissed(entry));
            return;
        }
        if (_allowClose) return;
        RemoveDismissedFeedbackPresentation(entry);
    }

    private void RemoveDismissedFeedbackPresentation(SessionFeedback entry) => WithdrawBannerNotice(entry);

    private void WithdrawBannerNotice(SessionFeedback entry)
    {
        WorkspaceToasts.CloseOccurrence(entry);
        RemoveStartupNotifications(entry);
        int removed = _bannerNotices.RemoveAll(notice => SessionFeedbackStore.SameOccurrence(notice.Entry, entry));
        bool wasDisplayed = _shellFeedback != null && SessionFeedbackStore.SameOccurrence(_shellFeedback, entry);
        if (!wasDisplayed && removed == 0) return;
        if (_bannerNotices.Count == 0)
        {
            var banner = ShellActionErrorBanner;
            // Only move focus when removing the focused banner, never on background publication.
            if (banner.IsKeyboardFocusWithin)
                RestoreFeedbackDismissFocus();
            _shellFeedback = null;
            InvalidateFeedbackActionGestureIfChanged();
            ClearShellFeedbackCustomActions();
            banner.IsVisible = false;
            return;
        }
        if (_bannerSuspendedForGallery) return;
        PresentShellFeedbackBanner(announce: wasDisplayed);
    }

    private void RestoreFeedbackDismissFocus()
    {
        if (_gallery != null && !_gallerySuspended && _gallery.IsEffectivelyVisible)
            _gallery.FocusGallerySurface();
        else if (_feedbackReturnTarget is { } weak && weak.TryGetTarget(out Control? target)
            && target.IsAttachedToVisualTree() && target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.Focusable
            && ReferenceEquals(TopLevel.GetTopLevel(target), this))
            target.Focus();
        // The earlier control is gone: continue in the page, never at the brand button first.
        else if (FocusManager?.TryMoveFocus(NavigationDirection.Next) != true)
            BrandAboutButton.Focus();
    }

    private WeakReference<Control>? _feedbackReturnTarget;
    private bool _feedbackReturnFocusTracked;

    private void TrackFeedbackReturnFocus()
    {
        if (_feedbackReturnFocusTracked) return;
        _feedbackReturnFocusTracked = true;
        RememberFeedbackReturnTarget(FocusManager?.GetFocusedElement());
        AddHandler(GotFocusEvent, (_, e) => RememberFeedbackReturnTarget(e.Source), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private const string PluginStartupRepairOperation = "plugins.startup.repair";

    private void LocalizeShellFeedbackAction()
    {
        bool review = _shellFeedback?.Operation == PluginStartupRepairOperation;
        string label = Texts.T(review ? "plugins.repair.action" : "feedback.open");
        CommandBindings.ApplyLabeled(ShellFeedbackDiagnosticsButton, review ? "navigation.sources" : "navigation.diagnostics",
            label, describe: review ? _ => label : null);
        foreach (BannerCustomActionSlot slot in _bannerCustomActions)
        {
            string actionLabel = slot.Action.GetLabel();
            if (!Equals(slot.Button.Content, actionLabel))
                slot.Button.Content = actionLabel;
            AutomationProperties.SetName(slot.Button, actionLabel);
        }
        UpdateShellFeedbackActionVisibility();
    }

    private void UpdateShellFeedbackActionVisibility()
    {
        bool review = _shellFeedback?.Operation == PluginStartupRepairOperation;
        bool diagnosticsAlreadyOpen = DiagnosticsSegmentShown && !_largeReaderOpen;
        bool showDiagnosticsAction = review || !diagnosticsAlreadyOpen;
        if (!showDiagnosticsAction && ShellFeedbackDiagnosticsButton.IsKeyboardFocusWithin && ShellActionErrorBanner.IsVisible)
            RestoreFeedbackDismissFocus();
        bool changed = ShellFeedbackDiagnosticsButton.IsVisible != showDiagnosticsAction;
        ShellFeedbackDiagnosticsButton.IsVisible = showDiagnosticsAction;
        bool hasActions = showDiagnosticsAction || _bannerCustomActions.Count > 0;
        changed |= ShellFeedbackActions.IsVisible != hasActions;
        ShellFeedbackActions.IsVisible = hasActions;
        if (changed && _workspaceInitialized) QueueWorkspaceLayout();
    }

    private async void OnShellFeedbackActionClick(object? sender, RoutedEventArgs e)
    {
        FeedbackActionTarget target;
        if (_feedbackActionGesture is { } gesture)
        {
            _feedbackActionGesture = null;
            if (gesture.Cancelled || !gesture.Target.Matches(CurrentShellFeedbackActionTarget()))
            {
                e.Handled = true;
                return;
            }
            target = gesture.Target;
        }
        else target = CurrentShellFeedbackActionTarget();

        if (target.IsPluginRepair)
            await OpenActions.RunAsync(ReviewStartupPluginRepairsAsync, PluginStartupRepairOperation);
        else if (target.Entry is { } entry)
            await OpenMediaTrashDiagnosticsAsync(entry);
        else
            OnDiagnosticsNavigationClick(sender, e);
    }

    private Task OpenMediaTrashDiagnosticsAsync(SessionFeedback entry)
    {
        if (GallerySuppressesFeedback) CloseGallery();
        if (ShowStatus(StatusSegment.Diagnostics))
        {
            RecordStartupInputAccepted(WorkspacePage.Status);
            _diagnosticsPage?.RevealSessionFeedback(entry.Id);
        }
        return Task.CompletedTask;
    }
    private void RememberFeedbackReturnTarget(object? source)
    {
        if (source is not Control control || !control.Focusable) return;
        // Focus inside the banner or a toast is the feedback surface itself, not a place to return to.
        if (control.GetSelfAndVisualAncestors().Any(v => v is MeowChan.Desktop.Controls.WorkspaceBanner or FeedbackToastContent or ToastHost)) return;
        _feedbackReturnTarget = new WeakReference<Control>(control);
    }

    private CoalescedUiUpdate _toastPlacementUpdate = null!;
    private readonly List<Visual> _toastChromeTree = new();
    private readonly List<Control> _toastObstructions = new();
    private readonly HashSet<Visual> _toastChromeGeometry = new();
    private bool _toastChromeDirty;
    internal int ToastChromeDiscoveries { get; private set; }

    private void InitializeToastPlacement()
    {
        _feedback.Dismissed += OnSessionFeedbackDismissed;
        _toastPlacementUpdate = new(ApplyToastPlacement, TimeSpan.Zero,
            post: (apply, _) => Dispatcher.UIThread.Post(apply, DispatcherPriority.Loaded));
        WorkspaceToasts.StackVisibilityChanged += () =>
        {
            if (WorkspaceToasts.IsVisible)
            {
                // Place the first card against the current footer before it can render.
                InvalidateToastChrome();
                ApplyToastPlacement();
            }
            else StopObservingToastChrome();
        };
        Closed += (_, _) =>
        {
            _feedback.Dismissed -= OnSessionFeedbackDismissed;
            _toastPlacementUpdate.Dispose();
            StopObservingToastChrome();
        };
    }

    private void InvalidateToastChrome()
    {
        _toastChromeDirty = true;
        _toastPlacementUpdate.Request();
    }

    private void ApplyToastPlacement()
    {
        if (!WorkspaceToasts.IsVisible) return;
        if (_toastChromeDirty)
        {
            StopObservingToastChrome();
            _toastChromeDirty = false;
            ToastChromeDiscoveries++;
            FindToastObstructions(WorkspacePages);
            FindToastObstructions(ReaderHost);
            FindToastObstructions(GalleryHost);
            foreach (Visual boundary in new Visual[] { WorkspaceRoot, WorkspaceTitleBarFrame, WorkspaceNavigation })
            {
                ObserveToastChrome(boundary, subtree: false);
                _toastChromeGeometry.Add(boundary);
            }
        }

        double right = WorkspaceRoot.Bounds.Width;
        double top = 0;
        double bottomInset = 0;
        foreach (Control control in _toastObstructions)
        {
            if (!control.IsEffectivelyVisible || control.Bounds.Width <= 0
                || control.TranslatePoint(default, WorkspaceRoot) is not { } origin) continue;
            if (control.Classes.Contains(ToastHost.RightPaneClass) && origin.X >= 0) right = Math.Min(right, origin.X);
            if (IsToastHeader(control))
                top = Math.Max(top, origin.Y + control.Bounds.Height - WorkspaceTitleBarFrame.Bounds.Bottom);
            if (control.Classes.Contains(ToastHost.BottomBarClass))
                bottomInset = Math.Max(bottomInset, WorkspaceNavigation.Bounds.Top - origin.Y);
        }
        WorkspaceToasts.SetObstructions(Math.Max(0, WorkspaceRoot.Bounds.Width - right), top, bottomInset);
    }

    private bool IsToastHeader(Control control) =>
        control is PageHeader or SectionNavigationControl || ReferenceEquals(control, DownloadsListHeader)
            || control.Classes.Contains(ToastHost.TopBarClass);

    private void FindToastObstructions(Visual visual)
    {
        if (visual is Control control)
        {
            if (IsToastHeader(control) || control.Classes.Contains(ToastHost.RightPaneClass)
                || control.Classes.Contains(ToastHost.BottomBarClass))
            {
                ObserveToastChrome(control, subtree: false);
                _toastObstructions.Add(control);
                for (Visual? ancestor = control; ancestor != null && _toastChromeGeometry.Add(ancestor); ancestor = ancestor.GetVisualParent())
                    if (ReferenceEquals(ancestor, WorkspaceRoot)) break;
                return;
            }
            // Stop at content viewports, including manually built result grids.
            if (control is DataGrid or ListBox or ComboBox or TreeView || control.Classes.Contains(ToastHost.ContentViewportClass)) return;
        }
        ObserveToastChrome(visual, subtree: visual.IsEffectivelyVisible);
        if (!visual.IsEffectivelyVisible) return;
        foreach (Visual child in visual.GetVisualChildren()) FindToastObstructions(child);
    }

    private void ObserveToastChrome(Visual visual, bool subtree)
    {
        _toastChromeTree.Add(visual);
        visual.PropertyChanged += OnToastChromePropertyChanged;
        if (visual is Control control) control.Classes.CollectionChanged += OnToastChromeClassesChanged;
        if (!subtree) return;
        if (visual is Panel panel) panel.Children.CollectionChanged += OnToastChromeChildrenChanged;
        if (visual is TemplatedControl templated) templated.TemplateApplied += OnToastChromeTemplateApplied;
    }

    private void StopObservingToastChrome()
    {
        foreach (Visual visual in _toastChromeTree)
        {
            visual.PropertyChanged -= OnToastChromePropertyChanged;
            if (visual is Control control) control.Classes.CollectionChanged -= OnToastChromeClassesChanged;
            if (visual is Panel panel) panel.Children.CollectionChanged -= OnToastChromeChildrenChanged;
            if (visual is TemplatedControl templated) templated.TemplateApplied -= OnToastChromeTemplateApplied;
        }
        _toastChromeTree.Clear();
        _toastChromeGeometry.Clear();
        _toastObstructions.Clear();
    }

    private void OnToastChromePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty || e.Property == ContentControl.ContentProperty
            || e.Property == Decorator.ChildProperty) InvalidateToastChrome();
        else if (e.Property == Visual.BoundsProperty && sender is Visual visual && _toastChromeGeometry.Contains(visual))
            _toastPlacementUpdate.Request();
    }

    private void OnToastChromeTemplateApplied(object? sender, TemplateAppliedEventArgs e) => InvalidateToastChrome();
    private void OnToastChromeChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateToastChrome();

    private void OnToastChromeClassesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset || HasToastChromeClass(e.NewItems) || HasToastChromeClass(e.OldItems))
            InvalidateToastChrome();

        static bool HasToastChromeClass(System.Collections.IList? classes) => classes?.OfType<string>()
            .Any(name => name is ToastHost.RightPaneClass or ToastHost.TopBarClass or ToastHost.BottomBarClass) == true;
    }

    // Viewer actions are presented in the viewer. Background faults go to diagnostics.
    private static bool IsGalleryActionFault(string operation) => operation is
        "gallery.action" or "gallery.provider-post" or "video.snapshot"
        or "media.copy-path" or "media.copy-file" or "media.open-external" or "media.trash.move" or "media.trash.undo" or MediaTrashMoveFailureOperation
        or "media.queue.add" or "media.label" or "media.rating" or "media.tags"
        or "gallery.favorite.busy" or "gallery.menu" or "media.sidecar" or "media.trash.shared"
        or "preferences.gallery" or "preferences.gallery-background" or "preferences.gallery-wheel" or "preferences.tagging-cards"
        or "preferences.tag-stamp";

    private bool GallerySuppressesFeedback => _gallery != null && !_gallerySuspended && _gallery.IsEffectivelyVisible;

    private bool GallerySuppressesShellFeedback(string operation, bool essential) =>
        !essential && operation != "session.shutdown" && GallerySuppressesFeedback;

    private const string GalleryActionFeedbackName = "GalleryActionFeedback";

    private static IEnumerable<Panel> GalleryFeedbackHosts(GalleryViewer viewer)
    {
        // The Windows video drawable covers the main gallery surface. Its owned overlay
        // is the gallery's visual root for chrome while the native drawable is active.
        NativeVideoOverlayRoot? overlay = viewer.GetGalleryVisualDescendants()
            .Select(visual => visual.GetVisualParent()).OfType<NativeVideoOverlayRoot>().FirstOrDefault();
        if (overlay != null) yield return overlay;
        if (viewer.Content is Panel root) yield return root;
    }

    private static void ClearGalleryActionFeedback(GalleryViewer viewer, Panel host)
    {
        foreach (WorkspaceBanner banner in host.Children.OfType<WorkspaceBanner>()
            .Where(banner => banner.Name == GalleryActionFeedbackName).ToArray())
            RemoveGalleryActionFeedback(viewer, host, banner);
    }

    private static void RemoveGalleryActionFeedback(GalleryViewer viewer, Panel host, WorkspaceBanner banner)
    {
        if (banner.IsKeyboardFocusWithin) viewer.FocusGallerySurface();
        if (banner.Child is FeedbackToastContent content) content.Retire();
        host.Children.Remove(banner);
    }

    private void ShowGalleryActionFeedback(GalleryViewer viewer, string title, string message, NotificationType type,
        SessionFeedback entry, IReadOnlyList<FeedbackToastAction>? actions)
    {
        Panel[] hosts = GalleryFeedbackHosts(viewer).ToArray();
        Panel? host = hosts.FirstOrDefault(root => root.IsEffectivelyVisible && root.IsAttachedToVisualTree());
        if (host == null) return;
        if (host.Children.OfType<WorkspaceBanner>().Any(banner => banner.Name == GalleryActionFeedbackName
            && banner.Child is FeedbackToastContent { Entry: { } shown } && SessionFeedbackStore.SameOccurrence(shown, entry))) return;
        foreach (Panel root in hosts) ClearGalleryActionFeedback(viewer, root);

        const double inset = WorkspaceMetrics.GalleryFloatingInset;
        WorkspaceBanner banner = new()
        {
            Name = GalleryActionFeedbackName, Type = type, ShowSeverityIcon = true,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            MaxWidth = _config.ToastMaximumWidth,
            Margin = new Thickness(inset, WorkspaceMetrics.InputHeight + 2 * inset, inset, inset)
        };
        banner.Child = new FeedbackToastContent(title, message, entry, _ =>
        {
            DismissShellFeedback(entry);
            RemoveGalleryActionFeedback(viewer, host, banner);
        }, actions);
        host.Children.Add(banner);
    }

    private void HideFeedbackForGallery()
    {
        // Presentation only: hide open decisions while the gallery covers the shell and re-validate on return.
        WorkspaceToasts.SuspendForGallery();
        _bannerSuspendedForGallery = true;
        ClearShellFeedbackCustomActions();
        ShellActionErrorBanner.IsVisible = false;
        _shellFeedback = null;
        InvalidateFeedbackActionGestureIfChanged();
        if (_gallery is { } viewer)
            foreach (Panel root in GalleryFeedbackHosts(viewer)) ClearGalleryActionFeedback(viewer, root);
    }

    private void RestoreFeedbackAfterGallery()
    {
        if (_isClosing || _allowClose) return;
        WorkspaceToasts.ResumeAfterGallery();
        if (!_bannerSuspendedForGallery) return;
        _bannerSuspendedForGallery = false;
        _bannerNotices.RemoveAll(notice => _feedback.IsDismissed(notice.Entry)
            || (notice.IsStillValid != null && !notice.IsStillValid()));
        SyncPendingStorageConfirmationBanner(StorageCandidates());
        if (_bannerNotices.Count > 0)
            PresentShellFeedbackBanner(announce: false);
    }

    private void RenderNotification(PendingFeedback feedback)
    {
        if ((feedback.Category is FeedbackCategory.Warning or FeedbackCategory.Error)
            && GallerySuppressesShellFeedback(feedback.Operation, feedback.Essential)) return;
        // Pending startup items retain their captured identity even after diagnostics are cleared.
        if (feedback.Entry != null && (_feedback.IsDismissed(feedback.Entry) || IsBannerOccurrence(feedback.Entry)))
        {
            WorkspaceToasts.CloseOccurrence(feedback.Entry);
            return;
        }
        if (ToastPolicy.SelectChannel(feedback.Category) == FeedbackChannel.Banner)
        {
            if (feedback.Entry != null) WorkspaceToasts.CloseOccurrence(feedback.Entry);
            return;
        }
        bool hasAction = feedback.Actions is { Count: > 0 };
        if (_allowClose || !ToastPolicy.Allows(_config, feedback.Operation, feedback.Category,
            hasAction, feedback.Essential)) return;
        TrackFeedbackReturnFocus();
        WorkspaceToasts.Configure(_config);
        bool persistAction = ToastPolicy.PersistsActionToast(feedback.Operation, feedback.Category, hasAction, feedback.Essential);
        (string initialTitle, string initialMessage) = feedback.GetText is { } resolveInitial
            ? resolveInitial()
            : (feedback.Title, feedback.Message);
        WorkspaceToasts.Show(initialTitle, initialMessage, feedback.Entry, feedback.Type,
            ToastDuration.For(feedback.Type, initialTitle.Length + initialMessage.Length, hasAction,
                _config.GetFeedbackLimitOptions().Clamped(), persistAction),
            () =>
            {
                (string title, string message) = feedback.GetText is { } resolveNow
                    ? resolveNow()
                    : (feedback.Title, feedback.Message);
                return new FeedbackToastContent(title, message, feedback.Entry, toast =>
                {
                    if (_allowClose) return;
                    if (feedback.Entry != null) DismissShellFeedback(feedback.Entry);
                    WorkspaceToasts.Close(toast);
                }, feedback.Actions, CopyNotificationTextAsync, CloseAllNotifications, getText: feedback.GetText);
            },
            onClose: RestoreFocusAfterToast, essential: feedback.Essential, persistent: persistAction,
            isStillValid: feedback.IsStillValid, getText: feedback.GetText);
    }
    private void RestoreFocusAfterToast(FeedbackToastContent? content)
    {
        if (!_isClosing && !ShellHidden && content?.IsKeyboardFocusWithin == true) RestoreFeedbackDismissFocus();
    }

}

/// <summary>One toast action with a localized label and an optional catalog icon.</summary>
internal sealed record FeedbackToastAction(Func<string> GetLabel, Func<Task> Invoke, string? Icon = null)
{
    internal FeedbackToastAction(string label, Func<Task> invoke, string? icon = null)
        : this(() => label, invoke, icon) { }
}

/// <summary>Small theme-independent toast content; expiry has no acknowledgement callback.</summary>
internal sealed class FeedbackToastContent : Grid
{
    internal string Title => _title.Text ?? string.Empty;
    internal string Message => _body.Text ?? string.Empty;
    internal SessionFeedback? Entry { get; }
    internal Button DismissButton { get; }
    internal IReadOnlyList<Button> ActionButtons { get; }
    internal Button? MoreActionsButton { get; }
    internal Button? ActionButton => ActionButtons.Count > 0 ? ActionButtons[0] : null;

    private bool _attached;
    private bool _retired;
    private Task? _actionRun;
    internal bool ActionInProgress => _actionRun is { IsCompleted: false };
    private readonly IReadOnlyList<FeedbackToastAction> _actions;
    private readonly Action<FeedbackToastContent> _dismiss;
    private readonly Func<(string Title, string Message)>? _getText;
    private readonly TextBlock _title;
    private readonly SelectableTextBlock _body;

    internal FeedbackToastContent(string title, string message, SessionFeedback? entry, Action<FeedbackToastContent> dismiss,
        IReadOnlyList<FeedbackToastAction>? actions = null, Func<string, Task>? copyText = null, Action? dismissAll = null,
        Func<(string Title, string Message)>? getText = null)
    {
        _actions = actions ?? Array.Empty<FeedbackToastAction>();
        _dismiss = dismiss;
        _getText = getText;
        Entry = entry;
        Name = "FeedbackToastContent";
        Classes.Add("toast-content"); // D1: arrival animation (WorkspaceStyles), absent under motion-off.
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        RowDefinitions = new RowDefinitions("Auto,Auto");
        this[!ColumnSpacingProperty] = new DynamicResourceExtension("Workspace.Space.BarGap");
        this[!RowSpacingProperty] = new DynamicResourceExtension("Workspace.Space.BarGap");
        _title = new TextBlock
        {
            Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = !string.IsNullOrWhiteSpace(title)
        };
        StackPanel text = new()
        {
            [!StackPanel.SpacingProperty] = new DynamicResourceExtension("Workspace.Space.4"),
            Children = { _title }
        };
        _body = new() { Name = "FeedbackToastMessage", Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            // The toast has one menu (below) for the whole card; the text's own copy/select-all menu would hide it. Ctrl+C still copies a selection.
            ContextFlyout = null };
        // The toast is the only announcement while the popup is allowed (the shell banner is then Off): errors interrupt,
        // everything else (information such as the Danbooru watcher result, success, warnings) waits its turn.
        AutomationProperties.SetLiveSetting(_body, LiveSettingFor(entry));
        text.Children.Add(_body);
        List<Button> buttons = new();
        if (_actions.Count > 0)
        {
            MinLineWrapPanel row = new()
            {
                [!MinLineWrapPanel.ItemSpacingProperty] = new DynamicResourceExtension("Workspace.Space.BarGap"),
                [!MinLineWrapPanel.LineSpacingProperty] = new DynamicResourceExtension("Workspace.Space.BarGap")
            };
            for (int index = 0; index < Math.Min(2, _actions.Count); index++)
            {
                int chosen = index;
                Button button = new()
                {
                    Name = index == 0 ? "FeedbackToastActionButton" : "FeedbackToastActionButton" + (index + 1),
                    FontWeight = Avalonia.Media.FontWeight.SemiBold,
                    Classes = { "toast-action" },
                    Command = new DelegateCommand(() => OpenActions.Start(() => RunActionAsync(chosen), "toast.action"))
                };
                AutomationProperties.SetAutomationId(button, button.Name);
                if (_actions[index].Icon is { } icon) CommandBindings.ShowIconBeforeText(button, icon, wrapLabel: true);
                buttons.Add(button);
                row.Children.Add(button);
            }
            if (_actions.Count > buttons.Count)
            {
                MenuFlyout overflow = new();
                for (int index = buttons.Count; index < _actions.Count; index++)
                {
                    int chosen = index;
                    overflow.Items.Add(new MenuItem
                    {
                        Icon = CommandBindings.NamedIcon(_actions[chosen].Icon ?? "arrow-right"),
                        Command = new DelegateCommand(() => OpenActions.Start(() => RunActionAsync(chosen), "toast.action"))
                    });
                }
                MoreActionsButton = new Button
                {
                    Name = "FeedbackToastMoreActions", Content = WorkspaceIcons.Create(WorkspaceIcons.More),
                    Flyout = overflow, Classes = { "subtle", WorkspaceIcons.SquareClass }
                };
                AutomationProperties.SetAutomationId(MoreActionsButton, MoreActionsButton.Name);
                row.Children.Add(MoreActionsButton);
            }
            SetRow(row, 1);
            SetColumnSpan(row, 2);
            Children.Add(row);
        }
        ActionButtons = buttons;
        // The card has no peer of its own; the name lets a reader that enters the toast (dismiss button) hear what it says.
        AutomationProperties.SetName(this, AccessibleName(title, message));
        LocalizeActionLabels();
        Children.Insert(0, new ScrollViewer
        {
            Content = text, [!MaxHeightProperty] = new DynamicResourceExtension("Workspace.Size.ToastTextHeight"),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        });
        DismissButton = new Button
        {
            Name = "FeedbackToastDismissButton", Content = MeowChan.Desktop.Controls.WorkspaceIcons.Create(MeowChan.Desktop.Controls.WorkspaceIcons.Close),
            VerticalAlignment = VerticalAlignment.Top, Focusable = true,
            Command = new DelegateCommand(() => dismiss(this))
        };
        DismissButton.Classes.Add("subtle");
        DismissButton.Classes.Add(MeowChan.Desktop.Controls.WorkspaceIcons.SquareClass);
        LocalizeDismissButton();
        SetColumn(DismissButton, 1);
        Children.Add(DismissButton);
        AttachedToVisualTree += (_, _) =>
        {
            // Install owns the menu until the toast detaches, including expiry and eviction.
            if (copyText != null && dismissAll != null)
                ContextMenuHost.Install(this, () => NotificationMenu.Compose(Title,
                    () => OpenActions.Start(() => copyText(string.IsNullOrEmpty(_body.SelectedText) ? Message : _body.SelectedText), "toast.copy"),
                    () => dismiss(this), dismissAll));
            _attached = true;
            Texts.Changed += OnLanguageChanged;
            LocalizeDismissButton();
        };
        DetachedFromVisualTree += (_, _) => { _attached = false; Texts.Changed -= OnLanguageChanged; };
    }

    /// <summary>Runs one toast action, once for the whole toast; the toast closes afterwards, whether it worked or not.</summary>
    internal Task RunActionAsync(int index = 0) => _retired ? Task.CompletedTask : _actionRun ??= RunActionCoreAsync(index);

    internal void Retire()
    {
        _retired = true;
        MoreActionsButton?.Flyout?.Hide();
    }

    private async Task RunActionCoreAsync(int index)
    {
        if (index < 0 || index >= _actions.Count) return;
        try
        {
            foreach (Button button in ActionButtons) button.IsEnabled = false;
            if (MoreActionsButton != null) MoreActionsButton.IsEnabled = false;
            await _actions[index].Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is not OutOfMemoryException) { Serilog.Log.Warning(exception, "A toast action failed."); }
        finally { _dismiss(this); }
    }

    internal static AutomationLiveSetting LiveSettingFor(SessionFeedback? entry) =>
        entry?.Category == FeedbackCategory.Error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite;

    internal static string AccessibleName(string title, string message) =>
        string.IsNullOrWhiteSpace(title) ? message : string.IsNullOrWhiteSpace(message) ? title : title.TrimEnd('.', ' ') + ". " + message;

    internal void RefreshText()
    {
        if (_getText != null)
        {
            var (title, message) = _getText();
            _title.Text = title;
            _title.IsVisible = !string.IsNullOrWhiteSpace(title);
            _body.Text = message;
            AutomationProperties.SetName(this, AccessibleName(title, message));
        }
        LocalizeActionLabels();
    }

    private void LocalizeActionLabels()
    {
        for (int index = 0; index < ActionButtons.Count; index++)
        {
            string label = _actions[index].GetLabel();
            ActionButtons[index].Content = label;
            AutomationProperties.SetName(ActionButtons[index], label);
        }
        if (MoreActionsButton?.Flyout is MenuFlyout overflow)
            for (int index = 0; index < overflow.Items.Count; index++)
            {
                string label = _actions[ActionButtons.Count + index].GetLabel();
                MenuItem item = (MenuItem)overflow.Items[index]!;
                item.Header = label;
                AutomationProperties.SetName(item, label);
            }
    }

    private void LocalizeDismissButton()
    {
        AutomationProperties.SetName(DismissButton, Texts.T("feedback.dismiss"));
        ToolTip.SetTip(DismissButton, Texts.T("feedback.dismiss"));
        if (MoreActionsButton != null)
        {
            AutomationProperties.SetName(MoreActionsButton, Texts.T("toast.moreActions"));
            ToolTip.SetTip(MoreActionsButton, Texts.T("toast.moreActions"));
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e));
            return;
        }
        if (_attached) LocalizeDismissButton();
    }
}
