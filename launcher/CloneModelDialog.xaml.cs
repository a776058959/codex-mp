using System.Windows;
using System.Windows.Controls;

namespace CodexLauncher;

public partial class CloneModelDialog : Window
{
    readonly ModelCatalog.Model _template;
    public string ResultSlug { get; private set; } = "";
    public string ResultDisplayName { get; private set; } = "";

    public CloneModelDialog(ModelCatalog.Model template, IReadOnlyList<string> knownProviders)
    {
        InitializeComponent();
        _template = template;

        TemplateHint.Text = $"以 {template.Slug} 为底稿，完整的 {template.Node.Count} 个字段会原样继承，只改下面几项。";

        foreach (var p in knownProviders) ProviderBox.Items.Add(p);
        if (ProviderBox.Items.Count > 0) ProviderBox.SelectedIndex = 0;

        // 模型名默认取模板的裸名加 -copy，避免和原条目撞 slug
        ModelBox.Text = template.BareModel + "-copy";
        NameBox.Text = (template.DisplayName.Length > 0 ? template.DisplayName : template.BareModel) + " 副本";

        ProviderBox.SelectionChanged += (_, _) => UpdatePreview();
        ProviderBox.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdatePreview()));
        ModelBox.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();
    }

    string CurrentSlug()
    {
        var prefix = (ProviderBox.SelectedItem as string ?? ProviderBox.Text ?? "").Trim();
        var name = ModelBox.Text.Trim();
        if (prefix.Length == 0) return name;
        return $"{prefix}/{name}";
    }

    void UpdatePreview()
    {
        var slug = CurrentSlug();
        PreviewSlug.Text = slug.Length == 0 ? "" : $"将写入 slug：{slug}";

        var problems = new List<string>();
        if (slug.Length == 0) problems.Add("slug 不能为空");
        var prefix = (ProviderBox.SelectedItem as string ?? ProviderBox.Text ?? "").Trim();
        if (prefix.Length == 0) problems.Add("缺少提供商前缀，内核会把同名模型和别家混在一起");
        if (ModelBox.Text.Contains('/')) problems.Add("模型名里不要再带 /");

        if (problems.Count > 0)
        {
            WarnText.Text = string.Join("；", problems);
            WarnText.Visibility = Visibility.Visible;
            OkBtn.IsEnabled = false;
        }
        else
        {
            WarnText.Visibility = Visibility.Collapsed;
            OkBtn.IsEnabled = true;
        }
    }

    /// <summary>把提供商下拉预选到指定 id（新增模型时默认落到当前 provider）</summary>
    public void PresetProvider(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId)) return;
        if (!ProviderBox.Items.Contains(providerId)) ProviderBox.Items.Add(providerId);
        ProviderBox.SelectedItem = providerId;
        UpdatePreview();
    }

    void OnOk(object sender, RoutedEventArgs e)
    {
        ResultSlug = CurrentSlug();
        ResultDisplayName = NameBox.Text.Trim();
        if (ResultDisplayName.Length == 0) ResultDisplayName = ModelBox.Text.Trim();
        DialogResult = true;
    }

    void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
