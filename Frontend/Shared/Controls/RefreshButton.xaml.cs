using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Frontend.Shared.Controls;

/// <summary>The one Refresh button of the app (Core Information and Data Viewer).</summary>
public partial class RefreshButton : UserControl
{
    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(RefreshButton));

    public static readonly DependencyProperty IsSpinningProperty =
        DependencyProperty.Register(nameof(IsSpinning), typeof(bool), typeof(RefreshButton));

    public RefreshButton() => InitializeComponent();

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public bool IsSpinning
    {
        get => (bool)GetValue(IsSpinningProperty);
        set => SetValue(IsSpinningProperty, value);
    }
}
