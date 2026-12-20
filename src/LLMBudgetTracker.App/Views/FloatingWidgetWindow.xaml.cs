using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LLMBudgetTracker.App.Services;
using LLMBudgetTracker.Core.Models;
using LLMBudgetTracker.Core.Services;
using LLMBudgetTracker.Core.ViewModels;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace LLMBudgetTracker.App.Views;

/// <summary>
/// Optional always-on-top draggable mini progress bar pill widget
/// replicating the macOS menu bar's wide live budget indicator on Windows.
/// </summary>
public partial class FloatingWidgetWindow : Window
{
    private readonly BudgetViewModel _viewModel;
    private readonly ISettingsStore _settings;
    private readonly Action _openPopover;

    public FloatingWidgetWindow(
        BudgetViewModel viewModel,
        ISettingsStore settings,
        Action openPopover)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _settings = settings;
        _openPopover = openPopover;

        WindowBoundsPersistence.RestoreFloatingWidgetPosition(this, _settings);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        SizeChanged += (_, _) => UpdateVisuals();
        Closed += (_, _) => _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        UpdateVisuals();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.BeginInvoke(UpdateVisuals);

    private void UpdateVisuals()
    {
        var accentColor = ParseColor(_viewModel.PacingBarHexColor);
        var accentBrush = new SolidColorBrush(accentColor);
        var progress = Math.Clamp(_viewModel.BudgetPercentage, 0.0, 1.0);

        BudgetLabel.Text = _viewModel.MenuBarText;
        TooltipTitleText.Text = _viewModel.MenuBarTooltipTitle;
        TooltipBodyText.Text = _viewModel.MenuBarTooltipBody;

        ProgressTrack.Visibility = Visibility.Collapsed;
        ProgressFill.Visibility = Visibility.Collapsed;
        StatusDot.Visibility = Visibility.Collapsed;
        BudgetLabel.Foreground = System.Windows.Media.Brushes.White;

        var innerWidth = Math.Max(10, ActualWidth > 0 ? ActualWidth - 18 : Width - 18);

        switch (_viewModel.IconStyle)
        {
            case MenuBarIconStyle.Bar:
                ProgressTrack.Visibility = Visibility.Visible;
                ProgressFill.Visibility = Visibility.Visible;
                ProgressTrack.VerticalAlignment = VerticalAlignment.Stretch;
                ProgressFill.VerticalAlignment = VerticalAlignment.Stretch;
                ProgressTrack.Height = double.NaN;
                ProgressFill.Height = double.NaN;
                ProgressFill.Background = accentBrush;
                ProgressFill.Width = innerWidth * progress;
                break;

            case MenuBarIconStyle.Line:
                ProgressTrack.Visibility = Visibility.Visible;
                ProgressFill.Visibility = Visibility.Visible;
                var align = _viewModel.LinePosition == MenuBarLinePosition.Above
                    ? VerticalAlignment.Top
                    : VerticalAlignment.Bottom;
                ProgressTrack.VerticalAlignment = align;
                ProgressFill.VerticalAlignment = align;
                ProgressTrack.Height = 3;
                ProgressFill.Height = 3;
                ProgressFill.Background = accentBrush;
                ProgressFill.Width = innerWidth * progress;
                break;

            case MenuBarIconStyle.Ring:
            case MenuBarIconStyle.Dot:
                StatusDot.Visibility = Visibility.Visible;
                StatusDot.Fill = accentBrush;
                break;

            case MenuBarIconStyle.ColoredText:
                BudgetLabel.Foreground = accentBrush;
                break;

            case MenuBarIconStyle.TextOnly:
            default:
                break;
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _openPopover();
            return;
        }

        DragMove();
        WindowBoundsPersistence.SaveFloatingWidgetPosition(this, _settings);
    }

    private void OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu();
        var openItem = new System.Windows.Controls.MenuItem { Header = "Open Overview" };
        openItem.Click += (_, _) => _openPopover();
        var hideItem = new System.Windows.Controls.MenuItem { Header = "Hide Floating Widget" };
        hideItem.Click += (_, _) => _viewModel.FloatingWidgetEnabled = false;
        menu.Items.Add(openItem);
        menu.Items.Add(hideItem);
        menu.IsOpen = true;
    }

    private static MediaColor ParseColor(string hex)
    {
        try
        {
            return (MediaColor)MediaColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return MediaColor.FromRgb(107, 114, 128);
        }
    }
}
