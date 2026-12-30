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
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace RemoteCommander
{
    public partial class MainWindow : Window
    {
        private const int WmHotkey = 0x0312;
        private const int HotkeyToggleId = 0x5243;

        private readonly AppSettings _settings;
        private readonly List<ConnectionProfile> _profiles = new();

        private Forms.NotifyIcon? _trayIcon;
        private HwndSource? _hwndSource;
        private IntPtr _windowHandle;
        private bool _toggleHotkeyRegistered;
        private bool _hotkeyRegistrationFailed;
        private bool _capturingHotkey;
        private bool _exiting;
        private bool _trayHintShown;

        private Guid? _selectedId;
        private bool _customMaximized;
        private Rect _preMaxBounds;

        private Guid _editingId = Guid.Empty;
        private ConnectionProfile _editor = new ConnectionProfile();

        public MainWindow()
        {
            _settings = SettingsStore.Load();
            _profiles.AddRange(ConnectionStore.Load());

            InitializeComponent();

            try
            {
                Icon = BitmapFrame.Create(new Uri("pack://application:,,,/RemoteCommander.ico", UriKind.Absolute));
            }
            catch
            {
            }

            BiosUI.ApplyChrome(this);

            foreach (ConnectionProfile profile in _profiles)
            {
                try
                {
                    ConnectionStore.WriteRdpFile(profile);
                }
                catch
                {
                }
            }

            ThemeManager.Changed += ThemeManager_Changed;
            BuildRootContextMenu();
            BuildListContextMenu();
            InitializeTray();
            RenderConnections(_profiles.FirstOrDefault()?.Id);
            UpdateInfo(_profiles.Count == 0
                ? "No saved connections. Press Ctrl+N to create one, or type a host in QUICK and press Enter."
                : "Ready. Select a connection and press Enter to connect.");

            new WindowInteropHelper(this).EnsureHandle();
            _windowHandle = new WindowInteropHelper(this).Handle;
            BiosUI.MakeSquareCorners(this);
            _hwndSource = HwndSource.FromHwnd(_windowHandle);
            _hwndSource?.AddHook(WndProc);
            _hotkeyRegistrationFailed = !RegisterConfiguredHotkey();

            Loaded += (_, _) =>
            {
                if (Application.Current is App app)
                {
                    List<string> paths = app.TakePendingOpenPaths();
                    if (paths.Count > 0)
                    {
                        HandleExternalOpen(paths);
                    }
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
            ConnectionsList.Focus();
        }

        private void ForceForeground()
        {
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
                    Activate();
                    if (_windowHandle != IntPtr.Zero)
                    {
                        NativeMethods.SetForegroundWindow(_windowHandle);
                    }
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
            EditorOverlay.Visibility = Visibility.Collapsed;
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
            ShowTrayBalloon("Remote Commander is still running",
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
        // List and details
        // ------------------------------------------------------------------

        private ConnectionProfile? SelectedProfile
        {
            get
            {
                // Prefer the live ListBox selection; _selectedId is only a
                // fallback while the list is being rebuilt (SelectedItem null).
                if (ConnectionsList.SelectedItem is ListBoxItem item &&
                    item.Tag is ConnectionProfile selected)
                {
                    return selected;
                }

                if (_selectedId.HasValue)
                {
                    return _profiles.FirstOrDefault(p => p.Id == _selectedId.Value);
                }

                return null;
            }
        }

        private void RenderConnections(Guid? selectId)
        {
            _profiles.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            ConnectionsList.Items.Clear();
            foreach (ConnectionProfile profile in _profiles)
            {
                var item = new ListBoxItem
                {
                    Tag = profile,
                    Style = (Style)FindResource("BiosCursorItemStyle")
                };

                var panel = new StackPanel();
                panel.Children.Add(new TextBlock
                {
                    Text = profile.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                panel.Children.Add(new TextBlock
                {
                    Text = profile.AddressText + (string.IsNullOrWhiteSpace(profile.Username)
                        ? string.Empty
                        : "  ·  " + profile.Username),
                    FontSize = 11,
                    FontWeight = FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0)
                });

                item.Content = new Border
                {
                    Padding = new Thickness(8, 5, 8, 5),
                    Child = panel
                };
                ConnectionsList.Items.Add(item);
            }

            CountText.Text = _profiles.Count.ToString();
            EmptyPanel.Visibility = _profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DetailsPanel.Visibility = _profiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            Guid? wanted = selectId ?? _selectedId ?? _profiles.FirstOrDefault()?.Id;
            ListBoxItem? toSelect = null;
            foreach (object raw in ConnectionsList.Items)
            {
                if (raw is ListBoxItem candidate &&
                    candidate.Tag is ConnectionProfile candidateProfile &&
                    candidateProfile.Id == wanted)
                {
                    toSelect = candidate;
                    break;
                }
            }

            toSelect ??= ConnectionsList.Items.OfType<ListBoxItem>().FirstOrDefault();
            ConnectionsList.SelectedItem = toSelect;
            if (toSelect?.Tag is ConnectionProfile selected)
            {
                _selectedId = selected.Id;
            }

            UpdateDetails();
            UpdateActionButtons();
            RefreshListItemColors();
        }

        private void RefreshListItemColors()
        {
            foreach (object raw in ConnectionsList.Items)
            {
                if (raw is not ListBoxItem item ||
                    item.Content is not Border border ||
                    border.Child is not StackPanel panel ||
                    panel.Children.Count < 2)
                {
                    continue;
                }

                bool selected = item.IsSelected;
                if (panel.Children[0] is TextBlock name)
                {
                    name.Foreground = selected ? ThemeManager.SelectionText : ThemeManager.TextPrimary;
                }

                if (panel.Children[1] is TextBlock address)
                {
                    address.Foreground = selected ? ThemeManager.SelectionText : ThemeManager.TextSecondary;
                }
            }
        }

        private void ConnectionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ConnectionProfile? selected = SelectedProfile;
            _selectedId = selected?.Id;
            RefreshListItemColors();
            UpdateDetails();
            UpdateActionButtons();
        }

        private void ConnectionsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SelectedProfile != null)
            {
                ConnectSelected();
                e.Handled = true;
            }
        }

        private void UpdateDetails()
        {
            ConnectionProfile? profile = SelectedProfile;
            if (profile == null)
            {
                TitleFileText.Text = "NO CONNECTION";
                Title = "REMOTE COMMANDER";
                DetailsNameText.Text = "NO CONNECTION";
                DetailsAddressText.Text = string.Empty;
                DetailsUserText.Text = "Create a connection to get started.";
                DetailsDisplayText.Text = "—";
                DetailsOptionsText.Text = "—";
                DetailsNotesText.Text = "—";
                DetailsFileText.Text = ConnectionStore.RdpFolderPath;
                DetailsLastText.Text = "Never";
                return;
            }

            TitleFileText.Text = profile.Name;
            Title = "REMOTE COMMANDER - " + profile.Name;
            DetailsNameText.Text = profile.Name;
            DetailsAddressText.Text = profile.AddressText;

            string user = !string.IsNullOrWhiteSpace(profile.Domain)
                ? profile.Domain + "\\" + profile.Username
                : profile.Username;
            DetailsUserText.Text = string.IsNullOrWhiteSpace(user)
                ? "(use a credential saved in Windows, or be prompted)"
                : user;
            DetailsDisplayText.Text = profile.FullScreen
                ? "FULL SCREEN"
                : "WINDOWED  " + profile.Width + " x " + profile.Height;
            DetailsOptionsText.Text = string.Join("  |  ", new[]
            {
                profile.AudioText,
                "Clipboard " + OnOff(profile.RedirectClipboard),
                "Printers " + OnOff(profile.RedirectPrinters),
                "Drives " + OnOff(profile.RedirectDrives),
                "Smart sizing " + OnOff(profile.SmartSizing),
                "Admin session " + OnOff(profile.AdminSession)
            });
            DetailsNotesText.Text = string.IsNullOrWhiteSpace(profile.Notes) ? "—" : profile.Notes;
            DetailsFileText.Text = ConnectionStore.PathFor(profile);
            DetailsLastText.Text = profile.LastConnectedUtc.HasValue
                ? profile.LastConnectedUtc.Value.ToLocalTime().ToString("g")
                : "Never";
        }

        private void UpdateActionButtons()
        {
            bool hasSelection = SelectedProfile != null;
            ConnectButton.IsEnabled = hasSelection;
            EditButton.IsEnabled = hasSelection;
            DuplicateButton.IsEnabled = hasSelection;
            DeleteButton.IsEnabled = hasSelection;
            NewButton.IsEnabled = true;
        }

        private static string OnOff(bool value) => value ? "ON" : "OFF";

        private void UpdateInfo(string text)
        {
            InfoText.Text = text;
        }

        // ------------------------------------------------------------------
        // Connect / launch
        // ------------------------------------------------------------------

        private static string MstscPath =>
            Path.Combine(Environment.SystemDirectory, "mstsc.exe");

        private static Process LaunchMstsc(string? rdpPath)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = File.Exists(MstscPath) ? MstscPath : "mstsc.exe",
                UseShellExecute = false
            };
            if (!string.IsNullOrWhiteSpace(rdpPath))
            {
                startInfo.Arguments = "\"" + rdpPath + "\"";
            }

            Process? process = Process.Start(startInfo);
            return process ?? throw new InvalidOperationException("Windows Remote Desktop (mstsc.exe) could not be started.");
        }

        private void MstscButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using Process process = LaunchMstsc(null);
                UpdateInfo("Opened the built-in Windows Remote Desktop app.");
            }
            catch (Exception ex)
            {
                BiosDialogs.Error(this, "REMOTE COMMANDER", ShortError(ex));
            }
        }

        private void ConnectButton_Click(object sender, RoutedEventArgs e)
        {
            ConnectSelected();
        }

        private void ConnectSelected()
        {
            ConnectionProfile? profile = SelectedProfile;
            if (profile == null)
            {
                UpdateInfo("Select a saved connection first, or create one with Ctrl+N.");
                return;
            }

            ConnectProfile(profile);
        }

        private void ConnectProfile(ConnectionProfile profile)
        {
            string rdpPath;
            try
            {
                rdpPath = ConnectionStore.WriteRdpFile(profile);
                using Process process = LaunchMstsc(rdpPath);
            }
            catch (Exception ex)
            {
                UpdateInfo("Could not connect to " + profile.Name + ": " + ShortError(ex));
                BiosDialogs.Error(this, "REMOTE COMMANDER",
                    "Could not start Remote Desktop for " + profile.Name + ".\n\n" + ShortError(ex));
                return;
            }

            profile.LastConnectedUtc = DateTime.UtcNow;
            ConnectionStore.Save(_profiles);
            RenderConnections(profile.Id);
            string name = profile.Name;
            HideToTray();
            ShowTrayBalloon("Remote Commander", "Connecting to " + name + " ...");
        }

        private void QuickConnectButton_Click(object sender, RoutedEventArgs e)
        {
            QuickConnect();
        }

        private void QuickConnect()
        {
            if (!ConnectionStore.TryParseAddress(QuickHostBox.Text, out string host, out int port, out string error))
            {
                UpdateInfo("Quick connect: " + (string.IsNullOrWhiteSpace(error) ? "enter a host or IP address." : error));
                QuickHostBox.Focus();
                QuickHostBox.SelectAll();
                return;
            }

            var profile = new ConnectionProfile
            {
                Id = Guid.NewGuid(),
                Name = "Quick Connect",
                Host = host,
                Port = port
            };

            try
            {
                Directory.CreateDirectory(ConnectionStore.RdpFolderPath);
                string path = Path.Combine(ConnectionStore.RdpFolderPath, "QuickConnect.rdp");
                File.WriteAllText(path, ConnectionStore.BuildRdpText(profile), new System.Text.UTF8Encoding(false));
                using Process process = LaunchMstsc(path);
            }
            catch (Exception ex)
            {
                UpdateInfo("Quick connect failed: " + ShortError(ex));
                BiosDialogs.Error(this, "REMOTE COMMANDER", ShortError(ex));
                return;
            }

            string address = profile.AddressText;
            HideToTray();
            ShowTrayBalloon("Remote Commander", "Connecting to " + address + " ...");
        }

        // ------------------------------------------------------------------
        // New / edit / duplicate / delete / import
        // ------------------------------------------------------------------

        private void NewButton_Click(object sender, RoutedEventArgs e)
        {
            OpenEditor(null);
        }

        private void EditButton_Click(object sender, RoutedEventArgs e)
        {
            ConnectionProfile? profile = SelectedProfile;
            if (profile == null)
            {
                UpdateInfo("Select a connection to edit.");
                return;
            }

            OpenEditor(profile);
        }

        private void DuplicateButton_Click(object sender, RoutedEventArgs e)
        {
            ConnectionProfile? source = SelectedProfile;
            if (source == null)
            {
                UpdateInfo("Select a connection to duplicate.");
                return;
            }

            ConnectionProfile copy = source.Clone();
            copy.Id = Guid.NewGuid();
            copy.Name = source.Name + " copy";
            copy.LastConnectedUtc = null;
            _profiles.Add(copy);

            try
            {
                ConnectionStore.WriteRdpFile(copy);
            }
            catch (Exception ex)
            {
                _profiles.Remove(copy);
                BiosDialogs.Error(this, "REMOTE COMMANDER", ShortError(ex));
                return;
            }

            ConnectionStore.Save(_profiles);
            RenderConnections(copy.Id);
            UpdateInfo("Duplicated " + source.Name + ".");
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            ConnectionProfile? profile = SelectedProfile;
            if (profile == null)
            {
                UpdateInfo("Select a connection to delete.");
                return;
            }

            bool confirmed = BiosDialogs.Confirm(this, "REMOTE COMMANDER",
                "Delete the saved connection \"" + profile.Name + "\"?\n\nThis also deletes its generated .rdp file. Credentials saved in Windows are not affected.",
                danger: true, okText: "Delete", cancelText: "Cancel");
            if (!confirmed)
            {
                return;
            }

            _profiles.Remove(profile);
            ConnectionStore.Save(_profiles);
            ConnectionStore.DeleteRdpFile(profile);
            _selectedId = _profiles.FirstOrDefault()?.Id;
            RenderConnections(_selectedId);
            UpdateInfo("Deleted " + profile.Name + ".");
        }

        private void ImportButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import Remote Desktop File",
                Filter = "Remote Desktop files (*.rdp)|*.rdp|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog(this) == true)
            {
                ImportRdpFiles(new[] { dialog.FileName });
            }
        }

        private void ImportRdpFiles(IEnumerable<string> paths)
        {
            var imported = new List<ConnectionProfile>();
            string? firstError = null;

            foreach (string path in paths)
            {
                try
                {
                    ConnectionProfile profile = ConnectionStore.ParseRdpFile(path);
                    if (string.IsNullOrWhiteSpace(profile.Host))
                    {
                        firstError ??= "No address found in " + Path.GetFileName(path) + ".";
                        continue;
                    }

                    ConnectionStore.Normalize(profile);
                    ConnectionStore.WriteRdpFile(profile);
                    _profiles.Add(profile);
                    imported.Add(profile);
                }
                catch (Exception ex)
                {
                    firstError ??= ShortError(ex);
                }
            }

            if (imported.Count > 0)
            {
                ConnectionStore.Save(_profiles);
                RenderConnections(imported[^1].Id);
                UpdateInfo(imported.Count == 1
                    ? "Imported " + imported[0].Name + "."
                    : "Imported " + imported.Count + " connections.");
            }

            if (firstError != null)
            {
                BiosDialogs.Error(this, "REMOTE COMMANDER", firstError);
            }
        }

        private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(ConnectionStore.RdpFolderPath);
                var startInfo = new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + ConnectionStore.RdpFolderPath + "\"",
                    UseShellExecute = true
                };
                using Process? process = Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                BiosDialogs.Error(this, "REMOTE COMMANDER", ShortError(ex));
            }
        }

        public void HandleExternalOpen(List<string> paths)
        {
            ShowViewer();

            var rdpFiles = new List<string>();
            foreach (string path in paths)
            {
                try
                {
                    if (File.Exists(path) && string.Equals(Path.GetExtension(path), ".rdp", StringComparison.OrdinalIgnoreCase))
                    {
                        rdpFiles.Add(path);
                    }
                }
                catch
                {
                }
            }

            if (rdpFiles.Count > 0)
            {
                ImportRdpFiles(rdpFiles);
            }
            else if (paths.Count > 0)
            {
                UpdateInfo("Only .rdp files can be imported. Use Ctrl+O to choose one.");
            }
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }

            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                var rdpFiles = new List<string>();
                foreach (string file in files)
                {
                    try
                    {
                        if (Directory.Exists(file))
                        {
                            rdpFiles.AddRange(Directory.EnumerateFiles(file, "*.rdp", SearchOption.TopDirectoryOnly)
                                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase));
                        }
                        else if (string.Equals(Path.GetExtension(file), ".rdp", StringComparison.OrdinalIgnoreCase))
                        {
                            rdpFiles.Add(file);
                        }
                    }
                    catch
                    {
                    }
                }

                if (rdpFiles.Count > 0)
                {
                    ImportRdpFiles(rdpFiles);
                }
                else
                {
                    UpdateInfo("Drop .rdp files (or a folder containing them) to import connections.");
                }
            }

            e.Handled = true;
        }

        // ------------------------------------------------------------------
        // Editor
        // ------------------------------------------------------------------

        private void OpenEditor(ConnectionProfile? source)
        {
            _editor = source?.Clone() ?? new ConnectionProfile
            {
                Id = Guid.NewGuid(),
                Host = QuickHostBox.Text.Trim()
            };
            _editingId = _editor.Id;

            EditorTitleText.Text = source == null ? "NEW CONNECTION" : "EDIT CONNECTION";
            EditorNameBox.Text = source == null ? string.Empty : _editor.Name;
            EditorHostBox.Text = StripExplicitPort(_editor.Host);
            int port = _editor.Port;
            if (source == null && ConnectionStore.TryParseAddress(_editor.Host, out _, out int parsedPort, out _)
                && HasExplicitPort(_editor.Host))
            {
                port = parsedPort;
            }

            _editor.Port = port;
            EditorPortBox.Text = port.ToString();
            EditorUserBox.Text = _editor.Username;
            EditorDomainBox.Text = _editor.Domain;
            EditorWidthBox.Text = _editor.Width.ToString();
            EditorHeightBox.Text = _editor.Height.ToString();
            EditorNotesBox.Text = _editor.Notes;
            EditorStatusText.Text = string.Empty;

            RefreshEditorButtons();
            EditorOverlay.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                EditorNameBox.Focus();
                EditorNameBox.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private static string StripExplicitPort(string host)
        {
            if (!HasExplicitPort(host))
            {
                return host;
            }

            if (host.StartsWith("[", StringComparison.Ordinal))
            {
                int close = host.IndexOf(']');
                return close >= 0 ? host[..(close + 1)] : host;
            }

            int colon = host.LastIndexOf(':');
            return colon >= 0 ? host[..colon] : host;
        }

        private static bool HasExplicitPort(string text)
        {
            string value = (text ?? string.Empty).Trim();
            if (value.StartsWith("rdp://", StringComparison.OrdinalIgnoreCase))
            {
                value = value[6..];
            }

            if (value.StartsWith("[", StringComparison.Ordinal))
            {
                int close = value.IndexOf(']');
                return close >= 0 && close + 1 < value.Length && value[close + 1] == ':';
            }

            int firstColon = value.IndexOf(':');
            if (firstColon < 0 || value.LastIndexOf(':') != firstColon)
            {
                return false;
            }

            string suffix = value[(firstColon + 1)..];
            return suffix.Length > 0 && suffix.All(char.IsDigit);
        }

        private void RefreshEditorButtons()
        {
            SetToggle(EditorFullScreenButton, "FULL SCREEN", _editor.FullScreen);
            SetToggle(EditorWindowedButton, "WINDOWED", !_editor.FullScreen);
            SetToggle(EditorAudioRemoteButton, "REMOTE AUDIO", _editor.AudioMode == 0);
            SetToggle(EditorAudioLocalButton, "LOCAL AUDIO", _editor.AudioMode == 1);
            SetToggle(EditorAudioNoneButton, "NO AUDIO", _editor.AudioMode == 2);
            SetToggle(EditorClipboardButton, "CLIPBOARD: " + OnOff(_editor.RedirectClipboard), _editor.RedirectClipboard);
            SetToggle(EditorPrintersButton, "PRINTERS: " + OnOff(_editor.RedirectPrinters), _editor.RedirectPrinters);
            SetToggle(EditorDrivesButton, "DRIVES: " + OnOff(_editor.RedirectDrives), _editor.RedirectDrives);
            SetToggle(EditorSmartSizeButton, "SMART SIZING: " + OnOff(_editor.SmartSizing), _editor.SmartSizing);
            SetToggle(EditorPromptButton, "PROMPT FOR CREDENTIALS: " + OnOff(_editor.PromptForCredentials), _editor.PromptForCredentials);
            SetToggle(EditorAdminButton, "ADMIN SESSION: " + OnOff(_editor.AdminSession), _editor.AdminSession);

            EditorSizeGrid.IsEnabled = !_editor.FullScreen;
            EditorSizeGrid.Opacity = _editor.FullScreen ? 0.55 : 1.0;
        }

        private static void SetToggle(Button button, string text, bool active)
        {
            button.Content = text;
            if (active)
            {
                button.Background = ThemeManager.Accent;
                button.Foreground = ThemeManager.SelectionText;
            }
            else
            {
                button.Background = ThemeManager.HeaderButton;
                button.Foreground = ThemeManager.TextPrimary;
            }
        }

        private void EditorFullScreenButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.FullScreen = true;
            RefreshEditorButtons();
        }

        private void EditorWindowedButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.FullScreen = false;
            RefreshEditorButtons();
        }

        private void EditorAudioRemoteButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.AudioMode = 0;
            RefreshEditorButtons();
        }

        private void EditorAudioLocalButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.AudioMode = 1;
            RefreshEditorButtons();
        }

        private void EditorAudioNoneButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.AudioMode = 2;
            RefreshEditorButtons();
        }

        private void EditorClipboardButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.RedirectClipboard = !_editor.RedirectClipboard;
            RefreshEditorButtons();
        }

        private void EditorPrintersButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.RedirectPrinters = !_editor.RedirectPrinters;
            RefreshEditorButtons();
        }

        private void EditorDrivesButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.RedirectDrives = !_editor.RedirectDrives;
            RefreshEditorButtons();
        }

        private void EditorSmartSizeButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.SmartSizing = !_editor.SmartSizing;
            RefreshEditorButtons();
        }

        private void EditorPromptButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.PromptForCredentials = !_editor.PromptForCredentials;
            RefreshEditorButtons();
        }

        private void EditorAdminButton_Click(object sender, RoutedEventArgs e)
        {
            _editor.AdminSession = !_editor.AdminSession;
            RefreshEditorButtons();
        }

        private bool TryBuildEditorProfile(out ConnectionProfile profile, out string error)
        {
            profile = new ConnectionProfile();
            error = string.Empty;

            string name = EditorNameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                error = "Enter a display name for this connection.";
                return false;
            }

            string hostText = EditorHostBox.Text.Trim();
            if (!ConnectionStore.TryParseAddress(hostText, out string host, out int parsedPort, out string parseError))
            {
                error = string.IsNullOrWhiteSpace(parseError) ? "Enter a valid host name or IP address." : parseError;
                return false;
            }

            if (!int.TryParse(EditorPortBox.Text.Trim(), out int port) || port < 1 || port > 65535)
            {
                error = "Enter a port between 1 and 65535 (3389 is the Remote Desktop default).";
                return false;
            }

            if (HasExplicitPort(hostText))
            {
                port = parsedPort;
            }

            int width = _editor.Width;
            int height = _editor.Height;
            if (!_editor.FullScreen)
            {
                if (!int.TryParse(EditorWidthBox.Text.Trim(), out width) || width < 640 || width > 7680)
                {
                    error = "Enter a window width between 640 and 7680.";
                    return false;
                }

                if (!int.TryParse(EditorHeightBox.Text.Trim(), out height) || height < 480 || height > 4320)
                {
                    error = "Enter a window height between 480 and 4320.";
                    return false;
                }
            }

            profile = new ConnectionProfile
            {
                Id = _editingId,
                Name = name,
                Host = host,
                Port = port,
                Username = EditorUserBox.Text.Trim(),
                Domain = EditorDomainBox.Text.Trim(),
                FullScreen = _editor.FullScreen,
                Width = width,
                Height = height,
                AudioMode = _editor.AudioMode,
                RedirectClipboard = _editor.RedirectClipboard,
                RedirectPrinters = _editor.RedirectPrinters,
                RedirectDrives = _editor.RedirectDrives,
                SmartSizing = _editor.SmartSizing,
                PromptForCredentials = _editor.PromptForCredentials,
                AdminSession = _editor.AdminSession,
                Notes = EditorNotesBox.Text.Trim(),
                LastConnectedUtc = _editor.LastConnectedUtc
            };
            ConnectionStore.Normalize(profile);
            return true;
        }

        private void SaveEditorButton_Click(object sender, RoutedEventArgs e)
        {
            if (!TryBuildEditorProfile(out ConnectionProfile profile, out string error))
            {
                EditorStatusText.Text = error;
                return;
            }

            ConnectionProfile? existing = _profiles.FirstOrDefault(p => p.Id == profile.Id);
            string? oldPath = existing == null ? null : ConnectionStore.PathFor(existing);
            bool isNew = existing == null;

            if (existing == null)
            {
                _profiles.Add(profile);
            }
            else
            {
                DateTime? lastConnected = existing.LastConnectedUtc;
                existing.Name = profile.Name;
                existing.Host = profile.Host;
                existing.Port = profile.Port;
                existing.Username = profile.Username;
                existing.Domain = profile.Domain;
                existing.FullScreen = profile.FullScreen;
                existing.Width = profile.Width;
                existing.Height = profile.Height;
                existing.AudioMode = profile.AudioMode;
                existing.RedirectClipboard = profile.RedirectClipboard;
                existing.RedirectPrinters = profile.RedirectPrinters;
                existing.RedirectDrives = profile.RedirectDrives;
                existing.SmartSizing = profile.SmartSizing;
                existing.PromptForCredentials = profile.PromptForCredentials;
                existing.AdminSession = profile.AdminSession;
                existing.Notes = profile.Notes;
                existing.LastConnectedUtc = lastConnected;
                profile = existing;
            }

            string newPath;
            try
            {
                newPath = ConnectionStore.WriteRdpFile(profile);
                if (!string.IsNullOrEmpty(oldPath) &&
                    !string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(oldPath))
                {
                    File.Delete(oldPath);
                }
            }
            catch (Exception ex)
            {
                if (isNew)
                {
                    _profiles.Remove(profile);
                }

                EditorStatusText.Text = "Could not save the connection: " + ShortError(ex);
                return;
            }

            ConnectionStore.Save(_profiles);
            EditorOverlay.Visibility = Visibility.Collapsed;
            RenderConnections(profile.Id);
            UpdateInfo((isNew ? "Saved" : "Updated") + " connection " + profile.Name + ".");
            ConnectionsList.Focus();
        }

        private void CancelEditorButton_Click(object sender, RoutedEventArgs e)
        {
            EditorOverlay.Visibility = Visibility.Collapsed;
            ConnectionsList.Focus();
        }

        private void EditorOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, EditorOverlay))
            {
                EditorOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        }

        private void ReloadProfiles()
        {
            _profiles.Clear();
            _profiles.AddRange(ConnectionStore.Load());
            foreach (ConnectionProfile profile in _profiles)
            {
                try
                {
                    ConnectionStore.WriteRdpFile(profile);
                }
                catch
                {
                }
            }

            RenderConnections(_selectedId);
            UpdateInfo("Reloaded saved connections from disk.");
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

            if (EditorOverlay.Visibility == Visibility.Visible)
            {
                if (key == Key.Escape && modifiers == ModifierKeys.None)
                {
                    EditorOverlay.Visibility = Visibility.Collapsed;
                    ConnectionsList.Focus();
                    e.Handled = true;
                }
                else if (key == Key.Enter && (modifiers & ModifierKeys.Control) != 0)
                {
                    SaveEditorButton_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }
                else if (key == Key.S && modifiers == ModifierKeys.Control)
                {
                    SaveEditorButton_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }

                return;
            }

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

            if (modifiers == ModifierKeys.Control)
            {
                switch (key)
                {
                    case Key.N:
                        OpenEditor(null);
                        e.Handled = true;
                        break;
                    case Key.O:
                        ImportButton_Click(this, new RoutedEventArgs());
                        e.Handled = true;
                        break;
                    case Key.D:
                        DuplicateButton_Click(this, new RoutedEventArgs());
                        e.Handled = true;
                        break;
                    case Key.Enter:
                        if (QuickHostBox.IsKeyboardFocused)
                        {
                            QuickConnect();
                        }
                        else
                        {
                            ConnectSelected();
                        }

                        e.Handled = true;
                        break;
                    case Key.Q:
                        QuickHostBox.Focus();
                        QuickHostBox.SelectAll();
                        e.Handled = true;
                        break;
                }

                return;
            }

            if ((modifiers & ModifierKeys.Alt) != 0)
            {
                return;
            }

            switch (key)
            {
                case Key.Enter:
                    if (QuickHostBox.IsKeyboardFocused)
                    {
                        QuickConnect();
                    }
                    else
                    {
                        ConnectSelected();
                    }

                    e.Handled = true;
                    break;
                case Key.F2:
                    EditButton_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.Delete:
                    DeleteButton_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.F5:
                    ReloadProfiles();
                    e.Handled = true;
                    break;
            }
        }

        private void ShowHelp()
        {
            string text =
                "REMOTE COMMANDER is a front end for Windows Remote Desktop.\n" +
                "It saves connection profiles, generates an .rdp file for each one,\n" +
                "and launches the built-in mstsc.exe. It does not contain its own\n" +
                "Remote Desktop client and it never stores passwords.\n\n" +
                "CONNECTING\n" +
                "- Select a saved connection and press Enter, double-click it,\n" +
                "  or click CONNECT.\n" +
                "- QUICK box: type a host name or IP (optionally host:port),\n" +
                "  press Enter, and connect once without saving anything.\n" +
                "- MSTSC button: opens the plain built-in Remote Desktop app.\n" +
                "- If Windows has a credential for the computer in Credential\n" +
                "  Manager it is used automatically; otherwise mstsc prompts.\n\n" +
                "SAVED CONNECTIONS\n" +
                "- Ctrl+N: new connection      F2: edit selected\n" +
                "- Ctrl+D: duplicate selected  Del: delete selected (with confirm)\n" +
                "- Ctrl+O: import an existing .rdp file\n" +
                "- Drop .rdp files, or a folder of .rdp files, onto the window\n" +
                "  to import them.\n" +
                "- F5: reload connections.json and regenerate the .rdp files\n" +
                "- OPEN RDP FOLDER: open the folder holding the generated files\n\n" +
                "PROFILE FIELDS\n" +
                "- Name, host/IP, port (default 3389), optional user and domain.\n" +
                "- Full screen, or windowed with width/height and smart sizing.\n" +
                "- Audio: remote computer, this computer, or none.\n" +
                "- Optional clipboard/printer/drive redirection, credential\n" +
                "  prompting, and an administrative (console) session.\n" +
                "- Delete also deletes that profile's generated .rdp file.\n\n" +
                "WINDOW AND SETTINGS\n" +
                "- Close or Esc hides Remote Commander to the tray.\n" +
                "- Default global hotkey: Alt+R shows / hides the window.\n" +
                "- F12: settings (theme, Start with Windows, hotkey).\n" +
                "- Drag the bottom-right corner to resize; double-click the\n" +
                "  title bar to maximize.\n\n" +
                "DATA\n" +
                "- Profiles:  %APPDATA%\\RemoteCommander\\connections.json\n" +
                "- .rdp files: %APPDATA%\\RemoteCommander\\Connections\n" +
                "- Settings:  %APPDATA%\\RemoteCommander\\settings.json\n" +
                "- Generated .rdp files contain no passwords.";

            BiosDialogs.Help(this, "REMOTE COMMANDER - HELP", text);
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

            DataText.Text = "Profiles: " + Path.Combine(ConnectionStore.DataFolder, "connections.json") + "\n" +
                            "Generated .rdp files: " + ConnectionStore.RdpFolderPath + "\n" +
                            "Settings: " + Path.Combine(SettingsStore.DataFolder, "settings.json") + "\n" +
                            "Passwords are never stored by Remote Commander.";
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
                BiosDialogs.Error(this, "REMOTE COMMANDER", "Could not update the Windows startup entry.");
                return;
            }

            _settings.StartWithWindows = enable;
            SettingsStore.Save(_settings);
            RebuildSettingsOptions();
        }

        private void ThemeManager_Changed(object? sender, EventArgs e)
        {
            RenderConnections(_selectedId);
            if (EditorOverlay.Visibility == Visibility.Visible)
            {
                RefreshEditorButtons();
            }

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
                    SettingsOverlay.Visibility != Visibility.Visible &&
                    EditorOverlay.Visibility != Visibility.Visible)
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
            AddMenuItem(menu, "Show Remote Commander", ShowViewer);
            AddMenuItem(menu, "Connect Selected", ConnectSelected);
            AddMenuItem(menu, "New Connection...", () => OpenEditor(null));
            AddMenuItem(menu, "Import .RDP...", () => ImportButton_Click(this, new RoutedEventArgs()));
            menu.Items.Add(CreateMenuSeparator());
            AddMenuItem(menu, "Settings...", OpenSettings);
            AddMenuItem(menu, "Hide to Tray", HideToTray);
            AddMenuItem(menu, "Exit", ExitApplication);
            RootBorder.ContextMenu = menu;
        }

        private void BuildListContextMenu()
        {
            var menu = new ContextMenu();
            AddMenuItem(menu, "Connect", ConnectSelected);
            AddMenuItem(menu, "Edit...", () => EditButton_Click(this, new RoutedEventArgs()));
            AddMenuItem(menu, "Duplicate", () => DuplicateButton_Click(this, new RoutedEventArgs()));
            AddMenuItem(menu, "Delete", () => DeleteButton_Click(this, new RoutedEventArgs()));
            menu.Items.Add(CreateMenuSeparator());
            AddMenuItem(menu, "New Connection...", () => OpenEditor(null));
            AddMenuItem(menu, "Import .RDP...", () => ImportButton_Click(this, new RoutedEventArgs()));
            AddMenuItem(menu, "Open RDP Folder", () => OpenFolderButton_Click(this, new RoutedEventArgs()));
            ConnectionsList.ContextMenu = menu;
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
                menu.Items.Add("Show Remote Commander", null, (_, _) => ShowViewer());
                menu.Items.Add("Connect Selected", null, (_, _) => ConnectSelected());
                menu.Items.Add("New Connection...", null, (_, _) =>
                {
                    ShowViewer();
                    OpenEditor(null);
                });
                menu.Items.Add("Import .RDP...", null, (_, _) =>
                {
                    ShowViewer();
                    ImportButton_Click(this, new RoutedEventArgs());
                });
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
                    Text = "Remote Commander",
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
