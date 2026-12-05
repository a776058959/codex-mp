using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace CodexLauncher;

public partial class ImportModelsDialog : Window
{
    public sealed class Row : INotifyPropertyChanged
    {
        bool _selected;
        public bool Selected
        {
            get => _selected;
            set { if (_selected != value) { _selected = value; OnChanged(); } }
        }
        public string Slug { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string Info { get; init; } = "";
        public ModelDiscovery.Fetched Source { get; init; } = new();

        public event PropertyChangedEventHandler? PropertyChanged;
        void OnChanged([CallerMemberName] string? n = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    readonly ProviderStore.Provider _provider;
    readonly HashSet<string> _existingSlugs;
    readonly ObservableCollection<Row> _rows = new();

    /// <summary>用户确认导入的条目</summary>
    public List<ModelDiscovery.Fetched> Imported { get; } = new();

    public ImportModelsDialog(ProviderStore.Provider provider, IEnumerable<string> existingSlugs)
    {
        InitializeComponent();
        _provider = provider;
        _existingSlugs = new HashSet<string>(existingSlugs, StringComparer.OrdinalIgnoreCase);
        ModelList.ItemsSource = _rows;
        TitleText.Text = $"从「{(_provider.Name.Length > 0 ? _provider.Name : _provider.Id)}」获取模型";
        HintText.Text = $"端点：{(_provider.CatalogUrl.Length > 0 ? _provider.CatalogUrl : _provider.BaseUrl.TrimEnd('/') + "/models")}";
        _ = LoadAsync();
    }

    async Task LoadAsync()
    {
        StatusText.Text = "正在请求…";
        ImportBtn.IsEnabled = false;
        _rows.Clear();

        var r = await ModelDiscovery.FetchAsync(_provider).ConfigureAwait(true);
        if (!r.Ok)
        {
            StatusText.Text = r.Message;
            return;
        }

        var added = 0;
        foreach (var m in r.Models)
        {
            // 已在本地的 slug（带前缀）直接标出来，避免重复导入
            var full = _provider.Id + "/" + m.Slug;
            var exists = _existingSlugs.Contains(full);
            var info = m.ContextWindow > 0
                ? (m.ContextWindow >= 1024 * 1024 ? $"{m.ContextWindow / 1024.0 / 1024.0:0.#}M" : $"{m.ContextWindow / 1024}K")
                : "";
            if (exists) info = string.IsNullOrEmpty(info) ? "已存在" : info + " · 已存在";

            _rows.Add(new Row
            {
                Selected = !exists,
                Slug = m.Slug,
                DisplayName = m.DisplayName.Length > 0 ? m.DisplayName : m.Slug,
                Info = info,
                Source = m,
            });
            added++;
        }

        StatusText.Text = $"{r.Message}（共 {added} 个，已存在的默认不勾选）";
        ImportBtn.IsEnabled = _rows.Count > 0;
    }

    async void OnRefresh(object sender, RoutedEventArgs e) => await LoadAsync();

    void OnSelectAll(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.Selected = true;
    }

    void OnSelectNone(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.Selected = false;
    }

    void OnImport(object sender, RoutedEventArgs e)
    {
        Imported.Clear();
        foreach (var r in _rows.Where(r => r.Selected))
        {
            var m = r.Source;
            // 导入时统一加 provider 前缀，避免和别家的同名模型混在一起。
            // display_name 也带上供应商，否则两家都有 gpt-6.2-sol 时列表里是两个一模一样的名字，
            // 选的时候根本分不出是哪个。
            var bare = m.DisplayName.Length > 0 ? m.DisplayName : m.Slug;
            Imported.Add(new ModelDiscovery.Fetched
            {
                Slug = _provider.Id + "/" + m.Slug,
                DisplayName = $"{bare} · {_provider.Id}",
                ContextWindow = m.ContextWindow,
                MaxContextWindow = m.MaxContextWindow,
                FullNode = m.FullNode,
            });
        }
        if (Imported.Count == 0)
        {
            StatusText.Text = "没有选中任何模型。";
            return;
        }
        DialogResult = true;
    }

    void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
