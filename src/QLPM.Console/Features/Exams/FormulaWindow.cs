using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using QLPM.Maths;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Chèn công thức: gõ LaTeX hoặc bấm mẫu (phân số, căn, mũ, tích phân, vectơ, ký hiệu…), xem trước ngay, chèn vào nội dung câu dưới dạng
/// $…$ (trong dòng) hoặc $$…$$ (dòng riêng). Mẫu nào bộ vẽ không hiểu thì không hiện.
/// </summary>
public sealed class FormulaWindow : Wpf.Ui.Controls.FluentWindow
{
    private static readonly (string Group, (string Label, string Latex)[] Items)[] Templates =
    [
        ("Cơ bản", [("Phân số", @"\frac{a}{b}"), ("Căn bậc hai", @"\sqrt{x}"), ("Căn bậc n", @"\sqrt[n]{x}"), ("Lũy thừa", @"x^{2}"),
                    ("Chỉ số dưới", @"x_{1}"), ("Giá trị tuyệt đối", @"\left| x \right|"), ("Ngoặc lớn", @"\left( \frac{a}{b} \right)"), ("Nhân", @"a \cdot b"), ("Nhân ×", @"a \times b"), ("Chia", @"a \div b")]),
        ("Phương trình", [("Nghiệm bậc hai", @"x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}"), ("Hệ phương trình", @"\left\{ \begin{matrix} x + y = 3 \\ x - y = 1 \end{matrix} \right."),
                    ("Ma trận", @"\begin{pmatrix} a & b \\ c & d \end{pmatrix}"), ("Logarit", @"\log_{a} b"), ("ln", @"\ln x"), ("Lượng giác", @"\sin^2 x + \cos^2 x = 1")]),
        ("Giải tích", [("Giới hạn", @"\lim_{x \to 0} \frac{\sin x}{x}"), ("Tích phân", @"\int_{a}^{b} f(x)\,dx"), ("Tổng", @"\sum_{i=1}^{n} i"), ("Tích", @"\prod_{i=1}^{n} a_i"),
                    ("Đạo hàm", @"f'(x)"), ("Vô cực", @"\infty")]),
        ("Hình học", [("Vectơ", @"\vec{AB}"), ("Vectơ (dài)", @"\overrightarrow{AB}"), ("Đoạn thẳng", @"\overline{AB}"), ("Góc", @"\widehat{ABC}"), ("Góc ∠", @"\angle ABC"),
                    ("Tam giác", @"\triangle ABC"), ("Vuông góc", @"AB \perp CD"), ("Song song", @"AB \parallel CD"), ("Độ", @"90^{\circ}"), ("Pi", @"\pi")]),
        ("Quan hệ, tập hợp", [("≤", @"\le"), ("≥", @"\ge"), ("≠", @"\ne"), ("≈", @"\approx"), ("±", @"\pm"), ("∈", @"\in"), ("∉", @"\notin"), ("⊂", @"\subset"),
                    ("∪", @"\cup"), ("∩", @"\cap"), ("∅", @"\emptyset"), ("⇒", @"\Rightarrow"), ("⇔", @"\Leftrightarrow"), ("ℝ", @"\mathbb{R}"), ("ℕ", @"\mathbb{N}")]),
        ("Chữ Hy Lạp", [("α", @"\alpha"), ("β", @"\beta"), ("γ", @"\gamma"), ("δ", @"\delta"), ("Δ", @"\Delta"), ("λ", @"\lambda"), ("μ", @"\mu"), ("ω", @"\omega"),
                    ("Ω", @"\Omega"), ("φ", @"\varphi"), ("θ", @"\theta"), ("σ", @"\sigma")]),
        ("Hóa học, vật lý", [("H₂O", @"H_{2}O"), ("Mũi tên phản ứng", @"\rightarrow"), ("Thuận nghịch", @"\rightleftharpoons"), ("Ion", @"SO_{4}^{2-}"), ("Đơn vị", @"\mathrm{m/s^2}")]),
    ];

    private readonly TextBox _latex = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), FontSize = 15, MinHeight = 90, MaxLength = 1000,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly CheckBox _display = new() { Content = "Công thức dòng riêng, căn giữa ($$…$$)", MinWidth = 0 };
    private readonly Border _preview = new() { MinHeight = 110, Padding = new Thickness(16), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
    private readonly TextBlock _error = new() { Style = (Style)System.Windows.Application.Current.FindResource("ErrorText"), Margin = new Thickness(0, 6, 0, 0) };
    private readonly Wpf.Ui.Controls.Button _insert;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    /// <summary>Công thức để chèn, đã có dấu $ / $$ (null nếu Hủy).</summary>
    public string? Result { get; private set; }

    /// <param name="initial">Công thức đang chọn để sửa (có hoặc không có dấu $).</param>
    public FormulaWindow(string? initial = null)
    {
        System.Windows.Automation.AutomationProperties.SetName(_latex, "Công thức LaTeX");
        Title = "Chèn công thức";
        Width = 980;
        Height = 760;
        MinWidth = 760;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 15;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;

        var bar = new Wpf.Ui.Controls.TitleBar { Title = Title };
        DockPanel.SetDock(bar, Dock.Top);

        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 14) };
        DockPanel.SetDock(footer, Dock.Bottom);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        _insert = new Wpf.Ui.Controls.Button
        {
            Content = "Chèn vào câu hỏi", Style = (Style)System.Windows.Application.Current.FindResource("PrimaryButton"), Margin = new Thickness(0, 0, 8, 0), IsDefault = false,
            Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Checkmark24),
        };
        _insert.Click += (_, _) => Insert();
        var cancel = new Button { Content = "Hủy", IsCancel = true };
        cancel.SetResourceReference(StyleProperty, "DialogButton");
        buttons.Children.Add(_insert);
        buttons.Children.Add(cancel);
        footer.Children.Add(buttons);
        var hint = new TextBlock
        {
            Text = "Gõ theo cú pháp LaTeX. Trong nội dung câu, công thức nằm giữa hai dấu $ (vd. $x^2+1$); dấu $ thường thì gõ \\$.",
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        };
        hint.SetResourceReference(StyleProperty, "HintText");
        footer.Children.Add(hint);

        // mẫu
        var templates = new StackPanel();
        foreach (var (group, items) in Templates)
        {
            var usable = items.Where(i => MathText.Error(i.Latex) is null).ToList();
            if (usable.Count == 0) continue;
            var title = new TextBlock { Text = group, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, templates.Children.Count == 0 ? 0 : 12, 0, 6) };
            templates.Children.Add(title);
            var wrap = new WrapPanel();
            foreach (var (label, latex) in usable)
            {
                var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                if (MathText.Formula(latex, 15) is { } shown) { shown.HorizontalAlignment = HorizontalAlignment.Center; content.Children.Add(shown); }
                if (label.Length > 2) content.Children.Add(new TextBlock { Text = label, FontSize = 11, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
                var button = new Button { Content = content, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 6, 10, 6), MinWidth = 54, ToolTip = latex };
                button.Click += (_, _) => InsertTemplate(latex);
                wrap.Children.Add(button);
            }
            templates.Children.Add(wrap);
        }
        var templateScroll = new ScrollViewer { Content = templates, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 10, 0) };

        // soạn + xem trước
        var editor = new DockPanel();
        var label1 = new TextBlock { Text = "Công thức (LaTeX)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(label1, Dock.Top);
        DockPanel.SetDock(_latex, Dock.Top);
        DockPanel.SetDock(_display, Dock.Top);
        _display.Margin = new Thickness(0, 8, 0, 0);
        var label2 = new TextBlock { Text = "Xem trước", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6) };
        DockPanel.SetDock(label2, Dock.Top);
        DockPanel.SetDock(_preview, Dock.Top);
        DockPanel.SetDock(_error, Dock.Top);
        _preview.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        _preview.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        editor.Children.Add(label1);
        editor.Children.Add(_latex);
        editor.Children.Add(_display);
        editor.Children.Add(label2);
        editor.Children.Add(_preview);
        editor.Children.Add(_error);
        editor.Children.Add(new Border());

        var body = new Grid { Margin = new Thickness(20, 4, 20, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(templateScroll);
        Grid.SetColumn(editor, 2);
        body.Children.Add(editor);

        var root = new DockPanel();
        root.Children.Add(bar);
        root.Children.Add(footer);
        root.Children.Add(body);
        Content = root;

        if (initial is { Length: > 0 })
        {
            string s = initial.Trim();
            if (s.StartsWith("$$") && s.EndsWith("$$") && s.Length > 4) { s = s[2..^2]; _display.IsChecked = true; }
            else if (s.StartsWith('$') && s.EndsWith('$') && s.Length > 2) s = s[1..^1];
            _latex.Text = s;
        }
        _latex.TextChanged += (_, _) => { _timer.Stop(); _timer.Start(); };
        _timer.Tick += (_, _) => { _timer.Stop(); UpdatePreview(); };
        Loaded += (_, _) => { _latex.Focus(); _latex.CaretIndex = _latex.Text.Length; UpdatePreview(); };
        Closed += (_, _) => _timer.Stop();
    }

    private void InsertTemplate(string latex)
    {
        int at = _latex.SelectionStart;
        string before = _latex.Text[..at], after = _latex.Text[(at + _latex.SelectionLength)..];
        string pad = before.Length > 0 && !char.IsWhiteSpace(before[^1]) && latex.StartsWith('\\') ? " " : "";
        _latex.Text = before + pad + latex + after;
        _latex.CaretIndex = before.Length + pad.Length + latex.Length;
        _latex.Focus();
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        string latex = _latex.Text.Trim();
        _error.Text = "";
        if (latex.Length == 0)
        {
            _preview.Child = new TextBlock { Text = "Gõ công thức hoặc bấm một mẫu bên trái.", Opacity = 0.6 };
            _insert.IsEnabled = false;
            return;
        }
        string? error = MathText.Error(latex);
        var shown = error is null ? MathText.Formula(latex, 22) : null;
        _insert.IsEnabled = shown is not null;
        if (shown is null)
        {
            _preview.Child = new TextBlock { Text = latex, FontFamily = new FontFamily("Consolas"), Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
            _error.Text = "Chưa vẽ được: " + error;
            return;
        }
        shown.HorizontalAlignment = HorizontalAlignment.Center;
        shown.VerticalAlignment = VerticalAlignment.Center;
        _preview.Child = new ScrollViewer { Content = shown, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private void Insert()
    {
        string latex = _latex.Text.Trim().ReplaceLineEndings(" ");
        if (latex.Length == 0 || MathText.Error(latex) is not null) return;
        Result = _display.IsChecked == true ? "$$" + latex + "$$" : "$" + latex + "$";
        DialogResult = true;
    }
}
