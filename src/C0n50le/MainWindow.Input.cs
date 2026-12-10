using C0n50le.Core.Audio;
using C0n50le.Core.Input;
using C0n50le.Core.Localization;
using C0n50le.Services;
using C0n50le.Ui;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace C0n50le;

public sealed partial class MainWindow
{
    private readonly ControllerReader _controller = new();
    private readonly RepeatGate _repeat = new();
    private readonly InputModeTracker _input = new();
    private DispatcherQueueTimer? _pollTimer;
    private int _previousHeld;
    private bool _cursorHidden;
    private bool _topBarPointerInside;
    private ControllerState _lastPad;

    private void InitializeInput()
    {
        _input.Changed += ApplyInputMode;
        Root.PointerMoved += (_, args) =>
        {
            if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
            var point = args.GetCurrentPoint(Root).Position;
            _input.MouseMoved(point.X, point.Y, DateTimeOffset.Now);
            UpdateTopBarPointer(point);
            if (_input.Mode == InputMode.MouseKeyboard) FocusUnderPointer(point);
        };
        Root.PointerExited += (_, args) =>
        {
            if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
            _topBarPointerInside = false;
            UpdateTopBar();
        };
        SystemPill.GotFocus += (_, _) => UpdateTopBar();
        DesktopPill.GotFocus += (_, _) => UpdateTopBar();
        PowerPill.GotFocus += (_, _) => UpdateTopBar();
        PowerPill.LostFocus += (_, _) => DispatcherQueue.TryEnqueue(UpdateTopBar);
        SystemPill.LostFocus += (_, _) => DispatcherQueue.TryEnqueue(UpdateTopBar);
        DesktopPill.LostFocus += (_, _) => DispatcherQueue.TryEnqueue(UpdateTopBar);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            if (args.Pointer.PointerDeviceType == PointerDeviceType.Mouse) _input.MouseClicked();
        }), true);
        Root.PointerWheelChanged += (_, _) => _input.MouseWheel();
        Root.PreviewKeyDown += (_, args) =>
        {
            _keyFromPad = false;
            if (args.Key is >= VirtualKey.GamepadA and <= VirtualKey.GamepadRightThumbstickLeft)
            {
                args.Handled = true;
                return;
            }
            if (!IsPadKey(args.Key)) return;
            _keyFromPad = true;
            // The pad is read directly and is working: this key is a remapper's second copy of the same press.
            if (_lastPad.Live) args.Handled = true;
        };
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
        Home.Mode = _input.Mode;
    }

    private void StartPolling()
    {
        _pollTimer = DispatcherQueue.CreateTimer();
        _pollTimer.Interval = TimeSpan.FromMilliseconds(30);
        _pollTimer.Tick += (_, _) => PollController();
        _pollTimer.Start();
    }

    private bool IsForeground => NativeWindows.GetForegroundWindow() == _handle && AppWindow.IsVisible;

    private void PollController()
    {
        ControllerState pad;
        try { pad = _controller.Poll(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { return; }
        var previous = _previousHeld;
        _previousHeld = pad.Held;
        if (pad.Connected != _lastPad.Connected || pad.Name != _lastPad.Name)
        {
            _lastPad = pad;
            UpdateInputLabel();
            // A controller came or went: the batteries widget follows at once instead of at its next minute.
            if (_prefs.ShowWidgets && _prefs.ShowBatteries) _ = RefreshBatteriesAsync();
        }
        _lastPad = pad;
        UpdateControllerTest(pad);

        if (ShortcutChoices.Triggered(_prefs.ControllerShortcut, previous, pad.Held))
        {
            ToggleHome();
            return;
        }
        // The screenshot combination works from anywhere too, a game in front above all.
        if (ShortcutChoices.Triggered(_prefs.ScreenshotShortcut, previous, pad.Held))
        {
            _ = TakeScreenshotAsync();
            return;
        }
        if (ShortcutChoices.Triggered(_prefs.RecordingShortcut, previous, pad.Held))
        {
            _ = ToggleRecordingAsync();
            return;
        }
        if (!IsForeground || Root.XamlRoot is null) return;
        if (_input.Mode == InputMode.Controller) HideCursor();
        if (pad.Active)
        {
            if (Home.Family != pad.Family)
            {
                Home.Family = pad.Family;
                UpdateShortcutBar();
            }
            _input.ControllerUsed();
        }
        if (IntroVisible) return;

        var moves = _repeat.Moves(pad.Held, DateTimeOffset.Now);
        if (moves != 0) MoveFocus(moves);
        var pressed = pad.Pressed;
        if ((pressed & ControllerButtons.Confirm) != 0) Confirm();
        if ((pressed & ControllerButtons.Back) != 0) GoBack();
        if ((pressed & ControllerButtons.Y) != 0) OpenOptions();
        if ((pressed & ControllerButtons.Menu) != 0) ToggleSystem();
        if ((pressed & ControllerButtons.LeftShoulder) != 0) { if (ViewerOpen) StepGalleryViewer(-1); else StepCategory(-1); }
        if ((pressed & ControllerButtons.RightShoulder) != 0) { if (ViewerOpen) StepGalleryViewer(1); else StepCategory(1); }
    }

    private bool _capturing;

    /// <summary>
    /// Saves the screen in front into the gallery's folder (a "c0n50le" folder inside it), with the camera sound; the
    /// gallery picks it up at once.
    /// </summary>
    private async Task TakeScreenshotAsync()
    {
        if (_capturing) return;
        _capturing = true;
        try
        {
            var path = await ScreenCapture.SaveAsync(Path.Combine(GalleryFolder, "c0n50le"));
            AppLog.Write($"Screenshot: {path}");
            Sounds.Play(UiSound.Confirm);
            if (IsForeground) ShowToast(Strings.Get("ScreenshotSaved"));
            _galleryLoaded = null;
            if (_prefs.ShowWidgets && _prefs.ShowGallery) _ = LoadGalleryAsync();
        }
        catch (Exception ex)
        {
            AppLog.Write($"Screenshot non riuscito: {ex.Message}");
            if (IsForeground) ShowToast(Strings.Get("ScreenshotFailed"));
        }
        finally { _capturing = false; }
    }

    private ScreenRecorder? _recorder;
    private RecordingIndicator? _recordingIndicator;
    private bool _recordingBusy;

    private static string RecordingsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "c0n50le");

    /// <summary>
    /// Starts or stops recording the screen in front, with the pill on top while it runs. Works over games and the
    /// desktop alike; the file goes to Videos\c0n50le.
    /// </summary>
    private async Task ToggleRecordingAsync()
    {
        if (_recordingBusy) return;
        _recordingBusy = true;
        try
        {
            if (_recorder is { } running)
            {
                _recorder = null;
                _recordingIndicator?.Hide();
                var path = await running.StopAsync();
                AppLog.Write($"Registrazione salvata: {path}");
                Sounds.Play(UiSound.Back);
                if (IsForeground) ShowToast(Strings.Get("RecordingSaved"));
                return;
            }
            var foreground = NativeWindows.GetForegroundWindow();
            _recorder = await ScreenRecorder.StartAsync(RecordingsFolder);
            _recordingIndicator ??= new RecordingIndicator();
            _recordingIndicator.Show(foreground);
            AppLog.Write($"Registrazione avviata: {_recorder.Path}");
            Sounds.Play(UiSound.Confirm);
        }
        catch (Exception ex)
        {
            _recorder = null;
            _recordingIndicator?.Hide();
            AppLog.Write($"Registrazione non riuscita: {ex}");
            if (IsForeground) ShowToast(Strings.Get("RecordingFailed"));
        }
        finally { _recordingBusy = false; }
    }

    private void MoveFocus(int moves)
    {
        if (TourVisible) return;
        var direction = (moves & ControllerButtons.Up) != 0 ? FocusNavigationDirection.Up
            : (moves & ControllerButtons.Down) != 0 ? FocusNavigationDirection.Down
            : (moves & ControllerButtons.Left) != 0 ? FocusNavigationDirection.Left
            : FocusNavigationDirection.Right;
        var scope = ActiveLayer;
        var focused = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
        if (focused is null || !IsInside(focused, scope))
        {
            FocusFirst(scope);
            return;
        }
        if (scope == Stage && MoveAroundGallery(direction, focused))
        {
            Sounds.Play(UiSound.Move);
            return;
        }
        if (FocusManager.TryMoveFocus(direction, new FindNextElementOptions { SearchRoot = scope }))
            Sounds.Play(UiSound.Move);
    }

    /// <summary>The part of the screen focus may move in: the topmost open layer.</summary>
    private UIElement ActiveLayer =>
        AlertOpen ? AlertLayer
        : MenuOpen ? MenuLayer
        : SystemPage.Visibility == Visibility.Visible ? SystemPage
        : DetailsOpen ? DetailsPage
        : Stage;

    private static bool IsInside(DependencyObject element, DependencyObject scope)
    {
        for (var node = element; node is not null; node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, scope)) return true;
        return false;
    }

    private void FocusFirst(UIElement scope)
    {
        if (scope == Stage) FocusSelection();
        else if (scope == SystemPage) FocusCategory();
        else if (scope == DetailsPage) FocusDetails();
        else if (FocusManager.FindFirstFocusableElement(scope) is Control control) control.Focus(FocusState.Keyboard);
    }

    private void Confirm()
    {
        if (TourVisible && !AlertOpen) { TourAdvance(); return; }
        ReturnHotkey.Invoke(FocusManager.GetFocusedElement(Root.XamlRoot));
    }

    /// <summary>B / Esc: closes the topmost thing, and from the home goes back to the desktop.</summary>
    private void GoBack()
    {
        if (AlertOpen) { DismissAlert(); return; }
        if (ViewerOpen) { CloseGalleryViewer(); return; }
        if (TourVisible) { EndTour(); return; }
        if (MenuOpen) { CloseMenu(); return; }
        if (SystemPage.Visibility == Visibility.Visible) { GoBackInSystem(); return; }
        if (DetailsOpen) { CloseDetails(); return; }
        // On the home itself Back does nothing: leaving it is the app bar's or the shortcut's job, never a stray B.
    }

    private void OpenOptions()
    {
        if (IsOverlayOpen || PageOpen) return;
        OpenCardMenu();
    }

    private void ToggleSystem()
    {
        if (IsOverlayOpen || DetailsOpen) return;
        if (SystemPage.Visibility == Visibility.Visible) CloseSystem();
        else OpenSystem();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is >= VirtualKey.GamepadA and <= VirtualKey.GamepadRightThumbstickLeft)
        {
            // The controller is read directly; WinUI's own gamepad keys would move focus twice.
            args.Handled = true;
            return;
        }
        if (_keyFromPad) _input.ControllerUsed();
        else _input.KeyPressed();
        if (args.Handled) return;
        switch (args.Key)
        {
            case VirtualKey.Escape:
                GoBack();
                args.Handled = true;
                break;
            case VirtualKey.Application:
            case VirtualKey.F10 when IsShiftDown():
                OpenOptions();
                args.Handled = true;
                break;
            case VirtualKey.Left or VirtualKey.Right when ViewerOpen:
                StepGalleryViewer(args.Key == VirtualKey.Left ? -1 : 1);
                args.Handled = true;
                break;
            case VirtualKey.F1:
                ToggleSystem();
                args.Handled = true;
                break;
            case VirtualKey.Enter when TourVisible && !AlertOpen:
                TourAdvance();
                args.Handled = true;
                break;
        }
    }

    private bool _keyFromPad;

    /// <summary>
    /// A navigation key that a controller remapper typed for the pad: Steam's desktop layout above all, which turns the
    /// D-pad into arrows, ✕/A into Enter and ○/B into Esc while c0n50le reads the same pad. It is the controller in
    /// use, not the keyboard. Only keys injected by software count, only with a controller connected, and never while
    /// typing in a text box.
    /// </summary>
    private bool IsPadKey(VirtualKey key)
    {
        if (!_lastPad.Connected) return false;
        if (key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Left or VirtualKey.Right
            or VirtualKey.Enter or VirtualKey.Escape or VirtualKey.Space)) return false;
        if (Root.XamlRoot is not null && FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or PasswordBox or AutoSuggestBox)
            return false;
        return NativeInput.IsInjected();
    }

    private static bool IsShiftDown() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>The layout follows the device in use: hints and focus for the controller, buttons and pointer for the mouse.</summary>
    private void ApplyInputMode(InputMode mode)
    {
        Home.Mode = mode;
        UpdateCards();
        UpdateInputLabel();
        if (mode == InputMode.Controller)
        {
            HideCursor();
            var focused = Root.XamlRoot is null ? null : FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
            if (focused is null || !IsInside(focused, ActiveLayer))
            {
                if (focused is not null && IsInside(focused, ActiveLayer) && focused.Visibility == Visibility.Visible)
                    focused.Focus(FocusState.Keyboard);
                else FocusFirst(ActiveLayer);
            }
        }
        else RestoreCursor();
    }

    /// <summary>
    /// With the mouse, pointing at something gives it the focus, as the Siri Remote's touch surface does on tvOS: the same
    /// platter and lift show for mouse and controller, and there is never a second highlight.
    /// </summary>
    private void FocusUnderPointer(Windows.Foundation.Point point)
    {
        if (Root.XamlRoot is null || IntroVisible || TourVisible) return;
        var layer = ActiveLayer;
        foreach (var element in Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(point, Root))
        {
            if (element is not Button { IsEnabled: true, IsTabStop: true } button || !IsInside(button, layer)) continue;
            if (button.FocusState == FocusState.Unfocused) button.Focus(FocusState.Pointer);
            return;
        }
    }

    private void UpdateInputLabel()
    {
        Home.InputLabel = _input.Mode == InputMode.Controller
            ? (_lastPad.Name.Length > 0 ? _lastPad.Name : Strings.Get("Controller"))
            : Strings.Get("MouseKeyboard");
        Home.DisplayLabel = Displays.ActiveLabel(_handle, Strings.Language);
        UpdateTopBar();
        UpdateShortcutBar();
    }

    /// <summary>
    /// The pill at the top left: each shortcut that is on, with its icon and its keys. With the mouse the way back to
    /// the home is the keyboard's; with a controller, the pad's buttons in its own family's names.
    /// </summary>
    private void UpdateShortcutBar()
    {
        if (ShortcutItems is null) return;
        ShortcutItems.Children.Clear();
        var family = Home.Family;
        var controller = _input.Mode == InputMode.Controller;
        void Item(string glyph, string keys, string nameKey)
        {
            if (keys.Length == 0) return;
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
            item.Children.Add(new FontIcon
            {
                Glyph = glyph, FontSize = 22, VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeManager.Brush("TextSecondaryBrush")
            });
            item.Children.Add(new TextBlock
            {
                Text = keys, FontSize = 21, FontWeight = Microsoft.UI.Text.FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap, Foreground = ThemeManager.Brush("TextBrush")
            });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, $"{Strings.Get(nameKey)}: {keys}");
            ShortcutItems.Children.Add(item);
        }
        var keyboard = _prefs.KeyboardShortcut.Length > 0 ? $"Ctrl+Alt+{_prefs.KeyboardShortcut}" : "";
        var pad = _prefs.ControllerShortcut != 0 ? ButtonGlyphs.Combination(_prefs.ControllerShortcut, family) : "";
        Item("", controller ? (pad.Length > 0 ? pad : keyboard) : (keyboard.Length > 0 ? keyboard : pad),
            controller && pad.Length > 0 ? "ControllerShortcut" : "KeyboardShortcut");
        if (_prefs.ScreenshotShortcut != 0) Item("", ButtonGlyphs.Combination(_prefs.ScreenshotShortcut, family), "ScreenshotShortcut");
        if (_prefs.RecordingShortcut != 0) Item("", ButtonGlyphs.Combination(_prefs.RecordingShortcut, family), "RecordingShortcut");
        ShortcutBar.Visibility = ShortcutItems.Children.Count > 0 && TopBar.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTopBarPointer(Windows.Foundation.Point point)
    {
        var bounds = TopBar.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, TopBar.ActualWidth, TopBar.ActualHeight));
        _topBarPointerInside = bounds.Contains(point);
        UpdateTopBar();
    }

    private void UpdateTopBar()
    {
        var focused = Root.XamlRoot is null ? null : FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
        var expanded = _topBarPointerInside ||
                       (Home.IsControllerMode && focused is not null && IsInside(focused, TopBar));
        if (Home.IsAppBarExpanded == expanded) return;
        Home.IsAppBarExpanded = expanded;
        // Each side opens to the width of its text (capped, so the bar never runs across the screen) and fades in.
        AnimateDetail(InputDetail, InputDetailText, expanded, 380);
        AnimateDetail(DisplayDetail, DisplayDetailText, expanded, 620);
    }

    private void AnimateDetail(FrameworkElement host, TextBlock text, bool open, double maxWidth)
    {
        // The margin sits outside the text's own width: leave room for it, or the last letters are cut by the host.
        var margin = text.Margin.Left + text.Margin.Right;
        text.MaxWidth = maxWidth - margin;
        text.ClearValue(FrameworkElement.WidthProperty);
        text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var target = open ? Math.Ceiling(Math.Min(maxWidth, text.DesiredSize.Width)) + 1 : 0;
        // The text keeps its open width while the host slides, so it is revealed instead of re-trimmed on every frame.
        if (open) text.Width = Math.Max(0, target - margin);
        var duration = new Duration(TimeSpan.FromMilliseconds(Motion.Enabled(Motion.Reduce) ? 280 : 0));
        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        var width = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = target, Duration = duration, EasingFunction = ease, EnableDependentAnimation = true
        };
        var fade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = open ? 1 : 0, Duration = new Duration(TimeSpan.FromMilliseconds(Motion.Enabled(Motion.Reduce) ? (open ? 320 : 160) : 0)),
            EasingFunction = ease
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(width, host);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(width, "Width");
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, host);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        story.Children.Add(width);
        story.Children.Add(fade);
        story.Begin();
    }

    /// <summary>In controller mode the pointer disappears over the home; it comes back as soon as the mouse moves.</summary>
    private void HideCursor()
    {
        if (!IsForeground) return;
        _cursorHidden = true;
        CursorHider.Hide();
    }

    private void RestoreCursor()
    {
        if (!_cursorHidden) return;
        _cursorHidden = false;
        CursorHider.Show();
    }
}
