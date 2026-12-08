using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DeckPilot.Core;

namespace DeckPilot.Windows;

public partial class MainWindow
{
    private readonly Dictionary<string, MacropadCard> boardCards = new(StringComparer.OrdinalIgnoreCase);
    private string? editingBoardId;
    private Guid? editingProfileId;
    private bool showKeyboardGrid;
    private bool boardKeySelected;
    private Profile EditorProfile => editingProfileId is { } id
        ? settings.Profiles.FirstOrDefault(profile => profile.Id == id) ?? settings.ActiveProfile
        : settings.ActiveProfile;

    private void UseKeyboardProfileInEditor()
    {
        editingBoardId = null;
        editingProfileId = null;
    }

    private void ShowKeyboardProfilesClick(object sender, RoutedEventArgs e)
    {
        if (!SaveEditor()) return;
        showKeyboardGrid = true;
        UseKeyboardProfileInEditor();
        editingLong = false;
        RefreshProfiles();
        LoadEditor();
        ControlTabs.SelectedItem = ActionsTab;
        ProfilePicker.BringIntoView();
        ProfilePicker.Focus();
    }

    private void ReturnToBoardsClick(object sender, RoutedEventArgs e)
    {
        if (!SaveEditor()) return;
        showKeyboardGrid = false;
        boardKeySelected = false;
        RefreshBoardCards();
        DeckEditorScroll.ScrollToTop();
    }

    private void RefreshBoardCards()
    {
        if (BoardCardsPanel == null) return;
        var boards = boardState?.Boards ?? [];
        foreach (var retired in boardCards.Keys.Except(boards.Select(board => board.Device.DeviceId), StringComparer.OrdinalIgnoreCase).ToArray())
        {
            BoardCardsPanel.Children.Remove(boardCards[retired]);
            boardCards.Remove(retired);
        }
        foreach (var board in boards)
        {
            string id = board.Device.DeviceId;
            if (!boardCards.TryGetValue(id, out var card))
            {
                card = new MacropadCard(board) { Margin = new Thickness(6, 0, 6, 12) };
                card.ConfigureRequested += (device, index) =>
                {
                    if (Environment.TickCount64 >= ignoreClickUntil) SelectBoardKey(device, index);
                };
                for (int i = 0; i < 12; i++)
                {
                    int index = i;
                    var key = card.KeyAt(index);
                    WireKeyDragDrop(key, index, () => BoardCardProfile(card.Board)?.Id,
                        () => SelectBoardKey(card.Board, index));
                    WireKeyContextMenu(key, index, () => SelectBoardKey(card.Board, index));
                }
                card.CalibrateRequested += board => BeginCalibration(board.Device.DeviceId);
                card.OptionsRequested += board =>
                {
                    if (!SaveEditor()) return;
                    SelectBoardDetails(board.Device.DeviceId);
                    ControlTabs.SelectedItem = SettingsTab;
                    BoardSettingsExpander.IsExpanded = true;
                    UpdateLayout();
                    BoardSettingsExpander.BringIntoView();
                    BoardSettingsExpander.Focus();
                };
                card.FirmwareRequested += async board => await OpenFirmwareAsync(board.Device.DeviceId);
                boardCards.Add(id, card);
                BoardCardsPanel.Children.Add(card);
                Motion.Reveal(card);
            }
            var binding = settings.BoardBindings.GetValueOrDefault(id);
            bool keyboard = UsesKeyboardProfile(board);
            var profile = BoardCardProfile(board);
            card.Refresh(board, binding, profile, !keyboard && profile != null && BoardSetup.IsShared(settings, id, profile.Id),
                firmwareOpen, keyboard, keyboard ? editingBoardId == null : string.Equals(editingBoardId, id, StringComparison.OrdinalIgnoreCase),
                selected, BoardDisplayName(board), AccentBrushFor);
        }
        UpdateBoardWorkspace();
        RefreshBoardEditBanner();
    }

    private bool UsesKeyboardProfile(BoardLinkState board) =>
        board.Info?.SupportsSerialInput != true && settings.BoardBindings.GetValueOrDefault(board.Device.DeviceId)?.Enabled != true;

    private Profile? BoardCardProfile(BoardLinkState board)
    {
        if (UsesKeyboardProfile(board)) return settings.ActiveProfile;
        var binding = settings.BoardBindings.GetValueOrDefault(board.Device.DeviceId);
        return settings.Profiles.FirstOrDefault(profile => profile.Id == binding?.ProfileId);
    }

    private void UpdateBoardWorkspace()
    {
        if (BoardOverviewPanel == null || ActionLibraryPanel == null) return;
        bool useBoardCards = boardCards.Count > 0 && !showKeyboardGrid;
        BoardOverviewPanel.Visibility = useBoardCards ? Visibility.Visible : Visibility.Collapsed;
        DeckSurface.Visibility = useBoardCards ? Visibility.Collapsed : Visibility.Visible;
        bool canEdit = !useBoardCards || boardKeySelected || boardCards.Values.Any(card => UsesKeyboardProfile(card.Board));
        ActionLibraryPanel.IsEnabled = canEdit;
        EditorPanel.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        ProfileControls.Visibility = ProfileSummary.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        ReturnToBoardsButton.Visibility = showKeyboardGrid && boardCards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BoardOverviewCount.Text = boardCards.Count == 1 ? "1 appareil détecté" : $"{boardCards.Count} appareils détectés";
        BoardOverviewTitle.Text = boardCards.Count == 1 ? "Votre macropad" : "Vos macropads";
        ResizeBoardCards(BoardOverviewPanel.ActualWidth);
    }

    private void BoardOverviewSizeChanged(object sender, SizeChangedEventArgs e) => ResizeBoardCards(e.NewSize.Width);

    private void ResizeBoardCards(double width)
    {
        if (BoardCardsPanel == null) return;
        BoardCardsPanel.Columns = Math.Min(Math.Max(boardCards.Count, 1), width >= 1230 ? 3 : width >= 710 ? 2 : 1);
        BoardCardsPanel.MaxWidth = BoardCardsPanel.Columns == 1 ? 940 : double.PositiveInfinity;
        BoardCardsPanel.HorizontalAlignment = BoardCardsPanel.Columns == 1 ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        BoardCardsPanel.Width = BoardCardsPanel.Columns == 1 && width > 0 ? Math.Min(940, width) : double.NaN;
    }

    private string BoardDisplayName(BoardLinkState board)
    {
        var boards = boardState?.Boards;
        if (boards == null || boards.Count <= 1) return "Votre macropad";
        int index = boards.ToList().FindIndex(item => string.Equals(item.Device.DeviceId, board.Device.DeviceId, StringComparison.OrdinalIgnoreCase));
        return $"Macropad {Math.Max(index, 0) + 1}";
    }

    private BoardBinding? CurrentEditingBinding() =>
        editingBoardId == null ? null : settings.BoardBindings.GetValueOrDefault(editingBoardId);

    private BoardLinkState? CurrentEditingBoard() => editingBoardId == null ? null
        : boardState?.Boards.FirstOrDefault(board => string.Equals(board.Device.DeviceId, editingBoardId, StringComparison.OrdinalIgnoreCase));

    private string EditorKeyName(int index)
    {
        var map = CurrentEditingBinding()?.KeyMap ?? settings.KeyMap;
        return map.Count == 12 ? Calibration.KeyName(map[index]) : $"{index + 1:00}";
    }

    private void RefreshBoardEditBanner()
    {
        if (BoardEditBanner == null) return;
        bool editing = editingBoardId != null && editingProfileId == EditorProfile.Id;
        var board = CurrentEditingBoard();
        bool assigned = CurrentEditingBinding()?.ProfileId == EditorProfile.Id;
        var port = board?.Device.Port;
        BoardEditBanner.Visibility = editing || showKeyboardGrid ? Visibility.Visible : Visibility.Collapsed;
        BoardEditStatus.Text = !editing ? "" : !assigned ? "Ce profil n’est plus celui utilisé par ce macropad."
            : port == null ? "Macropad débranché · Les modifications restent enregistrées sur ce PC." : "";
        BoardEditStatus.Visibility = BoardEditStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ActionBoardTarget.Text = !ActionLibraryPanel.IsEnabled ? "Choisissez une touche sur un macropad"
            : editing ? $"{port ?? "Macropad hors ligne"} · Touche {selected + 1:00}"
            : $"Touche {selected + 1:00} · {EditorProfile.Name}";

        ProfilePickerLabel.Text = editing ? "Profil du macropad" : "Profil clavier actif";
        ProfilePicker.IsEnabled = !editing || assigned;
        AutomationProperties.SetName(ProfilePicker, ProfilePickerLabel.Text);
    }

    private void SelectBoardDetails(string id)
    {
        if (string.Equals(settings.PreferredBoardDeviceId, id, StringComparison.OrdinalIgnoreCase)) return;
        string previous = settings.PreferredBoardDeviceId;
        settings.PreferredBoardDeviceId = id;
        if (Persist()) boardConnection?.Select(id);
        else settings.PreferredBoardDeviceId = previous;
    }

    private void ConfigureBoard(BoardLinkState board, int index) => SelectBoardKey(board, index);

    private bool SelectBoardKey(BoardLinkState board, int index)
    {
        if (firmwareOpen || calibrating || profileSelectionLocks > 0 || OwnedWindows.Count > 0 || !SaveEditor()) return false;
        string id = board.Device.DeviceId;
        var previousBinding = settings.BoardBindings.GetValueOrDefault(id);
        if (UsesKeyboardProfile(board))
        {
            boardKeySelected = true;
            UseKeyboardProfileInEditor();
            showKeyboardGrid = false;
            selected = index;
            editingLong = false;
            RefreshProfiles();
            LoadEditor();
            ControlTabs.SelectedItem = ActionsTab;
            StatusText.Text = $"Profil clavier · Touche {index + 1:00} · Choisissez une action";
            return true;
        }
        BoardSetup setup;
        try { setup = BoardSetup.Prepare(settings, id, board.Device.Port); }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
        {
            ReportError(ex.Message);
            return false;
        }
        string previousDevice = settings.PreferredBoardDeviceId;
        if (setup.AddProfile) settings.Profiles.Add(setup.Profile);
        settings.BoardBindings[id] = setup.Binding;
        settings.PreferredBoardDeviceId = id;
        bool changed = setup.AddProfile || previousBinding != setup.Binding ||
            !string.Equals(previousDevice, id, StringComparison.OrdinalIgnoreCase);
        if (changed && !Persist())
        {
            if (setup.AddProfile) settings.Profiles.Remove(setup.Profile);
            if (previousBinding == null) settings.BoardBindings.Remove(id);
            else settings.BoardBindings[id] = previousBinding;
            settings.PreferredBoardDeviceId = previousDevice;
            return false;
        }

        if (previousBinding?.Enabled != true) boardConnection?.SetSerialDevices(EnabledSerialDevices());
        if (previousBinding?.ProfileId != setup.Binding.ProfileId)
        {
            serialFreeKeys?.ReleaseDevice(id);
            if (serialDecks.TryGetValue(id, out var deck)) deck.Cancel();
        }
        boardConnection?.Select(id);
        CancelPendingGestures();
        showKeyboardGrid = false;
        boardKeySelected = true;
        editingBoardId = id;
        editingProfileId = setup.Profile.Id;
        selected = index;
        editingLong = false;
        RefreshProfiles();
        LoadEditor();
        ControlTabs.SelectedItem = ActionsTab;
        StatusText.Text = $"Macropad {board.Device.Port} · Touche {index + 1:00} · Choisissez une action";
        return true;
    }
}
