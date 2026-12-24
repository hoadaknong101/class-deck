using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Xunit.Sdk;

namespace QLPM.Tests;

/// <summary>
/// Soi mã nguồn giao diện theo specs/002-giao-dien, đọc file như văn bản nên chạy được cả trên Linux.
/// Code cũ còn nợ nhiều: số nợ từng file ghi ở UiStyleDebt.txt và chỉ được giảm. Màn hình mới không có trong bảng, tức nợ bằng 0.
/// </summary>
public class UiStyleTests
{
    private static readonly string Root = FindRoot();
    private static readonly string DebtFile = Path.Combine(Root, "tests", "QLPM.Tests", "UiStyleDebt.txt");

    // mau-sac.md mục 6: nơi khai báo màu, hộp thoại chung, vùng xem trước trang in
    private static readonly HashSet<string> ColorHomes =
    [
        "src/QLPM.Console/App.xaml", "src/QLPM.Console/Common/TableTheme.cs", "src/QLPM.Console/Common/AccentTheme.cs",
        "src/QLPM.Agent/Ui/Theme.xaml", "src/Shared/FluentMessageBox.cs", "src/QLPM.Console/Features/Exams/ExamPreviewWindow.cs",
    ];

    // mau-sac.md mục 5: màu icon theo chức năng
    private static readonly HashSet<string> IconColors = new(StringComparer.OrdinalIgnoreCase)
    {
        "0EA5E9", "2563EB", "7C3AED", "4F46E5", "0891B2", "0284C7", "0D9488", "9333EA",
        "16A34A", "DC2626", "D97706", "EA580C", "DB2777", "E11D48", "CA8A04", "64748B",
    };

    private const string Glyphs = "📂|📥|📤|📁|📝|📎|📽|🔒|🔗|🛡|🏠|🖱|👁|🌐|⏹|▶|✕|✖|✋|⭐|➕|❌|✅|🗑";

    [Fact]
    public void New_Ui_Code_Follows_Style_Rules()
    {
        var actual = Count();
        var debt = ReadDebt();
        var report = new StringBuilder();
        foreach (var key in actual.Keys.Union(debt.Keys).Order(StringComparer.Ordinal))
        {
            int now = actual.GetValueOrDefault(key), allowed = debt.GetValueOrDefault(key);
            if (now > allowed) report.AppendLine($"{key}: có {now} chỗ, chỉ được {allowed}. Sửa theo specs/002-giao-dien.");
            else if (now < allowed) report.AppendLine($"{key}: còn {now} chỗ, bảng nợ ghi {allowed}. Hạ số trong UiStyleDebt.txt.");
        }
        if (report.Length > 0) throw new XunitException("Lệch quy tắc giao diện:\n" + report);
    }

    [Theory]
    [InlineData("FR-010", "a.xaml", """<TextBlock Foreground="#FF0000"/>""")]
    [InlineData("FR-010", "a.xaml", """<ui:SymbolIcon Symbol="Add24" Foreground="#123456"/>""")]
    [InlineData("FR-010", "a.cs", "x.Foreground = Brushes.Firebrick;")]
    [InlineData("FR-010", "a.cs", "x.Foreground = new SolidColorBrush(Color.FromRgb(1, 2, 3));")]
    [InlineData("FR-011", "a.cs", """x.Foreground = (Brush)FindResource("TextFillColorPrimaryBrush");""")]
    [InlineData("FR-011", "a.xaml", """<TextBlock Foreground="{StaticResource TagWarnTextBrush}"/>""")]
    [InlineData("FR-044", "a.cs", """MessageBox.Show("x");""")]
    [InlineData("FR-045", "a.cs", """FluentMessageBox.Show(this, "Xóa?", "QLPM", MessageBoxButton.YesNo);""")]
    [InlineData("FR-048", "a.xaml", """<Button Content="📂 Mở"/>""")]
    [InlineData("FR-063", "a.xaml", """<ui:TextBox x:Name="NameBox"/>""")]
    [InlineData("FR-034", "a.xaml", """<ui:FluentWindow Width="520" SizeToContent="Height" ResizeMode="NoResize">""")]
    [InlineData("FR-034", "a.cs", "SizeToContent = SizeToContent.Height;")]
    public void Rule_Catches_Violation(string rule, string file, string line) => Assert.Equal(1, Check(file, line, []).GetValueOrDefault(rule));

    [Theory]
    [InlineData("a.xaml", """<ui:SymbolIcon Symbol="Add24" Filled="True" Foreground="#16A34A"/>""")]
    [InlineData("a.xaml", """<Border Style="{StaticResource ToolIconTile}" Background="#3816A34A">""")]
    [InlineData("a.xaml", """<!-- Foreground="#FF0000" -->""")]
    [InlineData("a.xaml", """<ComboBox x:Name="ClassBox" AutomationProperties.Name="Lớp"/>""")]
    [InlineData("a.xaml", """<TextBlock Text="✔ đã nộp" Foreground="{DynamicResource TagWarnTextBrush}"/>""")]
    [InlineData("a.cs", """FluentMessageBox.Show(this, "x"); x.Background = Brushes.Transparent; // Brushes.Red""")]
    [InlineData("a.xaml", """<ui:FluentWindow Width="520" SizeToContent="Height" MinHeight="0">""")]
    [InlineData("a.cs", "MinHeight = 0; SizeToContent = System.Windows.SizeToContent.Height;")]
    public void Rule_Allows_Correct_Code(string file, string line) => Assert.Empty(Check(file, line, []));

    [Fact]
    public void Palette_Matches_App_Xaml()
    {
        var app = Regex.Matches(Read("src/QLPM.Console/App.xaml"), """<SolidColorBrush x:Key="((?:Table|Tag)\w+)" Color="([^"]+)"/>""")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value == "White" ? "FFFFFF" : m.Groups[2].Value.TrimStart('#').ToUpperInvariant());
        var palette = Palette();
        Assert.NotEmpty(palette);
        Assert.Equal(palette.ToDictionary(p => p.Key, p => p.Value.Light).OrderBy(p => p.Key), app.OrderBy(p => p.Key));
    }

    /// <summary>FR-013: chữ trong nhãn đạt 4,5:1 trên nền nhãn; chữ dùng thẳng trong bảng đạt trên mọi trạng thái dòng.</summary>
    [Fact]
    public void Tag_And_Table_Text_Is_Readable()
    {
        var p = Palette();
        foreach (var key in p.Keys.Where(k => k.StartsWith("Tag") && k.EndsWith("TextBrush")))
        {
            string back = key.Replace("TextBrush", "Brush");
            AssertContrast(key, back);
        }
        foreach (var text in new[] { "TableTextBrush", "TagWarnTextBrush", "TagErrorTextBrush", "TagSubjectTextBrush" })
            foreach (var row in new[] { "TableRowBrush", "TableAltRowBrush", "TableHoverBrush", "TableSelectedBrush" })
                AssertContrast(text, row);
        AssertContrast("TableHeaderTextBrush", "TableHeaderBrush");

        void AssertContrast(string text, string back)
        {
            Assert.True(Contrast(p[text].Light, p[back].Light) >= 4.5, $"{text} trên {back}, giao diện sáng: {Contrast(p[text].Light, p[back].Light):0.0}");
            Assert.True(Contrast(p[text].Dark, p[back].Dark) >= 4.5, $"{text} trên {back}, giao diện tối: {Contrast(p[text].Dark, p[back].Dark):0.0}");
        }
    }

    // ───────────── Đếm ─────────────

    private static SortedDictionary<string, int> Count()
    {
        var shared = Keys("src/QLPM.Console/App.xaml");
        var agentShared = Keys("src/QLPM.Agent/Ui/Theme.xaml");
        var result = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in new[] { "src/QLPM.Console", "src/QLPM.Agent/Ui", "src/Shared" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(Root, d), "*", SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
            .Where(f => (f.EndsWith(".xaml") || f.EndsWith(".cs")) && !f.Contains("/obj/") && !f.Contains("/bin/")))
        {
            bool home = file is "src/QLPM.Console/App.xaml" or "src/QLPM.Agent/Ui/Theme.xaml";
            foreach (var (rule, n) in Check(file, Read(file), home ? [] : file.StartsWith("src/QLPM.Agent") ? agentShared : shared))
                result[$"{rule} {file}"] = n;
        }
        return result;
    }

    private static HashSet<string> Keys(string file) => Regex.Matches(Read(file), "x:Key=\"(\\w+)\"").Select(m => m.Groups[1].Value).ToHashSet();

    private static Dictionary<string, int> Check(string file, string text, HashSet<string> sharedKeys)
    {
        bool xaml = file.EndsWith(".xaml"), home = file is "src/QLPM.Console/App.xaml" or "src/QLPM.Agent/Ui/Theme.xaml";
        text = xaml ? Regex.Replace(text, "<!--.*?-->", "", RegexOptions.Singleline) : Regex.Replace(text, @"(?<!:)//.*", "");
        var found = new Dictionary<string, int>();
        void Add(string rule, int n) { if (n > 0) found[rule] = found.GetValueOrDefault(rule) + n; }

        if (!ColorHomes.Contains(file))
        {
            if (xaml)
                foreach (Match tag in Regex.Matches(text, "<[^>]+>"))
                {
                    bool icon = tag.Value.StartsWith("<ui:SymbolIcon"), tile = tag.Value.Contains("IconTile}");
                    Add("FR-010", Regex.Matches(tag.Value, "\"#([0-9A-Fa-f]{6,8})\"").Count(m =>
                        !(icon && IconColors.Contains(m.Groups[1].Value)) &&
                        !(tile && m.Groups[1].Value.StartsWith("38") && m.Groups[1].Length == 8 && IconColors.Contains(m.Groups[1].Value[2..]))));
                }
            else
                Add("FR-010", Regex.Count(text, "\"#[0-9A-Fa-f]{6,8}\"|Color\\.FromA?Rgb\\(|(?<!\\w)Brushes\\.(?!Transparent\\b)[A-Z]"));
        }
        Add("FR-011", xaml ? Regex.Count(text, @"\{StaticResource \w*Brush\}") : Regex.Count(text, "(?<!Try)FindResource\\([^)]*Brush\""));
        if (xaml) Add("FR-002", Regex.Matches(text, "x:Key=\"(\\w+)\"").Count(m => sharedKeys.Contains(m.Groups[1].Value)));
        else Add("FR-044", Regex.Count(text, @"(?<!Fluent)\bMessageBox\.Show\("));
        // hộp hỏi: nút mang tên việc sẽ làm, không dùng cặp Có / Không
        if (!xaml && file != "src/Shared/FluentMessageBox.cs") Add("FR-045", Regex.Count(text, @"MessageBoxButton\.(?:YesNo|OKCancel)"));
        // cửa sổ cao theo nội dung: WPF-UI đặt sẵn MinHeight 320, không gỡ thì thừa một khúc trống dưới hàng nút
        Add("FR-034", xaml
            ? Regex.Matches(text, "<[^>]+SizeToContent=\"(?:Height|WidthAndHeight)\"[^>]*>").Count(m => !m.Value.Contains("MinHeight=\"0\""))
            : Math.Max(0, Regex.Count(text, @"\bSizeToContent\s*=(?!=)") - Regex.Count(text, @"\bMinHeight\s*=\s*0\b")));
        // ô nhập, bảng: trình đọc màn hình cần tên
        if (xaml && !home) Add("FR-063", Regex.Matches(text, @"<(?:ui:)?(?:TextBox|PasswordBox|ComboBox|DataGrid|DatePicker|ListBox)\s[^>]*>").Count(m => !m.Value.Contains("AutomationProperties.Name")));
        Add("FR-048", Regex.Count(text, $"(?:Content|Text|Header)\\s*=\\s*\\$?\"[^\"]*(?:{Glyphs})"));
        return found;
    }

    private static Dictionary<string, int> ReadDebt() => File.ReadAllLines(DebtFile)
        .Where(l => l.Length > 0 && l[0] != '#')
        .Select(l => l.Split(' ', 2))
        .ToDictionary(p => p[1].Trim(), p => int.Parse(p[0], CultureInfo.InvariantCulture));

    // ───────────── Màu ─────────────

    private static Dictionary<string, (string Light, string Dark)> Palette() =>
        Regex.Matches(Read("src/QLPM.Console/Common/TableTheme.cs"), """\("(\w+)",\s*0xFF([0-9A-F]{6}), 0xFF([0-9A-F]{6})\)""")
            .ToDictionary(m => m.Groups[1].Value, m => (m.Groups[2].Value, m.Groups[3].Value));

    /// <summary>Độ tương phản theo WCAG 2.1.</summary>
    private static double Contrast(string a, string b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int i)
        {
            double c = Convert.ToInt32(hex.Substring(i, 2), 16) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(Root, file));

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "QLPM.sln"))) return d.FullName;
        throw new DirectoryNotFoundException("Không tìm thấy thư mục gốc chứa QLPM.sln.");
    }
}
