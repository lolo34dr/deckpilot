using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace DeckPilot.Windows;

public partial class MainWindow
{
    private bool? compactConfiguration;

    private void ConfigurationWorkspaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 980;
        if (compactConfiguration == compact) return;
        compactConfiguration = compact;
        UpdateConfigurationLayout();
    }

    private void UpdateConfigurationLayout()
    {
        bool stacked = compactConfiguration == true;
        PanelWorkspaceColumn.Width = new GridLength(stacked ? 0 : 360);
        ConfigurationSplitter.Visibility = stacked ? Visibility.Visible : Visibility.Collapsed;
        PanelWorkspaceRow.Height = new GridLength(stacked ? 8 : 0);
        DeckWorkspaceRow.Height = new GridLength(stacked ? 3 : 1, GridUnitType.Star);
        ConfigurationBottomRow.Height = stacked ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumnSpan(DeckEditorScroll, stacked ? 2 : 1);
        Grid.SetRow(ActionLibraryPanel, stacked ? 2 : 0);
        Grid.SetColumn(ActionLibraryPanel, stacked ? 0 : 1);
        Grid.SetColumnSpan(ActionLibraryPanel, stacked ? 2 : 1);
        ActionLibraryPanel.BorderThickness = stacked ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
    }

    private void ShowKeyEditorClick(object sender, RoutedEventArgs e)
    {
        EditorPanel.BringIntoView(new Rect(0, 0, EditorPanel.ActualWidth, Math.Min(120, EditorPanel.ActualHeight)));
        SelectedTitle.Focus();
    }

    private void InitializeBuildMode()
    {
        if (!BetaEnvironment.IsEnabled) return;

        Title = BetaEnvironment.DisplayName;
        StartupCheck.IsEnabled = false;
        AutoUpdateCheck.IsEnabled = false;
        UpdateCheckButton.IsEnabled = false;
        AutoUpdateCheck.IsChecked = false;
        StartupStatus.Text = "Le démarrage avec Windows est désactivé pour cette bêta.";
        UpdateStatus.Text = "Cette bêta locale ne recherche pas de mises à jour.";
        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        const string marker = "-hybrid-beta.";
        var markerIndex = version?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
        VersionLabel.Text += markerIndex >= 0 ? $" · Bêta {version![(markerIndex + marker.Length)..]}" : " · Bêta";
    }
}
