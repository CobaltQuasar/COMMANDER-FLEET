using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace LaunchCommander
{
    public partial class MainWindow : Window
    {
        private const int WmHotkey = 0x0312;
        private const int HotkeyToggleId = 0x4C43;

        private sealed class RowRefs
        {
            public CommanderAppDefinition Definition { get; set; } = new CommanderAppDefinition();
            public TextBlock StatusText { get; set; } = new TextBlock();
            public TextBlock PathText { get; set; } = new TextBlock();
            public Button ActionButton { get; set; } = new Button();
        }

        private readonly AppSettings _settings;
        private readonly Dictionary<string, RowRefs> _rows = new Dictionary<string, RowRefs>(StringComparer.Ordinal);
        private readonly DispatcherTimer _refreshTimer;

        private Forms.NotifyIcon? _trayIcon;
        private HwndSource? _hwndSource;
        private IntPtr _windowHandle;
        private bool _toggleHotkeyRegistered;
        private bool _hotkeyRegistrationFailed;
        private bool _capturingHotkey;
        private bool _exiting;
        private bool _trayHintShown;

        private bool _customMaximized;
        private Rect _preMaxBounds;

        public MainWindow()
        {
            _settings = SettingsStore.Load();

            InitializeComponent();

            try
            {
                Icon = BitmapFrame.Create(new Uri("pack://application:,,,/LaunchCommander.ico", UriKind.Absolute));
            }
            catch
            {
            }

            BiosUI.ApplyChrome(this);

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _refreshTimer.Tick += (_, _) => RefreshStatuses(updateInfo: false);

            ThemeManager.Changed += ThemeManager_Changed;
            BuildRootContextMenu();
            RenderApps();
            InitializeTray();

            new WindowInteropHelper(this).EnsureHandle();
            _windowHandle = new WindowInteropHelper(this).Handle;
            BiosUI.MakeSquareCorners(this);
            _hwndSource = HwndSource.FromHwnd(_windowHandle);
            _hwndSource?.AddHook(WndProc);
            _hotkeyRegistrationFailed = !RegisterConfiguredHotkey();

            Loaded += (_, _) =>
            {
                bool fromStartup =
                    Environment.GetCommandLineArgs().Any(arg =>
                        string.Equals(arg, "--startup", StringComparison.OrdinalIgnoreCase));
                if (!fromStartup)
                {
                    ShowTrayBalloon("Launch Commander",
                        "Running in the tray. Press " +
                        FormatHotkey(_settings.ToggleHotkeyModifiers, _settings.ToggleHotkeyKey) +
                        " or double-click the tray icon to open the app list.");
                }

                if (_hotkeyRegistrationFailed)
                {
                    ShowTrayBalloon("Hotkey unavailable",
                        "Could not register " + FormatHotkey(_settings.ToggleHotkeyModifiers, _settings.ToggleHotkeyKey) +
                        ". Open Settings (F12) to choose another hotkey.");
                }
            };
        }

        // ------------------------------------------------------------------
        // Show / hide
        // ------------------------------------------------------------------

        public void ShowViewer()
        {
            if (!IsVisible)
            {
                Show();
            }

            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            ForceForeground();
            RefreshStatuses(updateInfo: true);
            _refreshTimer.Start();
            RefreshButton.Focus();
        }

        public void HandleExternalOpen(List<string> lines)
        {
            ShowViewer();

            foreach (string line in lines)
            {
                CommanderAppDefinition? definition = AppCatalog.FindDefinition(line);
                if (definition != null)
                {
                    AppLaunchState? state = AppCatalog.GetStates()
                        .FirstOrDefault(s => s.Definition.Id == definition.Id);
                    if (state != null)
                    {
                        LaunchOrShow(state);
                    }

                    return;
                }
            }
        }

        private void ForceForeground()
        {
            ForceForegroundWindow(_windowHandle);
        }

        private static void ForceForegroundWindow(IntPtr target)
        {
            if (target == IntPtr.Zero)
            {
                return;
            }

            try
            {
                IntPtr foreground = NativeMethods.GetForegroundWindow();
                uint foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, out _);
                uint currentThread = NativeMethods.GetCurrentThreadId();
                bool attached = false;
                if (foregroundThread != 0 && foregroundThread != currentThread)
                {
                    attached = NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);
                }

                try
                {
                    NativeMethods.SetForegroundWindow(target);
                }
                finally
                {
                    if (attached)
                    {
                        NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
                    }
                }
            }
            catch
            {
            }
        }

        private void HideToTray()
        {
            if (_capturingHotkey)
            {
                _capturingHotkey = false;
                UpdateHotkeyUi();
            }

            SettingsOverlay.Visibility = Visibility.Collapsed;
            _refreshTimer.Stop();
            Hide();
        }

        private void HideButton_Click(object sender, RoutedEventArgs e)
        {
            HideToTray();
            ShowTrayHintOnce();
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void ShowTrayHintOnce()
        {
            if (_trayHintShown)
            {
                return;
            }

            _trayHintShown = true;
            ShowTrayBalloon("Launch Commander is still running",
                "Use the tray icon or " + FormatHotkey(_settings.ToggleHotkeyModifiers, _settings.ToggleHotkeyKey) + " to bring it back.");
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleCustomMaximize();
                e.Handled = true;
                return;
            }

            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch
                {
                }
            }
        }

        private void ToggleCustomMaximize()
        {
            if (_customMaximized)
            {
                _customMaximized = false;
                Left = _preMaxBounds.Left;
                Top = _preMaxBounds.Top;
                Width = _preMaxBounds.Width;
                Height = _preMaxBounds.Height;
            }
            else
            {
                _preMaxBounds = new Rect(Left, Top, Width, Height);
                _customMaximized = true;
                Rect area = SystemParameters.WorkArea;
                Left = area.Left;
                Top = area.Top;
                Width = area.Width;
                Height = area.Height;
            }
        }

        private void ResizeGrip_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
        {
            if (_customMaximized)
            {
                return;
            }

            Width = Math.Max(MinWidth, Width + e.HorizontalChange);
            Height = Math.Max(MinHeight, Height + e.VerticalChange);
        }

        // ------------------------------------------------------------------
        // App rows
        // ------------------------------------------------------------------

        private void RenderApps()
        {
            AppsPanel.Children.Clear();
            _rows.Clear();

            foreach (AppLaunchState state in AppCatalog.GetStates())
            {
                CommanderAppDefinition definition = state.Definition;

                var nameText = new TextBlock
                {
                    Text = definition.DisplayName,
                    FontSize = 16,
                    Foreground = ThemeManager.TextPrimary
                };
                var detailText = new TextBlock
                {
                    Text = definition.Description + "   ·   " + definition.HotkeyText,
                    FontSize = 12,
                    FontWeight = FontWeights.Normal,
                    Foreground = ThemeManager.TextSecondary,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                var pathText = new TextBlock
                {
                    FontSize = 11,
                    FontWeight = FontWeights.Normal,
                    Foreground = ThemeManager.TextSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 3, 0, 0)
                };

                var left = new StackPanel();
                left.Children.Add(nameText);
                left.Children.Add(detailText);
                left.Children.Add(pathText);

                var statusText = new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    FontSize = 12
                };

                var actionButton = new Button
                {
                    Style = (Style)FindResource("BiosButtonStyle"),
                    Width = 96,
                    Height = 28,
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(0, 6, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                CommanderAppDefinition captured = definition;
                actionButton.Click += (_, _) =>
                {
                    AppLaunchState? current = AppCatalog.GetStates()
                        .FirstOrDefault(s => s.Definition.Id == captured.Id);
                    if (current != null)
                    {
                        LaunchOrShow(current);
                    }
                };

                var right = new StackPanel();
                right.Children.Add(statusText);
                right.Children.Add(actionButton);

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(left, 0);
                Grid.SetColumn(right, 1);
                grid.Children.Add(left);
                grid.Children.Add(right);

                var border = new Border
                {
                    Background = ThemeManager.TileFill,
                    BorderBrush = ThemeManager.SubtleBorder,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = grid
                };
                border.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount == 2)
                    {
                        AppLaunchState? current = AppCatalog.GetStates()
                            .FirstOrDefault(s => s.Definition.Id == captured.Id);
                        if (current != null)
                        {
                            LaunchOrShow(current);
                        }

                        e.Handled = true;
                    }
                };

                AppsPanel.Children.Add(border);
                _rows[definition.Id] = new RowRefs
                {
                    Definition = definition,
                    StatusText = statusText,
                    PathText = pathText,
                    ActionButton = actionButton
                };
            }

            RefreshStatuses(updateInfo: false);
        }

        private void RefreshStatuses(bool updateInfo)
        {
            List<AppLaunchState> states = AppCatalog.GetStates();
            int runningCount = 0;

            foreach (AppLaunchState state in states)
            {
                if (!_rows.TryGetValue(state.Definition.Id, out RowRefs? row))
                {
                    continue;
                }

                if (state.IsRunning)
                {
                    runningCount++;
                    row.StatusText.Text = "RUNNING" +
                        (state.ProcessId.HasValue ? " · PID " + state.ProcessId.Value : string.Empty);
                    row.StatusText.Foreground = ThemeManager.Accent;
                    row.ActionButton.Content = "SHOW";
                    row.ActionButton.IsEnabled = true;
                }
                else
                {
                    row.StatusText.Text = "NOT RUNNING";
                    row.StatusText.Foreground = ThemeManager.TextSecondary;
                    row.ActionButton.Content = "LAUNCH";
                    row.ActionButton.IsEnabled = state.CanLaunch;
                }

                row.PathText.Text = state.ExePath ?? ("Not found — expected " + state.Definition.ExpectedRelativePath);
            }

            CountText.Text = runningCount + " / " + states.Count + " RUNNING";
            if (updateInfo)
            {
                UpdateInfo(runningCount + " of " + states.Count +
                           " Commander apps are running. LAUNCH starts one that is not; SHOW brings a running one forward.");
            }
        }

        private void LaunchOrShow(AppLaunchState state)
        {
            CommanderAppDefinition definition = state.Definition;

            if (state.IsRunning)
            {
                // A visible main window can simply be focused. Tray-hidden
                // apps (Calc/Clip/etc.) have no visible window to focus, so
                // re-invoke their exe: every Commander app is single-instance
                // and surfaces itself on a second launch.
                if (state.HasWindow)
                {
                    ForceForegroundWindow(state.MainWindowHandle);
                }
                else if (state.CanLaunch)
                {
                    StartExe(state.ExePath!);
                }
                else
                {
                    UpdateInfo(definition.DisplayName + " is running (PID " + state.ProcessId + "), but its window could not be located.");
                    return;
                }

                UpdateInfo("Showing " + definition.DisplayName + ".");
                return;
            }

            if (!state.CanLaunch || string.IsNullOrWhiteSpace(state.ExePath))
            {
                string distRoot = AppCatalog.FindDistRoot() ?? @"the repo dist folder";
                BiosDialogs.Error(this, "LAUNCH COMMANDER",
                    "Could not find " + definition.ExeFileName + ".\n\n" +
                    "Expected it under " + distRoot + "\\" + definition.FolderName + "\\.\n" +
                    "Run scripts\\publish-all.ps1 from the COMMANDER repo to build every app there.");
                UpdateInfo(definition.DisplayName + " was not found. Publish the apps into the dist folder first.");
                return;
            }

            try
            {
                StartExe(state.ExePath);
                UpdateInfo("Launched " + definition.DisplayName + ".");
                Dispatcher.BeginInvoke(new Action(() => RefreshStatuses(updateInfo: false)),
                    System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                BiosDialogs.Error(this, "LAUNCH COMMANDER", ShortError(ex));
                UpdateInfo("Launch failed for " + definition.DisplayName + ": " + ShortError(ex));
            }
        }

        private static Process StartExe(string path)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = path,
                WorkingDirectory = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory,
                UseShellExecute = true
            };
            Process? process = Process.Start(startInfo);
            return process ?? throw new InvalidOperationException("Could not start " + path + ".");
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshStatuses(updateInfo: true);
        }

        private void OpenDistFolderButton_Click(object sender, RoutedEventArgs e)
        {
            OpenFolder(AppCatalog.FindDistRoot());
        }

        private void OpenFolder(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                BiosDialogs.Error(this, "LAUNCH COMMANDER",
                    "Could not find the dist folder.\n\nLaunch Commander expects the published apps in the COMMANDER repo layout (dist\\<App>\\<Exe>).");
                return;
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + folder + "\"",
                    UseShellExecute = true
                };
                using Process? process = Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                BiosDialogs.Error(this, "LAUNCH COMMANDER", ShortError(ex));
            }
        }

        private void UpdateInfo(string text)
        {
            InfoText.Text = text;
        }

        // ------------------------------------------------------------------
        // Keyboard
        // ------------------------------------------------------------------

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_capturingHotkey)
            {
                HandleHotkeyCaptureKey(e);
                return;
            }

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = Keyboard.Modifiers;

            if (SettingsOverlay.Visibility == Visibility.Visible)
            {
                if (key == Key.Escape || key == Key.F12)
                {
                    HideSettings();
                    e.Handled = true;
                }

                return;
            }

            if (key == Key.F1)
            {
                ShowHelp();
                e.Handled = true;
                return;
            }

            if (key == Key.F12)
            {
                OpenSettings();
                e.Handled = true;
                return;
            }

            if (key == Key.Escape)
            {
                HideToTray();
                e.Handled = true;
                return;
            }

            if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
            {
                return;
            }

            if (key == Key.R)
            {
                RefreshStatuses(updateInfo: true);
                e.Handled = true;
            }
        }

        private void ShowHelp()
        {
            string text =
                "LAUNCH COMMANDER lives in the system tray and opens a window\n" +
                "listing every Commander app, so you can start whichever ones\n" +
                "are not already running.\n\n" +
                "OPENING THIS WINDOW\n" +
                "- Alt+L (rebindable in Settings): show / hide\n" +
                "- Double-click the tray icon, or run LaunchCommander.exe again\n" +
                "- Close button or Esc hides it to the tray; it keeps running\n\n" +
                "LAUNCH / SHOW\n" +
                "- LAUNCH (app not running): starts the published .exe.\n" +
                "- SHOW (app running): focuses its window, or re-invokes the\n" +
                "  app so tray-resident apps (Calc, Clip, ...) pop up.\n" +
                "- Double-click a row does the same thing.\n" +
                "- Command line: LaunchCommander.exe FileCommander\n" +
                "  opens this window and launches/shows that app.\n\n" +
                "WHERE THE APPS ARE FOUND\n" +
                "- Next to this exe in the repo publish layout:\n" +
                "    dist\\<App>\\<App>.exe   (use scripts\\publish-all.ps1)\n" +
                "- The path of the already-running app, if any.\n" +
                "- The app's own folder in the original archive layout.\n" +
                "- Its HKCU Run entry, if Start with Windows was enabled there.\n" +
                "- If an app is not found, its LAUNCH button stays disabled.\n\n" +
                "OTHER KEYS\n" +
                "- R: refresh statuses      F12: settings      F1: help\n" +
                "- F12 settings: shared theme, Start with Windows, hotkey.\n" +
                "- Statuses refresh automatically while this window is open.\n\n" +
                "DATA\n" +
                "- Settings: %APPDATA%\\LaunchCommander\\settings.json\n" +
                "- Shared theme: %APPDATA%\\Commander Fleet\\theme.json";

            BiosDialogs.Help(this, "LAUNCH COMMANDER - HELP", text);
        }

        // ------------------------------------------------------------------
        // Settings
        // ------------------------------------------------------------------

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            OpenSettings();
        }

        private void OpenSettings()
        {
            SettingsOverlay.Visibility = Visibility.Visible;
            _capturingHotkey = false;
            RebuildSettingsOptions();
            UpdateHotkeyUi();
            HotkeyStatusText.Text = "Current global hotkey: " +
                FormatHotkey(_settings.ToggleHotkeyModifiers, _settings.ToggleHotkeyKey) +
                (_hotkeyRegistrationFailed ? "  (not registered - already in use?)" : string.Empty);
        }

        private void HideSettings()
        {
            _capturingHotkey = false;
            SettingsOverlay.Visibility = Visibility.Collapsed;
            UpdateHotkeyUi();
        }

        private void CloseSettings_Click(object sender, RoutedEventArgs e)
        {
            HideSettings();
        }

        private void SettingsOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, SettingsOverlay))
            {
                HideSettings();
                e.Handled = true;
            }
        }

        private void RebuildSettingsOptions()
        {
            ThemeOptionsPanel.Children.Clear();
            foreach (ThemePalette palette in ThemePalette.All)
            {
                string id = palette.Id;
                ThemeOptionsPanel.Children.Add(MakeOption(
                    (id == ThemeManager.Current.Id ? "> " : "  ") + palette.DisplayName.ToUpperInvariant(),
                    id == ThemeManager.Current.Id,
                    124,
                    () =>
                    {
                        ThemeManager.SetTheme(id);
                        _settings.ThemeId = id;
                        SettingsStore.Save(_settings);
                    }));
            }

            BehaviorOptionsPanel.Children.Clear();
            bool startupOn = StartupManager.IsEnabled();
            BehaviorOptionsPanel.Children.Add(MakeOption(
                "START WITH WINDOWS: " + (startupOn ? "ON" : "OFF"), startupOn, 270, ToggleStartup));

            DataText.Text = "Settings: " + SettingsStore.SettingsFilePath + "\n" +
                            "Shared theme: " + ThemeSync.SharedFilePath + " (" + ThemeManager.Current.DisplayName + ")\n" +
                            "Dist folder: " + (AppCatalog.FindDistRoot() ?? "(not found - expected dist\\<App>\\<Exe>)");
        }

        private static Button MakeOption(string text, bool active, double width, Action onClick)
        {
            Button button = FormHelpers.CreateOptionButton(text, width);
            if (active)
            {
                button.Background = ThemeManager.Accent;
                button.Foreground = ThemeManager.SelectionText;
            }

            button.Click += (_, _) => onClick();
            return button;
        }

        private void ToggleStartup()
        {
            bool enable = !StartupManager.IsEnabled();
            if (!StartupManager.SetEnabled(enable))
            {
                BiosDialogs.Error(this, "LAUNCH COMMANDER", "Could not update the Windows startup entry.");
                return;
            }

            _settings.StartWithWindows = enable;
            SettingsStore.Save(_settings);
            RebuildSettingsOptions();
        }

        private void ThemeManager_Changed(object? sender, EventArgs e)
        {
            RenderApps();
            if (SettingsOverlay.Visibility == Visibility.Visible)
            {
                RebuildSettingsOptions();
            }
        }

        // ------------------------------------------------------------------
        // Hotkey capture and registration
        // ------------------------------------------------------------------

        private void HotkeyButton_Click(object sender, RoutedEventArgs e)
        {
            _capturingHotkey = true;
            UpdateHotkeyUi();
            HotkeyStatusText.Text = "Press the new hotkey now (Alt and/or Shift + key). Esc cancels.";
        }

        private void HandleHotkeyCaptureKey(KeyEventArgs e)
        {
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = Keyboard.Modifiers;

            if (key == Key.Escape && modifiers == ModifierKeys.None)
            {
                _capturingHotkey = false;
                UpdateHotkeyUi();
                HotkeyStatusText.Text = "Hotkey unchanged: " +
                    FormatHotkey(_settings.ToggleHotkeyModifiers, _settings.ToggleHotkeyKey);
                return;
            }

            if (IsModifierKey(key))
            {
                HotkeyStatusText.Text = "Press a non-modifier key with Alt and/or Shift...";
                return;
            }

            if ((modifiers & (ModifierKeys.Control | ModifierKeys.Windows)) != 0)
            {
                HotkeyStatusText.Text = "Ctrl and Windows keys are not allowed. Use Alt and/or Shift.";
                return;
            }

            uint mods = 0;
            if ((modifiers & ModifierKeys.Alt) != 0)
            {
                mods |= 0x0001;
            }

            if ((modifiers & ModifierKeys.Shift) != 0)
            {
                mods |= 0x0004;
            }

            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk <= 0)
            {
                HotkeyStatusText.Text = "That key cannot be used. Try a letter, digit, or F-key.";
                return;
            }

            if (mods == 0)
            {
                HotkeyStatusText.Text = "Include Alt or Shift.";
                return;
            }

            if ((mods & 0x0001) != 0 && (vk == 0x73 || vk == 0x09 || vk == 0x1B || vk == 0x20))
            {
                HotkeyStatusText.Text = "Alt+F4 / Alt+Tab / Alt+Esc / Alt+Space are reserved by Windows.";
                return;
            }

            bool ok = TryApplyHotkey((int)mods, vk);
            _capturingHotkey = false;
            UpdateHotkeyUi();
            HotkeyStatusText.Text = ok
                ? "Global hotkey set to " + FormatHotkey((int)mods, vk) + "."
                : "That hotkey is already in use. Keeping " +
                  FormatHotkey(_settings.ToggleHotkeyModifiers, _settings.ToggleHotkeyKey) + ".";
        }

        private static bool IsModifierKey(Key key)
        {
            return key is Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or
                Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin or Key.System;
        }

        private void UpdateHotkeyUi()
        {
            if (HotkeyButton == null)
            {
                return;
            }

            HotkeyButton.Content = _capturingHotkey
                ? "PRESS KEYS... (ESC CANCELS)"
                : "REBIND HOTKEY  [" + FormatHotkey(_settings.ToggleHotkeyModifiers, _settings.ToggleHotkeyKey) + "]";
        }

        private bool TryApplyHotkey(int modifiers, int virtualKey)
        {
            int oldModifiers = _settings.ToggleHotkeyModifiers;
            int oldKey = _settings.ToggleHotkeyKey;

            _settings.ToggleHotkeyModifiers = modifiers;
            _settings.ToggleHotkeyKey = virtualKey;
            if (RegisterConfiguredHotkey())
            {
                SettingsStore.Save(_settings);
                return true;
            }

            _settings.ToggleHotkeyModifiers = oldModifiers;
            _settings.ToggleHotkeyKey = oldKey;
            RegisterConfiguredHotkey();
            return false;
        }

        private bool RegisterConfiguredHotkey()
        {
            if (_windowHandle == IntPtr.Zero)
            {
                return false;
            }

            UnregisterCurrentHotkey();
            _toggleHotkeyRegistered = NativeMethods.RegisterHotKey(
                _windowHandle, HotkeyToggleId,
                (uint)(_settings.ToggleHotkeyModifiers | NativeMethods.ModNoRepeat),
                (uint)_settings.ToggleHotkeyKey);
            _hotkeyRegistrationFailed = !_toggleHotkeyRegistered;
            return _toggleHotkeyRegistered;
        }

        private void UnregisterCurrentHotkey()
        {
            if (_toggleHotkeyRegistered && _windowHandle != IntPtr.Zero)
            {
                NativeMethods.UnregisterHotKey(_windowHandle, HotkeyToggleId);
            }

            _toggleHotkeyRegistered = false;
        }

        private static string FormatHotkey(int modifiers, int virtualKey)
        {
            var parts = new List<string>();
            if ((modifiers & 0x0001) != 0)
            {
                parts.Add("Alt");
            }

            if ((modifiers & 0x0004) != 0)
            {
                parts.Add("Shift");
            }

            if ((modifiers & 0x0002) != 0)
            {
                parts.Add("Ctrl");
            }

            if ((modifiers & 0x0008) != 0)
            {
                parts.Add("Win");
            }

            parts.Add(KeyNameFromVirtualKey(virtualKey));
            return string.Join("+", parts);
        }

        private static string KeyNameFromVirtualKey(int vk)
        {
            if (vk >= 0x30 && vk <= 0x39)
            {
                return ((char)vk).ToString();
            }

            if (vk >= 0x41 && vk <= 0x5A)
            {
                return ((char)vk).ToString();
            }

            if (vk >= 0x70 && vk <= 0x87)
            {
                return "F" + (vk - 0x6F);
            }

            try
            {
                return KeyInterop.KeyFromVirtualKey(vk).ToString();
            }
            catch
            {
                return "Key" + vk;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotkey && wParam.ToInt32() == HotkeyToggleId && !_capturingHotkey)
            {
                if (IsVisible && IsActive && WindowState != WindowState.Minimized &&
                    SettingsOverlay.Visibility != Visibility.Visible)
                {
                    HideToTray();
                }
                else
                {
                    ShowViewer();
                }

                handled = true;
            }

            return IntPtr.Zero;
        }

        // ------------------------------------------------------------------
        // Context menu / tray / lifecycle
        // ------------------------------------------------------------------

        private void BuildRootContextMenu()
        {
            var menu = new ContextMenu();
            AddMenuItem(menu, "Show Launch Commander", ShowViewer);
            AddMenuItem(menu, "Refresh Statuses", () => RefreshStatuses(updateInfo: true));
            AddMenuItem(menu, "Open Dist Folder", () => OpenFolder(AppCatalog.FindDistRoot()));
            menu.Items.Add(CreateMenuSeparator());
            AddMenuItem(menu, "Settings...", OpenSettings);
            AddMenuItem(menu, "Hide to Tray", HideToTray);
            AddMenuItem(menu, "Exit", ExitApplication);
            RootBorder.ContextMenu = menu;
        }

        private static void AddMenuItem(ContextMenu menu, string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        private Separator CreateMenuSeparator()
        {
            return new Separator { Style = (Style)FindResource("BiosMenuSeparatorStyle") };
        }

        private void InitializeTray()
        {
            try
            {
                Drawing.Icon icon = LoadTrayIcon();
                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add("Show Launch Commander", null, (_, _) => ShowViewer());
                menu.Items.Add("Refresh Statuses", null, (_, _) => RefreshStatuses(updateInfo: true));
                menu.Items.Add("Settings...", null, (_, _) =>
                {
                    ShowViewer();
                    OpenSettings();
                });
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("Exit", null, (_, _) => ExitApplication());

                _trayIcon = new Forms.NotifyIcon
                {
                    Icon = icon,
                    Text = "Launch Commander",
                    ContextMenuStrip = menu,
                    Visible = true
                };
                _trayIcon.DoubleClick += (_, _) => ShowViewer();
            }
            catch
            {
                _trayIcon = null;
            }
        }

        private static Drawing.Icon LoadTrayIcon()
        {
            try
            {
                string path = StartupManager.ExecutablePath;
                if (File.Exists(path))
                {
                    Drawing.Icon? icon = Drawing.Icon.ExtractAssociatedIcon(path);
                    if (icon != null)
                    {
                        return icon;
                    }
                }
            }
            catch
            {
            }

            return Drawing.SystemIcons.Application;
        }

        private void ShowTrayBalloon(string title, string text)
        {
            if (_trayIcon == null)
            {
                return;
            }

            try
            {
                _trayIcon.ShowBalloonTip(3500, title, text, Forms.ToolTipIcon.Info);
            }
            catch
            {
            }
        }

        private void ExitApplication()
        {
            _exiting = true;
            Application.Current.Shutdown();
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (!_exiting)
            {
                e.Cancel = true;
                HideToTray();
                ShowTrayHintOnce();
            }
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            _refreshTimer.Stop();
            ThemeManager.Changed -= ThemeManager_Changed;
            UnregisterCurrentHotkey();
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
        }

        // ------------------------------------------------------------------
        // Misc helpers
        // ------------------------------------------------------------------

        private static string ShortError(Exception ex)
        {
            string message = ex.GetBaseException().Message;
            if (string.IsNullOrWhiteSpace(message))
            {
                message = ex.Message;
            }

            message = message.Replace("\r", " ").Replace("\n", " ").Trim();
            return message.Length > 140 ? message[..140] + "..." : message;
        }
    }
}
