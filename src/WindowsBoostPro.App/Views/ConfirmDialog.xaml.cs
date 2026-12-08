using System.Windows;
using System.Windows.Input;

namespace WindowsBoostPro.App.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string okText, string? cancelText, bool danger)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        OkButton.Content = okText;
        if (cancelText is null) CancelButton.Visibility = Visibility.Collapsed;
        else CancelButton.Content = cancelText;
        if (danger)
        {
            IconText.Text = "";
            IconText.SetResourceReference(ForegroundProperty, "WarningBrush");
            IconBg.SetResourceReference(BackgroundProperty, "WarningSoftBrush");
        }
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
