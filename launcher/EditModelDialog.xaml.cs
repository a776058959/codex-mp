using System.Windows;

namespace CodexLauncher;

public partial class EditModelDialog : Window
{
    readonly ModelCatalog.Model _model;

    public string NewName { get; private set; } = "";
    public string NewDesc { get; private set; } = "";
    public long NewCtx { get; private set; }
    public long NewMaxCtx { get; private set; }
    public bool WantsDelete { get; private set; }

    public EditModelDialog(ModelCatalog.Model model)
    {
        InitializeComponent();
        _model = model;

        HeaderText.Text = model.DisplayName.Length > 0 ? model.DisplayName : model.Slug;
        SlugText.Text = model.Slug;
        NameBox.Text = model.DisplayName;
        DescBox.Text = model.Node["description"]?.GetValue<string>() ?? "";
        CtxBox.Text = model.ContextWindow > 0 ? model.ContextWindow.ToString() : "";
        MaxCtxBox.Text = model.MaxContextWindow > 0 ? model.MaxContextWindow.ToString() : "";
    }

    void OnOk(object sender, RoutedEventArgs e)
    {
        var ctx = Parse(CtxBox.Text);
        var maxCtx = Parse(MaxCtxBox.Text);

        if (ctx < 0 || maxCtx < 0)
        {
            Warn("context_window 与 max_context_window 必须是正整数。");
            return;
        }
        if (ctx > 0 && maxCtx > 0 && ctx > maxCtx)
        {
            Warn("context_window 不能大于 max_context_window。");
            return;
        }

        NewName = NameBox.Text.Trim();
        if (NewName.Length == 0) NewName = _model.Slug;
        NewDesc = DescBox.Text.Trim();
        NewCtx = ctx;
        NewMaxCtx = maxCtx;
        DialogResult = true;
    }

    void OnDelete(object sender, RoutedEventArgs e)
    {
        var r = MessageBox.Show(this,
            $"删除模型 {_model.Slug}？清单文件会先备份。",
            "确认删除", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (r != MessageBoxResult.OK) return;
        WantsDelete = true;
        DialogResult = true;
    }

    void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    static long Parse(string s) => long.TryParse(s.Trim(), out var v) && v > 0 ? v : 0;

    void Warn(string msg)
    {
        WarnText.Text = msg;
        WarnText.Visibility = Visibility.Visible;
    }
}
