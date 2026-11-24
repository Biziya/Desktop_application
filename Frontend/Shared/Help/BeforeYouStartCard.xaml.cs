using System.Windows.Controls;
using System.Windows.Threading;

namespace Frontend.Shared.Help;

/// <summary>The "Reminder" card; puts the keyboard focus on Got it when it appears (Enter closes it).</summary>
public partial class BeforeYouStartCard : UserControl
{
    public BeforeYouStartCard()
    {
        InitializeComponent();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(() => GotIt.Focus(), DispatcherPriority.Input);
            }
        };
    }
}
