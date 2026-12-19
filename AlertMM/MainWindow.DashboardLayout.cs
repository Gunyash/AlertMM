using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlertMM;

public sealed partial class MainWindow
{
    private double _dashboardWidth;

    private void UpdateDashboardLayout(double width)
    {
        _dashboardWidth = width;
        bool twoColumns = width >= 720;
        Skyline.Visibility = width >= 620 ? Visibility.Visible : Visibility.Collapsed;
        StatusTiles.ColumnDefinitions[1].Width = twoColumns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        StatusTiles.ColumnSpacing = twoColumns ? 10 : 0;
        SetDashboardRows(StatusTiles, twoColumns ? 2 : 4);
        PlaceDashboardCard(TelegramMonitorTile, twoColumns ? 0 : 2, twoColumns ? 1 : 0);
        PlaceDashboardCard(TelegramConnectionTile, twoColumns ? 1 : 3, twoColumns ? 1 : 0);

        ConfigActions.Orientation = width >= 780 ? Orientation.Horizontal : Orientation.Vertical;
        ToolActions.Orientation = width >= 640 ? Orientation.Horizontal : Orientation.Vertical;
        FooterActions.Orientation = width >= 800 ? Orientation.Horizontal : Orientation.Vertical;
        UpdateLatestCardsLayout();
    }

    private void UpdateLatestCardsLayout()
    {
        bool mattermost = LatestNotificationCard.Visibility == Visibility.Visible;
        bool telegram = TelegramLatestCard.Visibility == Visibility.Visible;
        bool both = mattermost && telegram;
        bool any = mattermost || telegram;
        bool twoColumns = _dashboardWidth >= 720 && any;
        DashboardSecondColumn.Width = twoColumns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        DashboardCards.ColumnSpacing = twoColumns ? 10 : 0;

        if (both)
        {
            SetDashboardRows(DashboardCards, twoColumns ? 2 : 3);
            PlaceDashboardCard(LatestNotificationCard, 0, 0);
            PlaceDashboardCard(TelegramLatestCard, twoColumns ? 0 : 1, twoColumns ? 1 : 0);
            PlaceDashboardCard(BrightnessCard, twoColumns ? 1 : 2, 0, twoColumns ? 2 : 1);
        }
        else
        {
            int latestRow = any && !twoColumns ? 1 : 0;
            int latestColumn = twoColumns ? 1 : 0;
            SetDashboardRows(DashboardCards, latestRow + 1);
            PlaceDashboardCard(BrightnessCard, 0, 0);
            PlaceDashboardCard(LatestNotificationCard, latestRow, latestColumn);
            PlaceDashboardCard(TelegramLatestCard, latestRow, latestColumn);
        }

        bool compactPresets = _dashboardWidth < (twoColumns && !both ? 820 : 425);
        BrightnessActions.Orientation = compactPresets ? Orientation.Vertical : Orientation.Horizontal;
    }

    private static void SetDashboardRows(Grid grid, int count)
    {
        while (grid.RowDefinitions.Count < count)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
        }
        while (grid.RowDefinitions.Count > count)
        {
            grid.RowDefinitions.RemoveAt(grid.RowDefinitions.Count - 1);
        }
    }

    private static void PlaceDashboardCard(FrameworkElement card, int row, int column, int columnSpan = 1)
    {
        Grid.SetRow(card, row);
        Grid.SetColumn(card, column);
        Grid.SetColumnSpan(card, columnSpan);
    }
}
