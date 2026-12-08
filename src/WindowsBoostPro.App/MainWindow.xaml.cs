using System.Windows;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.App.ViewModels;

namespace WindowsBoostPro.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var vm = new MainViewModel();
        DataContext = vm;
        StateChanged += (_, _) =>
        {
            MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
            // Evita que a janela maximizada ultrapasse a tela (bordas do WindowChrome)
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        };
        Loaded += async (_, _) =>
        {
            AppServices.Hub.Start();
            vm.Start();
            var args = Environment.GetCommandLineArgs();
            var i = Array.IndexOf(args, "--capture");
            if (i >= 0 && i + 1 < args.Length) await CaptureAllAsync(vm, args[i + 1]);
        };
    }

    /// <summary>Modo de QA: percorre todas as páginas e salva uma captura PNG de cada uma (uso: --capture &lt;pasta&gt;).</summary>
    private async Task CaptureAllAsync(MainViewModel vm, string folder)
    {
        Directory.CreateDirectory(folder);
        await Task.Delay(4000);
        foreach (var item in vm.NavItems)
        {
            vm.Selected = item;
            await Task.Delay(item.Key is "Cleanup" or "Quick" or "Privacy" ? 9000 : 5000);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(ActualWidth * dpi.DpiScaleX), (int)(ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(this);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(folder, $"{vm.NavItems.IndexOf(item):00}_{item.Key}.png"));
            enc.Save(fs);
        }
        Close();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
