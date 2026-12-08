using System.Windows.Controls;

namespace WindowsBoostPro.App.Views;

public partial class CleanupView : UserControl
{
    public CleanupView() => InitializeComponent();

    private void ShowCategory_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ViewModels.CleanupViewModel vm && sender is System.Windows.FrameworkElement { Tag: ViewModels.CleanupCategoryVm cat }) vm.FilterCategory = cat;
    }
}
