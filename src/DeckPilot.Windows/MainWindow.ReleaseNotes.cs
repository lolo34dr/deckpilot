using System;
using System.IO;
using System.Reflection;
using System.Windows;

namespace DeckPilot.Windows;

public partial class MainWindow
{
    private bool releaseNotesPresented;

    private void InitializeReleaseNotes()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("DeckPilot.ReleaseNotes.fr.txt")
            ?? throw new InvalidDataException("Notes de mise à jour intégrées introuvables.");
        using var reader = new StreamReader(stream);
        ReleaseNotesText.Text = reader.ReadToEnd();
        ReleaseNotesTitle.Text = "Nouveautés de DeckPilot " + UpdateService.CurrentVersion.ToString(3);
        IsVisibleChanged += (_, _) => PresentReleaseNotesIfNeeded();
        ContentRendered += (_, _) => PresentReleaseNotesIfNeeded();
    }

    private void PresentReleaseNotesIfNeeded()
    {
        if (releaseNotesPresented || !IsLoaded || !IsVisible
            || WindowState == WindowState.Minimized || calibrating || firmwareOpen
            || settings.LastSeenRelease == UpdateService.CurrentVersion.ToString(3)) return;
        releaseNotesPresented = true;
        ReleaseNotesPanel.Visibility = Visibility.Visible;
    }

    private void OpenReleaseNotesClick(object sender, RoutedEventArgs e)
    {
        ReleaseNotesPanel.Visibility = Visibility.Visible;
        ReleaseNotesScroll.ScrollToTop();
        CloseReleaseNotesButton.Focus();
    }

    private void CloseReleaseNotesClick(object sender, RoutedEventArgs e)
    {
        string previous = settings.LastSeenRelease;
        settings.LastSeenRelease = UpdateService.CurrentVersion.ToString(3);
        if (!Persist()) settings.LastSeenRelease = previous;
        ReleaseNotesPanel.Visibility = Visibility.Collapsed;
    }
}
