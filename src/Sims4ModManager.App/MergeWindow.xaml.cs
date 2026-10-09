using Sims4ModManager.App.ViewModels;
using Wpf.Ui.Controls;

namespace Sims4ModManager.App;

public partial class MergeWindow : FluentWindow
{
    public MergeWindow(MergeViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += merged =>
        {
            if (viewModel.IsBusy)
                return; // never close while the merge is still writing files
            try
            {
                DialogResult = merged;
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
