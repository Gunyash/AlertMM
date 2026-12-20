using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlertMM;

public sealed partial class MainWindow
{
    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        OverviewPage.Visibility = sender.SelectedItem == OverviewTab ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = sender.SelectedItem == SettingsTab ? Visibility.Visible : Visibility.Collapsed;
        JournalPage.Visibility = sender.SelectedItem == JournalTab ? Visibility.Visible : Visibility.Collapsed;
        if (sender.SelectedItem == JournalTab) _ = LoadJournalAsync();
    }

    private void UpdateDashboardLayout(double width)
    {
        bool wide = width >= 760;
        int rows = wide ? 2 : 4;
        while (StatusTiles.RowDefinitions.Count < rows)
            StatusTiles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (StatusTiles.RowDefinitions.Count > rows)
            StatusTiles.RowDefinitions.RemoveAt(rows);
        foreach (var grid in new[] { StatusTiles, DashboardCards, Preferences })
        {
            grid.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            grid.ColumnSpacing = wide ? 12 : 0;
            grid.RowSpacing = wide && grid != StatusTiles ? 0 : 12;
        }
        Grid.SetColumn(TelegramMonitorTile, wide ? 1 : 0);
        Grid.SetRow(TelegramMonitorTile, wide ? 0 : 2);
        Grid.SetColumn(TelegramConnectionTile, wide ? 1 : 0);
        Grid.SetRow(TelegramConnectionTile, wide ? 1 : 3);
        Grid.SetColumn(TelegramLatestCard, wide ? 1 : 0);
        Grid.SetRow(TelegramLatestCard, wide ? 0 : 1);
        Grid.SetColumn(BrightnessCard, wide ? 1 : 0);
        Grid.SetRow(BrightnessCard, wide ? 0 : 1);

        bool compact = width < 820;
        Grid.SetColumn(StrengthRow, compact ? 0 : 1);
        Grid.SetRow(StrengthRow, compact ? 1 : 0);
        Grid.SetColumnSpan(StrengthRow, compact ? 2 : 1);
        AppearanceRow.RowSpacing = compact && StrengthRow.Visibility == Visibility.Visible ? 4 : 0;
        ConfigActions.Orientation = width >= 720 ? Orientation.Horizontal : Orientation.Vertical;
        ToolActions.Orientation = width >= 540 ? Orientation.Horizontal : Orientation.Vertical;
        BrightnessActions.Orientation = (wide ? width / 2 : width) >= 432 ? Orientation.Horizontal : Orientation.Vertical;
        JournalActions.Orientation = width >= 580 ? Orientation.Horizontal : Orientation.Vertical;
        TestButtonText.Visibility = width >= 620 ? Visibility.Visible : Visibility.Collapsed;
    }
}
