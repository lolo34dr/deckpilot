using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DeckPilot.Core;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DeckPilot.Windows;
public partial class MainWindow : Window
{
    private void OpenFeedbackClick(object sender, RoutedEventArgs e)
    {
        new FeedbackWindow { Owner = this }.ShowDialog();
    }

    internal string CreateFeedbackSnapshot()
    {
        var state = boardState;
        var boards = state?.Boards.Take(4).Select((board, index) =>
            $"Macropad {index + 1} : {board.Kind}, firmware {board.Info?.Firmware.Version ?? "inconnu"}, " +
            $"protocole {board.Info?.Protocol.ToString() ?? "inconnu"}, entrée série {(board.SerialInput ? "active" : "inactive")}" +
            (board.Telemetry is { } telemetry ? $", latence {telemetry.LatencyMilliseconds} ms" : "")) ?? [];
        return string.Join(Environment.NewLine, new[]
        {
            $"Macropads : {state?.ConnectedCount ?? 0} connecté(s) · {state?.Kind.ToString() ?? "initialisation"}",
            $"Profils configurés : {settings.Profiles.Count}",
            $"Micro virtuel : {(soundboard?.IsRunning == true ? "actif" : "inactif")} · VB-CABLE {(virtualCableInput != null ? "détecté" : "non détecté")}",
            $"Écoute casque : {(soundboard?.IsMonitorRunning == true ? "active" : "inactive")} · réduction du bruit {(settings.Soundboard.NoiseSuppressionEnabled ? "activée" : "désactivée")}"
        }.Concat(boards));
    }

    private static readonly string ConfigPath = BetaEnvironment.SettingsPath;
    private readonly SettingsStore store = new(ConfigPath);
    private Settings settings = new();
    private KeyboardHook? hook;
    private Forms.NotifyIcon? tray;
    private System.Drawing.Icon? trayIcon;
    private bool loading = true, quitting, calibrating;
    private bool layoutChanged;
    private int selected;
    private readonly List<int> captured = [];
    private readonly List<DeckKeyButton> deckButtons = [];
    private readonly DeckKeyFeedback[] feedback = new DeckKeyFeedback[12];
    private readonly string[] feedbackMessages = new string[12];
    private readonly long[] feedbackUntil = new long[12], pressedUntil = new long[12];
    private readonly int[] executionTickets = new int[12];
    private Guid feedbackProfile;
    private readonly UpdateService updateService = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private bool updateBusy, firmwareOpen, firmwarePromptActive;
    private BoardConnectionService? boardConnection;
    private BoardConnectionState? boardState;
    private FirmwareManifest? bundledFirmware;
    private string bundledFirmwareError = "";
    private readonly DispatcherTimer firmwareTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private long firmwareQuietUntil;
    private readonly long startedAt = Environment.TickCount64;
    private readonly HashSet<string> firmwareOffered = [];
    private Forms.ToolStripMenuItem? trayProfiles;
    private DateTimeOffset lastUpdateCheck;
    private string pickedApplicationName = "";
    private bool startupComplete;
    public bool IsOperational => startupComplete && !lifetime.IsCancellationRequested;
    internal bool CanConfirmUpdate => IsOperational && hook != null;
    private readonly List<Button> actionButtons = [];
    private readonly List<Border> calibrationCells = [];
    private readonly List<TextBlock> calibrationLabels = [];
    private readonly DispatcherTimer feedbackTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private record Choice(string Name, int Key) { public override string ToString() => Name; }
    private static readonly string[] ActionNames = ActionSearch.KindNames;
    internal bool ReducedMotion => settings.ReduceMotion;

    public MainWindow(bool startInBackground = false)
    {
        InitializeComponent();
        UsbDeviceNotifications.Observe(this, () =>
        {
            if (!lifetime.IsCancellationRequested) boardConnection?.NotifyDevicesChanged();
        });
        SourceInitialized += (_, _) => EnableDarkTitleBar();
        try { settings = store.Load(); }
        catch (Exception ex) when (ex is not NewerSettingsVersionException
            && ex is (IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException))
        {
            MessageBox.Show($"Impossible de lire la configuration : {ex.Message}\nLe fichier original va être conservé. Une configuration neuve sera utilisée.", "DeckPilot");
            if (File.Exists(ConfigPath))
            {
                try { File.Copy(ConfigPath, ConfigPath + ".backup-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff"), overwrite: false); }
                catch (Exception backupError)
                {
                    MessageBox.Show("Impossible de conserver une copie : " + backupError.Message + "\nDeckPilot va se fermer sans modifier le fichier.", "DeckPilot");
                    throw;
                }
            }
        }
        StatusText.Text = "Prêt · Choisissez un bouton pour le personnaliser.";
        RestoreWindowPlacement();
        layoutChanged = settings.LayoutMigrated;
        InitializeThemeAndSoundboard();
        InitializeProfileTools();
        InitializeAudioGestures();
        ActionPicker.ItemsSource = ActionNames;
        var keys = new List<Choice>();
        for (int k = 0x41; k <= 0x5A; k++) keys.Add(new(((char)k).ToString(), k));
        for (int k = 0x30; k <= 0x39; k++) keys.Add(new(((char)k).ToString(), k));
        for (int k = 0x70; k <= 0x87; k++) keys.Add(new($"F{k - 0x70 + 1}", k));
        keys.AddRange(new Choice[] { new("Entrée", 0x0D), new("Échap", 0x1B), new("Espace", 0x20), new("Tabulation", 0x09), new("Retour arrière", 0x08), new("Page précédente", 0x21), new("Page suivante", 0x22), new("Fin", 0x23), new("Début", 0x24), new("Gauche", 0x25), new("Haut", 0x26), new("Droite", 0x27), new("Bas", 0x28), new("Insérer", 0x2D), new("Supprimer", 0x2E) });
        ShortcutPicker.ItemsSource = keys;
        MediaPicker.ItemsSource = new Choice[] { new("Lecture / pause", 0xB3), new("Piste suivante", 0xB0), new("Piste précédente", 0xB1), new("Volume +", 0xAF), new("Volume −", 0xAE), new("Muet", 0xAD) };
        SpotifyPicker.ItemsSource = new Choice[] { new("Lecture / pause", 0xB3), new("Piste suivante", 0xB0), new("Piste précédente", 0xB1), new("Volume Spotify + (5 %)", 0xAF), new("Volume Spotify − (5 %)", 0xAE) };
        DeezerPicker.ItemsSource = new Choice[] { new("Lecture / pause", 0xB3), new("Piste suivante", 0xB0), new("Piste précédente", 0xB1), new("Volume Deezer + (5 %)", 0xAF), new("Volume Deezer − (5 %)", 0xAE) };
        BuildGrid();
        InitializeWorkspaceFeatures();
        InitializeActionTools();
        InitializeProductivityTools();
        RefreshProfiles();
        LoadEditor();
        if (!BetaEnvironment.IsEnabled)
        {
            try { StartupService.Initialize(); }
            catch (Exception ex) { ReportStartupIssue("Démarrage Windows", ex); }
            RefreshStartupState();
            Activated += (_, _) => RefreshStartupState();
        }
        AutoUpdateCheck.IsChecked = settings.AutoCheckUpdates;
        AutoFirmwareCheck.IsChecked = settings.AutoCheckFirmware;
        VersionLabel.Text = "v" + UpdateService.DisplayVersion;
        UpdateStatus.Text = "Recherche au démarrage, puis toutes les 6 h.";
        InitializeBuildMode();
        InitializeReleaseNotes();
        TryStartOptionalService("Écoute des touches F13–F24", () =>
        {
            hook = new KeyboardHook();
            hook.KeyPressed += OnDeckKey;
            hook.KeyReleased += OnDeckRelease;
        });
        TryStartOptionalService("Icône de notification", CreateTray);
        feedbackTimer.Tick += (_, _) => RefreshFeedback();
        Closing += WindowClosing;
        Closed += (_, _) => { profileOverlay?.Close(); firmwareTimer.Stop(); boardConnection?.Dispose(); feedbackTimer.Stop(); updateTimer.Stop(); lifetime.Cancel(); updateService.Dispose(); soundboard?.Dispose(); hook?.Dispose(); tray?.Dispose(); trayIcon?.Dispose(); };
        loading = false;
        startupComplete = true;
        UpdateHistoryState();
        if (!BetaEnvironment.IsEnabled)
        {
            updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync(false);
            updateTimer.Start();
        }
        firmwareTimer.Tick += async (_, _) => await OfferFirmwareUpdateAsync();
        firmwareTimer.Start();
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Save, (_, e) => { SaveEditor(force: true); e.Handled = true; }));
        InputBindings.Add(new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Save, System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control));
        Loaded += async (_, _) =>
        {
            if (startInBackground && tray != null) Hide();
            Motion.Reveal(WindowContent);
            TryStartOptionalService("Connexion USB", () =>
                boardConnection = new BoardConnectionService(settings.PreferredBoardDeviceId, EnabledSerialDevices(),
                    new Progress<BoardConnectionState>(OnBoardStateChanged), new Progress<BoardInputFrame>(OnBoardInput)));
            try
            {
                var manifest = await Task.Run(FirmwareService.ReadBundledManifest);
                if (lifetime.IsCancellationRequested) return;
                bundledFirmware = manifest;
                if (boardState != null) ApplyBoardState(boardState);
            }
            catch (Exception ex)
            {
                if (lifetime.IsCancellationRequested) return;
                bundledFirmwareError = ex.Message;
                BoardFirmwareStatus.Text = ex.Message;
                FeedbackDiagnostics.RecordEvent("Démarrage", $"Firmware inclus indisponible : {ex.Message}");
            }
            if (BetaEnvironment.IsEnabled) return;
            try { await Task.Delay(8000, lifetime.Token); await CheckForUpdatesAsync(false); }
            catch (OperationCanceledException) { }
        };
        if (!BetaEnvironment.IsEnabled) _ = Task.Run(UpdateService.CleanOldDownloads);
    }
    private void TryStartOptionalService(string name, Action start)
    {
        try { start(); }
        catch (Exception ex) { ReportStartupIssue(name, ex); }
    }

    internal void ReportStartupIssue(string name, Exception error)
    {
        FeedbackDiagnostics.RecordEvent("Démarrage", $"{name} : {error.Message}");
        StatusText.Text = $"{name} indisponible. Les profils restent accessibles.";
    }

    private void BuildGrid()
    {
        for (int i = 0; i < 12; i++)
        {
            int index = i;
            var button = new DeckKeyButton();
            System.Windows.Automation.AutomationProperties.SetAutomationId(button, $"DeckKey{i + 1:00}");
            button.Click += (_, _) => { if (Environment.TickCount64 < ignoreClickUntil || !SaveEditor()) return; editingLong = false; selected = index; LoadEditor(); };
            DeckGrid.Children.Add(button); deckButtons.Add(button);
            var calibrationLabel = new TextBlock { Text = $"{i + 1:00}", FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var cell = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Margin = new Thickness(6), Child = calibrationLabel };
            CalibrationGrid.Children.Add(cell); calibrationCells.Add(cell); calibrationLabels.Add(calibrationLabel);
        }
        for (int i = 0; i < ActionSearch.LibraryOrder.Length; i++)
        {
            int index = i;
            var kind = ActionSearch.LibraryOrder[index];
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Image { Source = VectorIcons.ForKind(kind), Width = 18, Height = 18, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = ActionSearch.KindName(kind), VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
            var button = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Style = (Style)FindResource("ActionLibraryRow") };
            button.Click += (_, _) => { if (Environment.TickCount64 < ignoreClickUntil) return; if (editingLong && kind == ActionKind.Passthrough) { ReportError("Choisissez une action configurée pour l’appui long."); return; } bool changed = ActionPicker.SelectedIndex != (int)kind; ActionPicker.SelectedIndex = (int)kind; if (changed && kind is ActionKind.Media or ActionKind.Spotify or ActionKind.Deezer) { MediaPicker.SelectedIndex = 0; SpotifyPicker.SelectedIndex = 0; DeezerPicker.SelectedIndex = 0; } SaveEditor(); };
            System.Windows.Automation.AutomationProperties.SetName(button, ActionSearch.KindName(kind));
            ActionCatalog.Children.Add(button); actionButtons.Add(button);
        }
    }
    private void EnableDarkTitleBar()
    {
        int enabled = 1;
        var handle = new WindowInteropHelper(this).Handle;
        if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
            DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
    }
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    private static readonly Dictionary<string, SolidColorBrush> Palette = new(StringComparer.Ordinal);
    private static SolidColorBrush Brush(string color)
    {
        if (Palette.TryGetValue(color, out var cached)) return cached;
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze(); Palette.Add(color, brush); return brush;
    }
    private bool IsInterfaceActive => IsVisible && WindowState != WindowState.Minimized;
    private void RestoreWindowPlacement()
    {
        var workArea = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Clamp(settings.WindowPlacement.Width, MinWidth, workArea.Width);
        Height = Math.Clamp(settings.WindowPlacement.Height, MinHeight, workArea.Height);
        if (settings.WindowPlacement.Left is double left && settings.WindowPlacement.Top is double top)
        {
            var saved = new Rect(left, top, Width, Height);
            var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var visible = Rect.Intersect(saved, desktop);
            if (!visible.IsEmpty && visible.Width >= Math.Min(120, Width) && visible.Height >= Math.Min(80, Height))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left; Top = top;
                return;
            }
        }
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private void SaveWindowPlacement()
    {
        if (WindowState != WindowState.Normal || ActualWidth <= 0 || ActualHeight <= 0) return;
        var previous = settings.WindowPlacement;
        settings.WindowPlacement = new WindowPlacementSettings
        {
            Left = Left, Top = Top,
            Width = Math.Clamp(Width, 400, 20000), Height = Math.Clamp(Height, 400, 20000)
        };
        try { store.Save(settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            settings.WindowPlacement = previous;
            StatusText.Text = "Taille de la fenêtre non enregistrée : " + ex.Message;
        }
    }

    private bool feedbackQueued;
    private void QueueFeedback()
    {
        if (feedbackQueued || lifetime.IsCancellationRequested) return;
        feedbackQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            feedbackQueued = false;
            if (!lifetime.IsCancellationRequested) RefreshFeedback();
        }, DispatcherPriority.Background);
    }
    private void RenderGrid()
    {
        if (feedbackProfile != EditorProfile.Id)
        {
            feedbackProfile = EditorProfile.Id;
            for (int i = 0; i < 12; i++)
            {
                feedback[i] = DeckKeyFeedback.Ready; feedbackMessages[i] = "";
                feedbackUntil[i] = pressedUntil[i] = 0; executionTickets[i]++;
            }
        }
        for (int i = 0; i < 12; i++)
        {
            var action = EditorProfile.Buttons[i];
            string keyName = EditorKeyName(i);
            deckButtons[i].Label = string.IsNullOrWhiteSpace(action.Label) ? keyName : action.Label;
            deckButtons[i].KeyCaption = keyName;
            deckButtons[i].IconSource = action.Kind == ActionKind.Application ? ApplicationIcons.ForTarget(action.Target) : VectorIcons.ForKind(action.Kind);
            deckButtons[i].KindSource = VectorIcons.ForKind(action.Kind);
            deckButtons[i].AccentBrush = AccentBrushFor(action.Accent);
            deckButtons[i].IsSelected = i == selected;
            deckButtons[i].ToolTip = $"Ligne {i / 4 + 1}, colonne {i % 4 + 1} · {deckButtons[i].Label} · {keyName} · {ActionSearch.KindName(action.Kind)}";
            System.Windows.Automation.AutomationProperties.SetName(deckButtons[i], (string)deckButtons[i].ToolTip);
        }
        RefreshProfileSummary(); RefreshFeedback();
        RefreshBoardCards();
    }
    private void ApplyHardwareHighlights()
    {
        if (!IsInterfaceActive) return;
        var editingBoard = CurrentEditingBoard();
        int mask = editingBoardId != null ? editingBoard?.Telemetry?.Mask ?? 0
            : boardState is { SerialInput: false, Kind: BoardConnectionKind.Connected } ? boardState.Telemetry?.Mask ?? 0 : 0;
        var map = CurrentEditingBinding()?.KeyMap ?? settings.KeyMap;
        for (int i = 0; i < deckButtons.Count; i++)
        {
            int key = map?.Count == 12 ? map[i] : Calibration.FirstKey + i;
            bool down = (mask & (1 << (key - Calibration.FirstKey))) != 0;
            deckButtons[i].IsHardwarePressed = down || pressedUntil[i] > Environment.TickCount64;
        }
    }
    private void RefreshFeedback()
    {
        long now = Environment.TickCount64;
        bool pending = false;
        for (int i = 0; i < 12; i++)
        {
            if (feedbackUntil[i] > 0 && feedbackUntil[i] <= now)
            {
                feedback[i] = DeckKeyFeedback.Ready; feedbackMessages[i] = ""; feedbackUntil[i] = 0;
            }
            pending |= feedback[i] == DeckKeyFeedback.Running || feedbackUntil[i] > now || pressedUntil[i] > now;
        }
        if (!IsInterfaceActive) { feedbackTimer.Stop(); return; }
        for (int i = 0; i < 12; i++)
        {
            deckButtons[i].Feedback = feedback[i];
            string state = feedback[i] switch { DeckKeyFeedback.Running => "Action en cours", DeckKeyFeedback.Success => "Action envoyée", DeckKeyFeedback.Error => "Échec de l’action", _ => "Prêt" };
            System.Windows.Automation.AutomationProperties.SetItemStatus(deckButtons[i], state);
            System.Windows.Automation.AutomationProperties.SetHelpText(deckButtons[i], feedbackMessages[i] ?? "");
        }
        ApplyHardwareHighlights();
        ActionExecutionStatus.Text = !string.IsNullOrEmpty(feedbackMessages[selected]) ? feedbackMessages[selected] :
            EditorProfile.Buttons[selected].Kind == ActionKind.Passthrough ? "Aucune action à tester pour une touche libre." : "Prêt à tester · L’action sera exécutée sur ce PC.";
        ActionExecutionStatus.Foreground = Brush(feedback[selected] == DeckKeyFeedback.Error ? "#E1A398" : feedback[selected] == DeckKeyFeedback.Success ? "#BAAED3" : "#ADADB9");
        TestActionButton.IsEnabled = ActionSearch.IsAvailable(EditorProfile.Buttons[selected].Kind) && EditorProfile.Buttons[selected].Kind != ActionKind.Passthrough && feedback[selected] != DeckKeyFeedback.Running && !firmwareOpen && !calibrating;
        if (pending) feedbackTimer.Start(); else feedbackTimer.Stop();
    }
    private void SetFeedback(int index, DeckKeyFeedback state, string message)
    {
        feedback[index] = state; feedbackMessages[index] = message;
        feedbackUntil[index] = state is DeckKeyFeedback.Success or DeckKeyFeedback.Error ? Environment.TickCount64 + (state == DeckKeyFeedback.Error ? 6000 : 3000) : 0;
        RefreshFeedback();
        if (IsInterfaceActive && index == selected) Motion.Reveal(ActionExecutionStatus);
    }
    private void RefreshProfiles()
    {
        bool previous = loading; loading = true;
        ProfilePicker.ItemsSource = null;
        ProfilePicker.ItemsSource = settings.Profiles;
        if (editingProfileId != null && settings.Profiles.All(profile => profile.Id != editingProfileId)) UseKeyboardProfileInEditor();
        ProfilePicker.SelectedItem = EditorProfile;
        ProfileName.Text = EditorProfile.Name;
        loading = previous; RefreshTrayProfiles();
        ApplyBoardInputSettings(refreshProfiles: true);
    }
    private void LoadEditor()
    {
        CancelShortcutRecording();
        bool previous = loading; loading = true;
        var root = EditorProfile.Buttons[selected];
        if (!root.LongPressEnabled) editingLong = false;
        var action = EditedAction;
        LongPressCheck.IsChecked = root.LongPressEnabled;
        UpdateLongPressAvailability(root.Kind);
        GesturePanel.Visibility = root.LongPressEnabled ? Visibility.Visible : Visibility.Collapsed;
        GesturePicker.SelectedIndex = editingLong ? 1 : 0;
        LongPressThreshold.Value = root.LongPressMilliseconds;
        SelectedTitle.Text = $"Touche {selected + 1:00}" + (editingLong ? " · Appui long" : "");
        SelectedKey.Text = $"Ligne {selected / 4 + 1}, colonne {selected % 4 + 1} · " +
            (CurrentEditingBinding() != null || settings.IsCalibrated ? EditorKeyName(selected) : "Calibrage nécessaire");
        LabelEditor.Text = action.Label;
        ActionPicker.SelectedIndex = (int)action.Kind;
        pickedApplicationName = action.ApplicationName;
        TargetEditor.Text = action.Target;
        ArgumentsEditor.Text = action.Arguments;
        CtrlCheck.IsChecked = action.Ctrl; AltCheck.IsChecked = action.Alt; ShiftCheck.IsChecked = action.Shift; WinCheck.IsChecked = action.Win;
        ShortcutPicker.SelectedItem = ((IEnumerable<Choice>)ShortcutPicker.ItemsSource).FirstOrDefault(c => c.Key == action.Key) ?? ((IEnumerable<Choice>)ShortcutPicker.ItemsSource).First();
        MediaPicker.SelectedItem = ((IEnumerable<Choice>)MediaPicker.ItemsSource).FirstOrDefault(c => c.Key == action.Key) ?? ((IEnumerable<Choice>)MediaPicker.ItemsSource).First();
        SpotifyPicker.SelectedItem = ((IEnumerable<Choice>)SpotifyPicker.ItemsSource).FirstOrDefault(c => c.Key == action.Key) ?? ((IEnumerable<Choice>)SpotifyPicker.ItemsSource).First();
        DeezerPicker.SelectedItem = ((IEnumerable<Choice>)DeezerPicker.ItemsSource).FirstOrDefault(c => c.Key == action.Key) ?? ((IEnumerable<Choice>)DeezerPicker.ItemsSource).First();
        SoundboardClipPicker.ItemsSource = settings.Soundboard.Clips;
        SoundboardClipPicker.SelectedItem = settings.Soundboard.Clips.FirstOrDefault(c => c.Id.ToString() == action.Target);
        PopulateWorkspaceEditor(action);
        UpdateActionFields(); PopulateAudioPickers(action); RenderGrid(); loading = previous; UpdateHistoryState(); if (IsInterfaceActive) Motion.Reveal(EditorPanel);
    }
    private bool SaveEditor(bool force = false)
    {
        if (loading) return true;
        if (ActionPicker.SelectedIndex < 0)
        {
            // Browsing another key or profile should preserve an unsupported legacy action.
            if (!force) return true;
            ReportError("Cette ancienne action a été retirée. Choisissez une nouvelle action dans la bibliothèque.");
            return false;
        }
        var action = ReadEditorConfiguration();
        var previous = EditorProfile.Buttons[selected];
        if (action == previous) return !force || Persist();
        if (!action.IsValid()) { ReportError("Vérifiez la touche choisie et les deux actions si l’appui long est activé."); return false; }
        ResetActionFeedback(selected);
        EditorProfile.Buttons[selected] = action;
        UpdateLongPressAvailability(action.Kind);
        GesturePanel.Visibility = action.LongPressEnabled ? Visibility.Visible : Visibility.Collapsed;
        bool saved = Persist();
        if (!saved) EditorProfile.Buttons[selected] = previous;
        RenderGrid(); return saved;
    }
    private bool Persist()
    {
        try { store.Save(settings); profileHistory?.Record(settings); PruneRetiredSounds(); UpdateHistoryState(); StatusText.Text = "Configuration enregistrée sur ce PC."; return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { ReportError("Enregistrement impossible : " + ex.Message); return false; }
    }
    private void SaveClick(object sender, RoutedEventArgs e) => SaveEditor(force: true);
    private void ActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        CancelShortcutRecording();
        if (!editingLong && ActionPicker.SelectedIndex == (int)ActionKind.Passthrough) { LongPressCheck.IsChecked = false; GesturePanel.Visibility = Visibility.Collapsed; }
        if (ActionPicker.SelectedIndex == (int)ActionKind.AudioOutput && EditedAction.Kind != ActionKind.AudioOutput)
        { TargetEditor.Text = ""; ArgumentsEditor.Text = ""; PopulateAudioPickers(new() { Kind = ActionKind.AudioOutput }); }
        if ((ActionPicker.SelectedIndex == (int)ActionKind.Profile || ActionPicker.SelectedIndex == (int)ActionKind.System) && EditedAction.Kind != (ActionKind)ActionPicker.SelectedIndex)
        {
            var accent = AccentPicker.SelectedItem;
            bool previous = loading; loading = true;
            PopulateWorkspaceEditor(new() { Kind = (ActionKind)ActionPicker.SelectedIndex });
            AccentPicker.SelectedItem = accent;
            loading = previous;
        }
        UpdateActionFields(); UpdateHistoryState();
    }
    private void UpdateActionFields()
    {
        var kind = ActionPicker.SelectedIndex < 0 ? ActionKind.Passthrough : (ActionKind)ActionPicker.SelectedIndex;
        EditorActionTitle.Text = ActionPicker.SelectedIndex < 0 ? "Action retirée" : ActionSearch.KindName(kind);
        for (int i = 0; i < actionButtons.Count; i++)
        {
            bool selected = ActionSearch.LibraryOrder[i] == kind;
            actionButtons[i].Background = selected ? Brush("#292336") : Brushes.Transparent;
            actionButtons[i].BorderBrush = selected ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("LineBrush");
            actionButtons[i].BorderThickness = selected ? new Thickness(3, 0, 0, 0) : new Thickness(0, 0, 0, 1);
        }
        ApplicationPanel.Visibility = kind == ActionKind.Application ? Visibility.Visible : Visibility.Collapsed;
        AdvancedOptionsExpander.Visibility = kind is ActionKind.Application or ActionKind.Folder or ActionKind.Website ? Visibility.Visible : Visibility.Collapsed;
        AdvancedOptionsExpander.Header = kind == ActionKind.Application ? "Options avancées · fichier et arguments" : "Destination";
        AdvancedOptionsExpander.IsExpanded = kind != ActionKind.Application;
        TargetPanel.Visibility = kind is ActionKind.Application or ActionKind.Folder or ActionKind.Website ? Visibility.Visible : Visibility.Collapsed;
        ArgumentsPanel.Visibility = kind == ActionKind.Application && !ApplicationTarget.IsPackaged(TargetEditor.Text) ? Visibility.Visible : Visibility.Collapsed;
        ShortcutPanel.Visibility = kind == ActionKind.Shortcut ? Visibility.Visible : Visibility.Collapsed;
        MediaPanel.Visibility = kind == ActionKind.Media ? Visibility.Visible : Visibility.Collapsed;
        SpotifyPanel.Visibility = kind == ActionKind.Spotify ? Visibility.Visible : Visibility.Collapsed;
        DeezerPanel.Visibility = kind == ActionKind.Deezer ? Visibility.Visible : Visibility.Collapsed;
        AudioOutputPanel.Visibility = kind == ActionKind.AudioOutput ? Visibility.Visible : Visibility.Collapsed;
        SoundboardActionPanel.Visibility = kind == ActionKind.Soundboard ? Visibility.Visible : Visibility.Collapsed;
        ProfileActionPanel.Visibility = kind == ActionKind.Profile ? Visibility.Visible : Visibility.Collapsed;
        SystemActionPanel.Visibility = kind == ActionKind.System ? Visibility.Visible : Visibility.Collapsed;
        BrowseButton.Visibility = kind == ActionKind.Website ? Visibility.Collapsed : Visibility.Visible;
        TargetLabel.Text = kind == ActionKind.Website ? "Adresse du site" : kind == ActionKind.Folder ? "Chemin du dossier" : "Chemin du programme";
        ActionHelp.Text = kind switch
        {
            ActionKind.Passthrough when CurrentEditingBinding() is { } binding => $"DeckPilot transmet {Calibration.KeyName(binding.KeyMap.Count == 12 ? binding.KeyMap[selected] : Calibration.FirstKey + selected)} à Windows tant que le bouton est maintenu.",
            ActionKind.Passthrough => settings.IsCalibrated ? "Cette touche F13–F24 reste libre. Attribuez-la directement dans votre jeu ou application." : "Le clavier F13–F24 fonctionne sans calibrage. Calibrez les positions pour que DeckPilot puisse exécuter vos actions personnalisées.",
            ActionKind.Application => "Choisissez une application installée, ou sélectionnez son fichier manuellement.",
            ActionKind.Folder => "Ouvre le dossier dans l’Explorateur Windows.",
            ActionKind.Website => "Ouvre une adresse http:// ou https:// dans votre navigateur par défaut.",
            ActionKind.Shortcut => "Envoie ce raccourci à la fenêtre active. Les touches F13–F24 simulées ne déclenchent pas d’autres actions DeckPilot.",
            ActionKind.Soundboard => "Joue ou arrête le son sélectionné dans le micro virtuel. Ajoute d’abord un MP3/WAV dans le panneau Soundboard.",
            ActionKind.Microphone => "Coupe ou réactive tous les microphones Windows actifs. L’état est affiché dans la carte Audio Windows.",
            ActionKind.AudioOutput => "Alterne entre deux sorties par défaut Windows. Les applications réglées sur une sortie fixe peuvent ne pas suivre ce changement.",
            ActionKind.Spotify => "Les commandes de lecture ciblent Spotify pour Windows. Volume +/− règle uniquement sa session audio Windows par pas de 5 %, sans modifier YouTube, un jeu ou le volume général. Lancez une lecture Spotify pour créer sa session audio ; le lecteur Spotify dans un navigateur n’est pas pris en charge.",
            ActionKind.Deezer => "Les commandes de lecture ciblent l’application Deezer pour Windows. Volume +/− règle uniquement sa session audio Windows par pas de 5 %, sans modifier les autres applications ni le volume général. Deezer doit exposer une session multimédia Windows ; le lecteur dans un navigateur n’est pas pris en charge.",
            ActionKind.Profile => "Change de profil avec cette touche. Choisissez un profil précis, le suivant ou le précédent. Le calibrage reste commun.",
            ActionKind.System => "Ouvre un réglage ou un outil Windows. Le verrouillage protège l’accès à votre session sans arrêter vos applications.",
            _ => "Contrôles multimédias généraux de Windows : peuvent agir sur YouTube ou un autre lecteur actif."
        };
        if (ActionPicker.SelectedIndex < 0) ActionHelp.Text = "Cette ancienne action a été retirée. Choisissez une nouvelle action dans la bibliothèque.";
        UpdateApplicationSummary();
    }
    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        if ((ActionKind)ActionPicker.SelectedIndex == ActionKind.Folder)
        {
            using var dialog = new Forms.FolderBrowserDialog();
            if (WithProfileSelectionLocked(() => dialog.ShowDialog()) == Forms.DialogResult.OK) TargetEditor.Text = dialog.SelectedPath;
        }
        else
        {
            var dialog = new OpenFileDialog { Filter = "Applications et raccourcis|*.exe;*.lnk|Tous les fichiers|*.*", CheckFileExists = true };
            if (WithProfileSelectionLocked(() => dialog.ShowDialog(this)) == true) TargetEditor.Text = dialog.FileName;
        }
    }
    private void ProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || ProfilePicker.SelectedItem is not Profile next) return;
        bool switched = editingBoardId is { } deviceId
            ? SwitchBoardProfile(deviceId, next)
            : SwitchProfile(next, openInEditor: true);
        if (!switched) RefreshProfiles();
    }
    private string NewProfileName() => string.IsNullOrWhiteSpace(ProfileName.Text) ? "Nouveau profil" : ProfileName.Text.Trim();
    private void CreateProfile(object sender, RoutedEventArgs e) => AddProfile(false);
    private void DuplicateProfile(object sender, RoutedEventArgs e) => AddProfile(true);
    private void AddProfile(bool duplicate)
    {
        if (settings.Profiles.Count >= 100) { ReportError("Limite de 100 profils atteinte."); return; }
        if (!SaveEditor()) return;
        CancelPendingGestures(); editingLong = false;
        Guid previous = settings.ActiveProfile.Id;
        var profile = new Profile { Name = NewProfileName() };
        if (duplicate)
        {
            const string suffix = " (copie)";
            string name = NewProfileName();
            profile = ProfileExchange.CopyAsNew([EditorProfile])[0];
            profile.Name = name[..Math.Min(name.Length, 60 - suffix.Length)] + suffix;
        }
        settings.Profiles.Add(profile); settings.ActiveProfileId = profile.Id;
        if (!Persist()) { settings.Profiles.Remove(profile); settings.ActiveProfileId = previous; }
        else UseKeyboardProfileInEditor();
        RefreshProfiles(); LoadEditor();
    }
    private void RenameProfile(object sender, RoutedEventArgs e)
    {
        if (!SaveEditor()) return;
        string previous = EditorProfile.Name;
        EditorProfile.Name = NewProfileName();
        if (!Persist()) EditorProfile.Name = previous;
        RefreshProfiles(); LoadEditor();
    }
    private void DeleteProfile(object sender, RoutedEventArgs e)
    {
        if (settings.Profiles.Count == 1) { StatusText.Text = "Conservez au moins un profil."; return; }
        if (!SaveEditor()) return;
        var previous = EditorProfile;
        if (settings.BoardBindings.Values.Any(binding => binding.Enabled && binding.ProfileId == previous.Id))
        {
            ReportError("Ce profil est utilisé par un macropad. Attribuez-lui un autre profil depuis ses options avant de le supprimer.");
            return;
        }
        if (WithProfileSelectionLocked(() => MessageBox.Show(this, $"Supprimer le profil « {previous.Name} » ?", "DeckPilot", MessageBoxButton.YesNo)) != MessageBoxResult.Yes) return;
        CancelPendingGestures(); editingLong = false;
        Guid active = settings.ActiveProfileId;
        int index = settings.Profiles.IndexOf(previous);
        settings.Profiles.RemoveAt(index);
        if (active == previous.Id) settings.ActiveProfileId = settings.Profiles[0].Id;
        if (!Persist()) { settings.Profiles.Insert(index, previous); settings.ActiveProfileId = active; }
        RefreshProfiles(); LoadEditor();
    }
    private void OnDeckKey(object? sender, DeckKeyEventArgs e)
    {
        if (firmwareOpen) return;
        if (shortcutRecording)
        {
            e.Handled = true;
            ShortcutRecordingHint.Text = "F13–F24 est réservé au macropad. Choisissez une autre combinaison, ou Échap pour annuler.";
            return;
        }
        if (calibrating)
        {
            e.Handled = true;
            int key = e.Key;
            if (serialCalibrationId == null) Dispatcher.BeginInvoke(() => { if (serialCalibrationId == null) CaptureKey(key); });
            return;
        }
        if (!settings.IsCalibrated) return;
        int index = settings.KeyMap.IndexOf(e.Key);
        if (index < 0) return;
        var action = settings.ActiveProfile.Buttons[index].Copy();
        e.Handled = action.Kind != ActionKind.Passthrough;
        if (editingBoardId == null) { pressedUntil[index] = Environment.TickCount64 + 180; QueueFeedback(); }
        if (gestures.Begin(e.Key, index, action, Environment.TickCount64) is { } invocation) RunGesture(invocation);
        if (gestures.HasPending) gestureTimer.Start();
    }
    private async void TestActionClick(object sender, RoutedEventArgs e)
    {
        if (ActionPicker.SelectedIndex < 0)
        {
            ReportError("Cette ancienne action a été retirée. Choisissez une nouvelle action dans la bibliothèque.");
            return;
        }
        if (calibrating || firmwareOpen || !SaveEditor()) return;
        var action = EditedAction.CopyBasic();
        if (action.Kind == ActionKind.Profile && editingBoardId is { } deviceId)
        {
            if (CurrentEditingBinding()?.ProfileId != EditorProfile.Id || !serialDecks.TryGetValue(deviceId, out var deck))
            {
                ReportError("Ce macropad doit utiliser le profil affiché en mode DeckPilot pour tester le changement de profil.");
                return;
            }
            await ExecuteActionAsync(selected, action, deck, EditorProfile.Id, deck.Revision);
            return;
        }
        await ExecuteActionAsync(selected, action, editorTest: true);
    }
    private async Task ExecuteActionAsync(int index, ButtonAction action, SerialDeck? deck = null, Guid? deviceProfile = null, int revision = 0, bool editorTest = false)
    {
        if (action.Kind == ActionKind.Passthrough || lifetime.IsCancellationRequested) return;
        if (!ActionSearch.IsAvailable(action.Kind)) { ReportError("Cette ancienne action a été retirée. Choisissez une nouvelle action dans la bibliothèque."); return; }
        Guid sourceProfile = deviceProfile ?? (editorTest ? EditorProfile.Id : settings.ActiveProfile.Id);
        int generation = gestureGeneration;
        bool displayFeedback = sourceProfile == EditorProfile.Id && (editorTest || string.Equals(editingBoardId, deck?.Id, StringComparison.OrdinalIgnoreCase));
        bool Current() => deck == null ? sourceProfile == (editorTest ? EditorProfile.Id : settings.ActiveProfile.Id) && generation == gestureGeneration
            : IsSerialActionCurrent(deck, sourceProfile, revision);
        string title = string.IsNullOrWhiteSpace(action.Label) ? ActionSearch.KindName(action.Kind) : action.Label;
        int ticket = displayFeedback ? ++executionTickets[index] : 0;
        long dispatchedAt = Environment.TickCount64;
        if (displayFeedback) SetFeedback(index, DeckKeyFeedback.Running, "Action en cours…");
        try
        {
            // Let WPF render feedback before dispatching; keyboard commands stay on the UI thread.
            if (IsInterfaceActive) await Dispatcher.Yield(DispatcherPriority.Render);
            if (lifetime.IsCancellationRequested || !Current() || calibrating || firmwareOpen)
            {
                if (displayFeedback && !lifetime.IsCancellationRequested && sourceProfile == EditorProfile.Id && executionTickets[index] == ticket)
                    SetFeedback(index, DeckKeyFeedback.Ready, "Action annulée · Le contexte a changé.");
                return;
            }
            if (action.Kind == ActionKind.Profile)
            {
                var destination = ProfileNavigation.Resolve(settings, action.Target, deviceProfile);
                bool switched = deck == null ? SwitchProfile(destination)
                    : SwitchBoardProfile(deck.Id, destination);
                if (switched)
                {
                    AddActivity(title, true, "Profil actif · " + destination.Name);
                    if (displayFeedback && sourceProfile == destination.Id && executionTickets[index] == ticket)
                        SetFeedback(index, DeckKeyFeedback.Success, "Ce profil est déjà actif ✓");
                }
                else
                {
                    AddActivity(title, false, "Changement de profil impossible");
                    if (displayFeedback && executionTickets[index] == ticket)
                        SetFeedback(index, DeckKeyFeedback.Error, "Changement de profil impossible · " + StatusText.Text);
                }
                return;
            }
            if (action.Kind is ActionKind.Microphone or ActionKind.AudioOutput)
            {
                await Task.Run(() => { if (action.Kind == ActionKind.Microphone) WindowsAudio.ToggleMicrophones(); else WindowsAudio.ToggleOutput(action.Target, action.Arguments); });
                await RefreshAudioAsync();
            }
            else if (action.Kind == ActionKind.Soundboard)
            {
                if (!Guid.TryParse(action.Target, out var soundId) || settings.Soundboard.Clips.FirstOrDefault(c => c.Id == soundId) is not { } clip) throw new IOException("Son du soundboard introuvable. Choisis un son dans l’éditeur.");
                if (Audio.Toggle(clip.Id, clip.FilePath)) ShowSoundboardOverlay(clip.Name);
            }
            else if (action.Kind == ActionKind.Spotify)
            {
                if (action.Key is 0xAF or 0xAE) await SpotifyVolumeController.RunAsync(action.Key, lifetime.Token);
                else await SpotifyController.RunAsync(action.Key, lifetime.Token);
            }
            else if (action.Kind == ActionKind.Deezer)
            {
                if (action.Key is 0xAF or 0xAE) await DeezerVolumeController.RunAsync(action.Key, lifetime.Token);
                else await DeezerController.RunAsync(action.Key, lifetime.Token);
            }
            else if (action.Kind == ActionKind.Application && ApplicationTarget.IsDeckPilot(action.Target))
                ShowMain();
            else if (action.Kind is ActionKind.Application or ActionKind.Folder or ActionKind.Website or ActionKind.System)
                await Task.Run(() => ActionRunner.Run(action));
            else ActionRunner.Run(action);
            AddActivity(title, true, $"Bouton {index + 1:00} · Action envoyée");
            // Keep short actions readable, without delaying their actual execution.
            int remaining = (int)Math.Max(0, 300 - (Environment.TickCount64 - dispatchedAt));
            if (remaining > 0 && IsInterfaceActive) await Task.Delay(remaining, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            if (displayFeedback && EditorProfile.Id == sourceProfile && executionTickets[index] == ticket)
                SetFeedback(index, DeckKeyFeedback.Success, "Action envoyée ✓");
            StatusText.Text = $"Action envoyée · {title}";
        }
        catch (Exception ex)
        {
            if (lifetime.IsCancellationRequested) return;
            AddActivity(title, false, $"Bouton {index + 1:00} · Échec de l’action");
            if (displayFeedback && EditorProfile.Id == sourceProfile && executionTickets[index] == ticket)
                SetFeedback(index, DeckKeyFeedback.Error, "Échec · " + ex.Message);
            ReportError($"Action impossible ({action.Kind}) : " + ex.Message);
        }
    }
    private async void FirmwareClick(object sender, RoutedEventArgs e) => await OpenFirmwareAsync();
    private async Task OpenFirmwareAsync(string? deviceId = null)
    {
        if (updateBusy || firmwareOpen || firmwarePromptActive || OwnedWindows.Count > 0 || calibrating || lifetime.IsCancellationRequested) return;
        if (!SaveEditor()) return;
        CancelShortcutRecording();
        string preferredId = deviceId ?? boardState?.Device?.DeviceId ?? settings.PreferredBoardDeviceId;
        CancelInputGestures(); firmwareOpen = true;
        try
        {
            if (boardConnection != null) await boardConnection.PauseAsync();
            ShowMain();
            var dialog = new FirmwareWindow(preferredId) { Owner = this };
            dialog.ShowDialog();
            if (dialog.SelectedDeviceId is { Length: > 0 } id)
            {
                SelectBoardDetails(id);
            }
        }
        catch (Exception ex) { ReportError("Firmware : " + ex.Message); }
        finally { firmwareOpen = false; boardConnection?.Resume(); }
    }
    private void CalibrateClick(object sender, RoutedEventArgs e) => BeginCalibration(boardState?.SerialInput == true ? boardState.Device?.DeviceId : null);
    private void BeginCalibration(string? deviceId = null)
    {
        if (!SaveEditor()) return;
        CancelShortcutRecording(); CancelInputGestures(); captured.Clear(); calibrating = true;
        serialCalibrationId = deviceId;
        CalibrationTitle.Text = deviceId != null ? $"Calibrage du macropad · {boardState?.Boards.FirstOrDefault(board => board.Device.DeviceId == deviceId)?.Device.Port}" : "Calibrage des touches clavier";
        CalibrationOverlay.Visibility = Visibility.Visible; CalibrationError.Text = layoutChanged ? "Disposition corrigée : 3 lignes de 4. Recalibrez les positions ; vos profils sont conservés." : "Les actions personnalisées sont suspendues pendant le calibrage.";
        UpdateCalibration();
    }
    private void CaptureKey(int key)
    {
        if (!calibrating) return;
        if (captured.Contains(key)) { CalibrationError.Text = $"{Calibration.KeyName(key)} est déjà attribuée. Appuyez sur un autre bouton physique."; return; }
        captured.Add(key);
        if (captured.Count == 12)
        {
            string? deviceId = serialCalibrationId;
            EndCalibration();
            bool saved;
            if (deviceId != null)
                saved = settings.BoardBindings.TryGetValue(deviceId, out var binding) && SaveBoardBinding(deviceId, binding with { KeyMap = [.. captured] });
            else
            {
                var previous = settings.KeyMap;
                settings.KeyMap = [.. captured];
                saved = Persist();
                if (saved) layoutChanged = false;
                else settings.KeyMap = previous;
            }
            LoadEditor();
            if (saved) StatusText.Text = "Calibrage terminé · Vos 12 boutons sont prêts !";
            _ = CheckForUpdatesAsync(false);
        }
        else { CalibrationError.Text = "Bien reçu. Passez au bouton suivant."; UpdateCalibration(); }
    }
    private void UpdateCalibration()
    {
        CalibrationPrompt.Text = $"Étape {captured.Count + 1}/12 · Appuyez sur le bouton ligne {captured.Count / 4 + 1}, colonne {captured.Count % 4 + 1}.";
        for (int i = 0; i < 12; i++)
        {
            calibrationCells[i].Background = Brush(i == captured.Count ? "#403C4A" : i < captured.Count ? "#2F2D33" : "#1C1D1C");
            calibrationCells[i].BorderBrush = Brush(i == captured.Count ? "#9C91B3" : "#505350");
            calibrationLabels[i].Text = i < captured.Count ? Calibration.KeyName(captured[i]) + " ✓" : $"{i + 1:00}";
        }
    }
    private void RestartCalibration(object sender, RoutedEventArgs e) => BeginCalibration(serialCalibrationId);
    private void EndCalibration()
    {
        serialCalibrationId = null;
        calibrating = false;
        CalibrationOverlay.Visibility = Visibility.Collapsed;
    }
    private void CancelCalibration(object sender, RoutedEventArgs e)
    {
        EndCalibration();
        StatusText.Text = "Calibrage annulé · Aucun changement enregistré.";
    }
    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Ouvrir DeckPilot", null, (_, _) => Dispatcher.Invoke(ShowMain));
        trayProfiles = new Forms.ToolStripMenuItem("Profils"); menu.Items.Add(trayProfiles);
        menu.Items.Add("Quitter", null, (_, _) => Dispatcher.Invoke(() => { quitting = true; Close(); }));
        try
        {
            trayIcon = BrandAssets.CreateTrayIcon();
            tray = new Forms.NotifyIcon { Icon = trayIcon, Text = BetaEnvironment.DisplayName, ContextMenuStrip = menu };
            tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowMain);
            RefreshTrayProfiles();
            tray.Visible = true;
        }
        catch
        {
            tray?.Dispose();
            trayIcon?.Dispose();
            menu.Dispose();
            tray = null;
            trayIcon = null;
            trayProfiles = null;
            throw;
        }
    }
    private void ShowMain() { Show(); WindowState = WindowState.Normal; Activate(); }
    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (firmwareOpen) { e.Cancel = true; return; }
        SaveWindowPlacement();
        SaveEditor();
        if (!quitting && tray != null)
        {
            // Never leave a hidden calibration consuming the user's keys.
            if (calibrating)
            {
                EndCalibration();
                StatusText.Text = "Calibrage annulé à la fermeture de la fenêtre.";
            }
            e.Cancel = true; Hide();
        }
    }
    private void ReportError(string message)
    {
        FeedbackDiagnostics.RecordError(message);
        StatusText.Text = message;
        if (!IsVisible && tray != null) { tray.BalloonTipTitle = "DeckPilot"; tray.BalloonTipText = message; tray.ShowBalloonTip(4000); }
    }
    private void ChooseApplicationClick(object sender, RoutedEventArgs e)
    {
        var picker = new ApplicationPicker { Owner = this };
        bool chosen = WithProfileSelectionLocked(() => picker.ShowDialog()) == true;
        // A manual refresh in the picker also updates an already-open action search.
        if (applicationsLoaded && !applicationsLoading) _ = LoadActionApplicationsAsync();
        if (!chosen || picker.SelectedApplication is not { } app) return;
        TargetEditor.Text = app.Target;
        pickedApplicationName = app.Name;
        if (string.IsNullOrWhiteSpace(LabelEditor.Text)) LabelEditor.Text = app.Name[..Math.Min(50, app.Name.Length)];
        UpdateApplicationSummary(); SaveEditor();
    }
    private void ChooseDeckPilotClick(object sender, RoutedEventArgs e)
    {
        TargetEditor.Text = ApplicationTarget.DeckPilot;
        pickedApplicationName = "DeckPilot";
        if (string.IsNullOrWhiteSpace(LabelEditor.Text)) LabelEditor.Text = "Ouvrir DeckPilot";
        UpdateApplicationSummary(); SaveEditor();
    }
    private void TargetChanged(object sender, TextChangedEventArgs e)
    {
        if (loading) return;
        pickedApplicationName = ""; UpdateApplicationSummary();
    }
    private void UpdateApplicationSummary()
    {
        string target = TargetEditor.Text.Trim();
        SelectedApplicationName.Text = !string.IsNullOrWhiteSpace(pickedApplicationName) ? pickedApplicationName :
            target.Length == 0 ? "Parcourir les applications installées" : ApplicationTarget.IsDeckPilot(target) ? "DeckPilot · cette application" : ApplicationTarget.IsPackaged(target) ? "Application Windows sélectionnée" : Path.GetFileNameWithoutExtension(target);
        SelectedApplicationIcon.Source = ApplicationIcons.ForTarget(target);
        bool builtIn = ActionPicker.SelectedIndex == (int)ActionKind.Application && ApplicationTarget.IsDeckPilot(target);
        bool packaged = ActionPicker.SelectedIndex == (int)ActionKind.Application && ApplicationTarget.IsPackaged(target);
        TargetEditor.Visibility = packaged || builtIn ? Visibility.Collapsed : Visibility.Visible;
        if (ActionPicker.SelectedIndex == (int)ActionKind.Application)
        {
            ArgumentsPanel.Visibility = packaged || builtIn ? Visibility.Collapsed : Visibility.Visible;
            TargetLabel.Text = packaged || builtIn ? "Remplacer par un fichier" : "Chemin du programme";
        }
    }
    private void RefreshTrayProfiles()
    {
        if (trayProfiles == null) return;
        trayProfiles.DropDownItems.Clear();
        foreach (var profile in settings.Profiles)
        {
            var item = new Forms.ToolStripMenuItem(profile.Name.Replace("&", "&&")) { Checked = profile.Id == settings.ActiveProfile.Id };
            item.Click += (_, _) => Dispatcher.Invoke(() => { if (!firmwareOpen && !calibrating && OwnedWindows.Count == 0) SwitchProfile(profile, openInEditor: true); });
            trayProfiles.DropDownItems.Add(item);
        }
    }
    private void OnBoardStateChanged(BoardConnectionState state)
    {
        if (lifetime.IsCancellationRequested) return;
        var previous = boardState;
        if (previous != null && previous.Kind == state.Kind && previous.Message == state.Message
            && previous.Device == state.Device && previous.Info == state.Info && previous.Telemetry == state.Telemetry
            && previous.SerialInput == state.SerialInput && previous.ConnectedCount == state.ConnectedCount
            && previous.Devices.SequenceEqual(state.Devices) && previous.Boards.SequenceEqual(state.Boards)) return;
        ApplyBoardState(state);
    }
    private void ApplyBoardState(BoardConnectionState state)
    {
        if (lifetime.IsCancellationRequested) return;
        if (boardState?.Kind != state.Kind || boardState?.ConnectedCount != state.ConnectedCount)
            FeedbackDiagnostics.RecordEvent("Macropad", $"{state.Kind} · {state.ConnectedCount} connecté(s)");
        if (boardState?.ConnectedCount > 0 && state.ConnectedCount == 0) CancelPendingGestures();
        boardState = state;
        bool connected = state.ConnectedCount > 0;
        DeckAvailabilityStatus.Text = state.ConnectedCount > 1 ? $"{state.ConnectedCount} macropads" : state.Kind switch
        {
            BoardConnectionKind.Connected => "Connecté",
            BoardConnectionKind.Disconnected => "Hors ligne",
            BoardConnectionKind.ChooseDevice => "Choisir la carte",
            BoardConnectionKind.Paused => "Firmware",
            BoardConnectionKind.Unidentified => "Carte à identifier",
            BoardConnectionKind.Error => "Liaison indisponible",
            _ => "Connexion…"
        };
        DeckConnectionDot.Fill = Brush(connected ? "#B3A5D1" : "#ADAEB9");
        DeckConnectionPill.Background = Brush(connected ? "#373046" : "#36353E");
        DeckAvailabilityHint.Text = connected ? "Configuration sur ce PC · Cliquez sur une touche pour la modifier."
            : state.Kind == BoardConnectionKind.Disconnected ? "Carte débranchée · Modifiez et testez vos actions sur ce PC."
            : "Vos profils restent modifiables et testables pendant la connexion.";
        if (BoardConnectionStatus.Text != state.Message)
        {
            BoardConnectionStatus.Text = state.Message;
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(BoardConnectionStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        BoardConnectionStatus.Foreground = Brush(state.Kind == BoardConnectionKind.Connected ? "#B1A8C4" : state.Kind is BoardConnectionKind.Error or BoardConnectionKind.Unidentified ? "#D1B18C" : "#A5AAA6");
        var detailsBoard = state.Boards.FirstOrDefault(item => item.Device.DeviceId == state.Device?.DeviceId);
        BoardDetailsTitle.Text = detailsBoard == null ? "Réglages des macropads"
            : $"Réglages · {BoardDisplayName(detailsBoard)} ({detailsBoard.Device.Port})";
        string installed = state.Info?.Firmware.Version ?? "";
        bool upgrade = bundledFirmware != null && state.Info != null && Version.Parse(installed) < Version.Parse(bundledFirmware.Version);
        BoardFirmwareStatus.Text = installed.Length > 0 ? $"Firmware {installed}" + (upgrade ? $" · {bundledFirmware!.Version} disponible" : bundledFirmware != null && installed == bundledFirmware.Version ? " · À jour" : "") : bundledFirmware == null ? bundledFirmwareError.Length > 0 ? bundledFirmwareError : "Lecture du firmware inclus…" : $"Firmware inclus : {bundledFirmware.Version}";
        FirmwareButton.Content = upgrade ? $"Installer le firmware {bundledFirmware!.Version}…" : "Firmware du macropad…";
        BoardLinkDetails.Text = state.Info?.Protocol == 2
            ? state.Telemetry is { } t ? $"USB actif · {(t.LatencyMilliseconds >= 0 ? t.LatencyMilliseconds + " ms" : "Synchronisation")} · {System.Numerics.BitOperations.PopCount((uint)t.Mask)}/12 enfoncés" : "Liaison USB identifiée · Synchronisation…"
            : state.Info != null ? "Liaison classique · Diagnostic en direct disponible avec le nouveau firmware."
            : state.Kind == BoardConnectionKind.Error ? "Fermez les autres outils qui utilisent la carte. DeckPilot tente de se reconnecter automatiquement."
            : "Les touches F13–F24 restent utilisables en mode clavier.";
        ApplyBoardInputSettings();
        RefreshBoardCards();
        ApplyHardwareHighlights();
    }
    private void AutoFirmwareClick(object sender, RoutedEventArgs e)
    {
        settings.AutoCheckFirmware = AutoFirmwareCheck.IsChecked == true; Persist();
    }
    private async Task OfferFirmwareUpdateAsync()
    {
        if (Environment.TickCount64 < firmwareQuietUntil || Environment.TickCount64 - startedAt < 15000 || !settings.AutoCheckFirmware || settings.FirmwareSnoozedUntil > DateTimeOffset.UtcNow || bundledFirmware == null || boardState?.Kind != BoardConnectionKind.Connected || boardState.Info == null || calibrating || updateBusy || firmwareOpen || firmwarePromptActive || OwnedWindows.Count > 0 || lifetime.IsCancellationRequested) return;
        var current = boardState.Info.Firmware;
        if (Version.Parse(current.Version) >= Version.Parse(bundledFirmware.Version)) return;
        string offer = boardState.Device!.DeviceId + "|" + bundledFirmware.Version;
        if (!firmwareOffered.Add(offer)) return;
        firmwarePromptActive = true;
        bool accepted = false;
        try
        {
            string message = $"Le firmware {bundledFirmware.Version} est disponible pour votre DeckPilot (version actuelle : {current.Version}).\n\nOuvrir l’installation ? Le flash nécessitera votre confirmation.";
            var answer = IsVisible ? MessageBox.Show(this, message, "Mise à jour du firmware", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No)
                : MessageBox.Show(message, "Mise à jour du firmware", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No);
            settings.FirmwareSnoozedUntil = DateTimeOffset.UtcNow.AddHours(24); Persist();
            accepted = answer == MessageBoxResult.Yes;
        }
        finally { firmwarePromptActive = false; }
        // The manager rejects concurrent prompts; release this prompt before
        // handing over to it so accepting the notification actually opens it.
        if (accepted) await OpenFirmwareAsync();
    }
    private void CopyDiagnosticClick(object sender, RoutedEventArgs e)
    {
        var state = boardState;
        string latency = state?.Telemetry is { LatencyMilliseconds: >= 0 } telemetry ? telemetry.LatencyMilliseconds.ToString() : "Inconnue";
        string text = $"DeckPilot {UpdateService.DisplayVersion}\nÉtat : {state?.Message ?? "Initialisation"}\nPort : {state?.Device?.Port ?? "Aucun"}\nFirmware : {state?.Info?.Firmware.Version ?? "Non identifié"}\nFirmware inclus : {bundledFirmware?.Version ?? "Indisponible"}\nProtocole : {state?.Info?.Protocol.ToString() ?? "Non identifié"}\nLatence : {latency} ms\nTemps de fonctionnement : {TimeSpan.FromMilliseconds(state?.Telemetry?.Uptime ?? 0)}\n";
        try { Clipboard.SetText(text); StatusText.Text = "Diagnostic copié. Vous pouvez le joindre à un signalement de problème."; }
        catch (Exception ex) { ReportError("Copie impossible : " + ex.Message); }
    }
    private async void CheckUpdateClick(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(true);
    private void AutoUpdateClick(object sender, RoutedEventArgs e)
    {
        if (BetaEnvironment.IsEnabled) return;
        settings.AutoCheckUpdates = AutoUpdateCheck.IsChecked == true; Persist();
        UpdateStatus.Text = settings.AutoCheckUpdates ? "Recherche automatique activée." : "Recherche automatique désactivée.";
        if (settings.AutoCheckUpdates) _ = CheckForUpdatesAsync(false);
    }
    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (BetaEnvironment.IsEnabled || updateBusy || firmwareOpen || firmwarePromptActive || OwnedWindows.Count > 0 || calibrating || lifetime.IsCancellationRequested || (!manual && (!settings.AutoCheckUpdates || settings.UpdateSnoozedUntil > DateTimeOffset.UtcNow || DateTimeOffset.UtcNow - lastUpdateCheck < TimeSpan.FromMinutes(5)))) return;
        lastUpdateCheck = DateTimeOffset.UtcNow;
        updateBusy = true; UpdateCheckButton.IsEnabled = false; UpdateStatus.Text = "Recherche d’une mise à jour…";
        try
        {
            var release = await updateService.CheckAsync(lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            if (release == null) { UpdateStatus.Text = "Vous utilisez la dernière version."; return; }
            UpdateStatus.Text = $"Version {release.Version} disponible.";
            var dialog = new UpdateWindow(updateService, release);
            if (IsVisible) { dialog.Owner = this; dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            if (dialog.ShowDialog() != true || dialog.Staged == null)
            {
                settings.UpdateSnoozedUntil = DateTimeOffset.UtcNow.AddHours(24); Persist();
                UpdateStatus.Text = "Rappel demain, ou vérification manuelle."; return;
            }
            if (!SaveEditor()) { UpdateStatus.Text = "Mise à jour suspendue : vos réglages n’ont pas pu être enregistrés."; return; }
            UpdateStatus.Text = "Redémarrage pour installer la mise à jour…";
            bool shutdown = await updateService.StartInstallerAsync(dialog.Staged, !IsVisible,
                StartupService.PreferenceEnabled, settings.AutoCheckUpdates, settings.ReduceMotion);
            if (shutdown) { quitting = true; Application.Current.Shutdown(); }
            else
            {
                firmwareQuietUntil = Environment.TickCount64 + 300000;
                UpdateStatus.Text = "L’installateur va s’ouvrir pour confirmer vos préférences et terminer la mise à jour.";
            }
        }
        catch (OperationCanceledException) { if (!lifetime.IsCancellationRequested) UpdateStatus.Text = "La vérification a pris trop de temps. Réessayez plus tard."; }
        catch (Exception ex)
        {
            if (!lifetime.IsCancellationRequested)
            {
                UpdateStatus.Text = "Mise à jour indisponible. Réessayez plus tard.";
                if (manual) ReportError(ex.Message);
            }
        }
        finally { updateBusy = false; if (!quitting) UpdateCheckButton.IsEnabled = true; }
    }
    public void ReportUpdateFailure() => ReportError("La mise à jour n’a pas pu démarrer. L’ancienne version a été conservée ou restaurée.");
    public void RequestInstallerExit()
    {
        if (firmwareOpen || updateBusy || !SaveEditor()) return;
        quitting = true; Close();
    }
    private void StartupClick(object sender, RoutedEventArgs e)
    {
        if (BetaEnvironment.IsEnabled) return;
        try
        {
            StartupService.Set(StartupCheck.IsChecked == true);
            RefreshStartupState();
            StatusText.Text = StartupStatus.Text;
        }
        catch (Exception ex) { RefreshStartupState(); ReportError("Démarrage automatique : " + ex.Message); }
    }
}
