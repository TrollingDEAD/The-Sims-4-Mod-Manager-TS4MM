using Sims4ModManager.App.ViewModels;
using Wpf.Ui.Controls;

namespace Sims4ModManager.App;

public partial class SortWindow : FluentWindow
{
    public SortWindow(SortViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += sorted =>
        {
            if (viewModel.IsBusy)
                return; // never close while the sort is still moving files
            try
            {
                DialogResult = sorted;
            }
            catch (InvalidOperationException)
            {
                // Window already closed or not shown as a dialog.
            }
            Close();
        };
        Closing += (_, e) =>
        {
            if (viewModel.IsBusy)
                e.Cancel = true;
        };
    }
}
