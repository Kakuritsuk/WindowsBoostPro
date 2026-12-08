using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class CleanupCategoryVm : INotifyPropertyChanged
{
    private readonly CleanupViewModel _owner;
    private bool? _selected;
    public CleanupCategory Category { get; init; }
    public string Name => CleanupService.CategoryName(Category);
    public string Description => CleanupService.CategoryDescription(Category);
    public List<CleanupItem> Items { get; } = new();
    public long Size => Items.Sum(i => i.Size);
    public long SelectedSize => Items.Where(i => i.IsSelected).Sum(i => i.Size);
    public string SizeText => Fmt.Bytes(Size);
    public string CountText => $"{Items.Count} itens • {Fmt.Bytes(SelectedSize)} selecionados";
    public bool RequiresExplicitChoice => !CleanupService.IsSafeByDefault(Category);

    public CleanupCategoryVm(CleanupViewModel owner) => _owner = owner;

    /// <summary>Marcação da categoria inteira (null = parcial).</summary>
    public bool? IsSelected
    {
        get => _selected;
        set
        {
            var v = value ?? false;
            _owner.SetBulk(true);
            try { foreach (var i in Items) i.IsSelected = v; }
            finally { _owner.SetBulk(false); }
            Refresh();
            _owner.RaiseTotals();
        }
    }

    public void Refresh()
    {
        var sel = Items.Count(i => i.IsSelected);
        _selected = sel == 0 ? false : sel == Items.Count ? true : null;
        OnChanged(nameof(IsSelected));
        OnChanged(nameof(CountText));
        OnChanged(nameof(SelectedSize));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public sealed class CleanupViewModel : PageViewModel
{
    public override string Title => "Limpeza inteligente";
    public override string Subtitle => "Veja exatamente o que será removido — nome, local, tamanho, categoria e motivo — e escolha item por item";

    private bool _scanning, _cleaning, _scanned;
    private string _progressText = "";
    private double _progress;
    private string _search = "";
    private CleanupCategoryVm? _filterCategory;
    private CancellationTokenSource? _cts;

    public ObservableCollection<CleanupCategoryVm> Categories { get; } = new();
    public ObservableCollection<CleanupItem> Items { get; } = new();
    public ICollectionView ItemsView { get; }
    public bool IsScanning { get => _scanning; private set => Set(ref _scanning, value); }
    public bool IsCleaning { get => _cleaning; private set => Set(ref _cleaning, value); }
    public bool HasScanned { get => _scanned; private set => Set(ref _scanned, value); }
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public string Search { get => _search; set { Set(ref _search, value); ItemsView.Refresh(); } }
    public CleanupCategoryVm? FilterCategory { get => _filterCategory; set { Set(ref _filterCategory, value); ItemsView.Refresh(); } }
    public string TotalText => Fmt.Bytes(Items.Sum(i => i.Size));
    public string SelectedText => Fmt.Bytes(Items.Where(i => i.IsSelected).Sum(i => i.Size));
    public int SelectedCount => Items.Count(i => i.IsSelected);

    public AsyncRelayCommand ScanCommand { get; }
    public AsyncRelayCommand CleanCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand OpenLocationCommand { get; }
    public ICommand WindowsCleanupCommand { get; }

    public CleanupViewModel()
    {
        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.Filter = o => o is CleanupItem i && (FilterCategory is null || i.Category == FilterCategory.Category) &&
                                (string.IsNullOrWhiteSpace(Search) || i.Path.Contains(Search, StringComparison.OrdinalIgnoreCase));
        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsCleaning);
        CleanCommand = new AsyncRelayCommand(CleanAsync, () => SelectedCount > 0 && !IsScanning);
        CancelCommand = new RelayCommand(() => _cts?.Cancel());
        ClearFilterCommand = new RelayCommand(() => FilterCategory = null);
        OpenLocationCommand = new RelayCommand(p => { if (p is CleanupItem i) StartupService.OpenFileLocation(i.Path); });
        WindowsCleanupCommand = new RelayCommand(() =>
        {
            if (!Dialogs.Confirm("Abrir a Limpeza de Disco do Windows?",
                    "A ferramenta oficial do Windows remove itens que só ela pode limpar com segurança: instalações anteriores do Windows (Windows.old), limpeza de atualizações do Windows e arquivos de log de atualização.\n\nClique em 'Limpar arquivos do sistema' na janela que abrir.", "Abrir")) return;
            try { Process.Start(new ProcessStartInfo("cleanmgr.exe", "/d C:") { UseShellExecute = true }); } catch (Exception ex) { Notify.Error("Falha", ex.Message); }
        });
    }

    protected override Task LoadAsync() => ScanAsync();

    private async Task ScanAsync()
    {
        IsScanning = true;
        _cts = new CancellationTokenSource();
        try
        {
            Items.Clear();
            Categories.Clear();
            var progress = new Progress<string>(s => ProgressText = s);
            var items = await AppServices.Cleanup.ScanAsync(null, progress, _cts.Token);
            foreach (var g in items.GroupBy(i => i.Category).OrderByDescending(g => g.Sum(i => i.Size)))
            {
                var cat = new CleanupCategoryVm(this) { Category = g.Key };
                cat.Items.AddRange(g.OrderByDescending(i => i.Size));
                foreach (var i in cat.Items)
                {
                    i.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CleanupItem.IsSelected)) OnItemSelectionChanged(cat); };
                    Items.Add(i);
                }
                cat.Refresh();
                Categories.Add(cat);
            }
            HasScanned = true;
            ProgressText = $"Análise concluída: {items.Count} itens, {Fmt.Bytes(items.Sum(i => i.Size))}.";
            RaiseTotals();
        }
        finally
        {
            IsScanning = false;
            _cts = null;
        }
    }

    private bool _bulk;
    internal void SetBulk(bool bulk) => _bulk = bulk;
    private void OnItemSelectionChanged(CleanupCategoryVm cat)
    {
        if (_bulk) return;
        cat.Refresh();
        RaiseTotals();
    }

    public void RaiseTotals()
    {
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(SelectedCount));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task CleanAsync()
    {
        var selected = Items.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) return;
        var byCat = selected.GroupBy(i => i.CategoryName).Select(g => $"• {g.Key}: {g.Count()} itens ({Fmt.Bytes(g.Sum(i => i.Size))})");
        var warn = selected.Any(i => i.Category == CleanupCategory.BrowserCache) ? "\n\nFeche os navegadores antes: arquivos em uso serão ignorados. Cookies, senhas e histórico NÃO são removidos." : "";
        if (selected.Any(i => i.IsRecycleBin)) warn += "\n\nA Lixeira será esvaziada definitivamente.";
        if (!Dialogs.Confirm("Excluir os itens selecionados?",
                $"{string.Join("\n", byCat)}\n\nTotal: {Fmt.Bytes(selected.Sum(i => i.Size))}.\nA exclusão é permanente (os arquivos não vão para a Lixeira). Arquivos em uso são ignorados com segurança.{warn}",
                "Excluir permanentemente", danger: true)) return;

        IsCleaning = true;
        _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<(int done, int total, string current)>(p => { Progress = 100.0 * p.done / Math.Max(1, p.total); ProgressText = $"Removendo {p.done}/{p.total}: {p.current}"; });
            var result = await AppServices.Cleanup.CleanAsync(selected, progress, _cts.Token);
            var msg = $"{result.Deleted} itens removidos • {Fmt.Bytes(result.BytesFreed)} liberados{(result.Skipped > 0 ? $" • {result.Skipped} em uso ignorados" : "")}";
            AppServices.History.AddOperation("Limpeza inteligente", msg, result.BytesFreed);
            Notify.Success("Limpeza concluída", msg);
            ProgressText = msg;
            Progress = 100;
        }
        finally
        {
            IsCleaning = false;
            _cts = null;
        }
        await ScanAsync();
    }
}
