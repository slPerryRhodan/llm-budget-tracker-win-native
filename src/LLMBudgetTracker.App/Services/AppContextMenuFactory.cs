using System.Windows.Controls;
using LLMBudgetTracker.Core.ViewModels;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Builds the unified Windows 11 Fluent WPF context menu shared by both the
/// system tray icon and the progress bar widget.
/// </summary>
public static class AppContextMenuFactory
{
    public static ContextMenu Create(
        BudgetViewModel viewModel,
        Action openOverview,
        Action openDashboard,
        Action refreshNow,
        Action openSettings,
        Action quitApp)
    {
        var menu = new ContextMenu();

        var overviewItem = new MenuItem { Header = "Open Overview" };
        overviewItem.Click += (_, _) => openOverview();
        menu.Items.Add(overviewItem);

        var dashboardItem = new MenuItem { Header = "Open Dashboard" };
        dashboardItem.Click += (_, _) => openDashboard();
        menu.Items.Add(dashboardItem);

        menu.Items.Add(new Separator());

        var showWidgetItem = new MenuItem
        {
            Header = "Show Progress Bar Widget",
            IsCheckable = true,
            IsChecked = viewModel.FloatingWidgetEnabled
        };
        showWidgetItem.Click += (_, _) => viewModel.FloatingWidgetEnabled = showWidgetItem.IsChecked;
        menu.Items.Add(showWidgetItem);

        var dockWidgetItem = new MenuItem
        {
            Header = "Dock Widget to Taskbar",
            IsCheckable = true,
            IsChecked = viewModel.FloatingWidgetDockedToTaskbar
        };
        dockWidgetItem.Click += (_, _) => viewModel.FloatingWidgetDockedToTaskbar = dockWidgetItem.IsChecked;
        menu.Items.Add(dockWidgetItem);

        menu.Items.Add(new Separator());

        var refreshItem = new MenuItem { Header = "Refresh Now" };
        refreshItem.Click += (_, _) => refreshNow();
        menu.Items.Add(refreshItem);

        var settingsItem = new MenuItem { Header = "Settings..." };
        settingsItem.Click += (_, _) => openSettings();
        menu.Items.Add(settingsItem);

        menu.Items.Add(new Separator());

        var quitItem = new MenuItem { Header = "Quit App" };
        quitItem.Click += (_, _) => quitApp();
        menu.Items.Add(quitItem);

        return menu;
    }
}
