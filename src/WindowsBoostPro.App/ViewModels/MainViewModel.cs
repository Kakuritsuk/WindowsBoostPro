using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.App.ViewModels;

public sealed class NavItem
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Glyph { get; init; } = "";
    public PageViewModel Page { get; init; } = null!;
}

public sealed class MainViewModel : ObservableObject
{
    private NavItem _selected;
    private PageViewModel _current;

    public static MainViewModel Instance { get; private set; } = null!;

    public ObservableCollection<NavItem> NavItems { get; }
    public ObservableCollection<ToastItem> Toasts => Notify.Items;
    public bool IsAdmin => AdminHelper.IsAdmin;
    public string AdminText => IsAdmin ? "Administrador" : "Modo padrão";
    public string WindowsText => AppServices.WindowsVersion.FriendlyName;
    public string VersionText => $"v{Core.Services.SettingsService.CurrentVersion.ToString(3)}";
    public MonitorHub Hub => AppServices.Hub;

    public ICommand RestartAsAdminCommand { get; }
    public ICommand DismissToastCommand { get; }

    public MainViewModel()
    {
        Instance = this;
        NavItems = new ObservableCollection<NavItem>
        {
            new() { Key = "Dashboard", Title = "Dashboard", Glyph = "", Page = new DashboardViewModel() },
            new() { Key = "Quick", Title = "Otimização rápida", Glyph = "", Page = new QuickOptimizeViewModel() },
            new() { Key = "Internet", Title = "Internet Boost", Glyph = "", Page = new InternetViewModel() },
            new() { Key = "System", Title = "System Boost", Glyph = "", Page = new SystemBoostViewModel() },
            new() { Key = "Ram", Title = "RAM Boost", Glyph = "", Page = new RamViewModel() },
            new() { Key = "Gamer", Title = "Gamer Boost", Glyph = "", Page = new GamerViewModel() },
            new() { Key = "Startup", Title = "Inicialização", Glyph = "", Page = new StartupViewModel() },
            new() { Key = "Cleanup", Title = "Limpeza inteligente", Glyph = "", Page = new CleanupViewModel() },
            new() { Key = "Privacy", Title = "Privacidade", Glyph = "", Page = new PrivacyViewModel() },
            new() { Key = "Advanced", Title = "Ferramentas avançadas", Glyph = "", Page = new AdvancedViewModel() },
            new() { Key = "Reports", Title = "Relatórios", Glyph = "", Page = new ReportsViewModel() },
            new() { Key = "Settings", Title = "Configurações", Glyph = "", Page = new SettingsViewModel() },
        };
        _selected = NavItems[0];
        _current = _selected.Page;

        RestartAsAdminCommand = new RelayCommand(() =>
        {
            if (Dialogs.Confirm("Reiniciar como administrador",
                    "Algumas funções (DNS, serviços, SFC/DISM, pontos de restauração, banda por processo, FPS) precisam de privilégios de administrador.\n\nO Windows pedirá sua confirmação (UAC). Deseja reiniciar o Windows Boost Pro como administrador?",
                    "Reiniciar como admin"))
            {
                if (AdminHelper.RestartAsAdmin("--allow-multiple")) Application.Current.Shutdown();
                else Notify.Warning("Elevação cancelada", "O aplicativo continua no modo padrão.");
            }
        }, () => !IsAdmin);
        DismissToastCommand = new RelayCommand(o => { if (o is ToastItem t) Notify.Items.Remove(t); });
    }

    public NavItem Selected
    {
        get => _selected;
        set
        {
            if (value is null || !Set(ref _selected, value)) return;
            CurrentPage = value.Page;
        }
    }

    public PageViewModel CurrentPage
    {
        get => _current;
        private set
        {
            Set(ref _current, value);
            value.OnNavigatedTo();
        }
    }

    public void Start() => _current.OnNavigatedTo();

    public void Navigate(string key)
    {
        var item = NavItems.FirstOrDefault(n => n.Key == key);
        if (item is not null) Selected = item;
    }

    public T Page<T>() where T : PageViewModel => NavItems.Select(n => n.Page).OfType<T>().First();
}
