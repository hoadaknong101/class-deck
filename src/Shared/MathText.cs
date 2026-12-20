using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using QLPM.Core.Classroom;
using WpfMath.Controls;
using WpfMath.Parsers;

namespace QLPM.Maths;

/// <summary>
/// Vẽ nội dung có công thức $…$ / $$…$$ (dùng chung cho Console và máy học sinh). Công thức vẽ bằng WpfMath (giấy phép MIT):
/// chỉ dựng hình, không chạy lệnh nào. Công thức lỗi hiện nguyên văn màu đỏ để GV thấy mà sửa.
/// </summary>
public static class MathText
{
    private static readonly Brush ErrorBrush = Frozen(Color.FromRgb(0xDC, 0x26, 0x26));
    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Lỗi cú pháp của một công thức (null nếu vẽ được).</summary>
    public static string? Error(string latex)
    {
        if (ExamMath.Check("$" + latex + "$") is { } bad) return bad;
        try { WpfTeXFormulaParser.Instance.Parse(latex); return null; }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Lỗi đầu tiên trong một đoạn văn bản có công thức.</summary>
    public static string? TextError(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('$')) return null;
        if (ExamMath.Check(text) is { } bad) return bad;
        foreach (var s in ExamMath.Split(text).Where(s => s.IsMath))
            if (Error(s.Text) is { } e) return $"công thức \"{Short(s.Text)}\" lỗi: {e}";
        return null;
    }

    private static string Short(string s) => s.Length > 40 ? s[..40] + "…" : s;

    /// <summary>Một công thức thành phần tử WPF; null nếu lỗi.</summary>
    public static FrameworkElement? Formula(string latex, double fontSize, Brush? foreground = null)
    {
        if (Error(latex) is not null) return null;
        var control = new FormulaControl { Formula = latex, Scale = fontSize * 1.15, Focusable = false, IsTabStop = false, SnapsToDevicePixels = true };
        if (foreground is not null) control.Foreground = foreground;
        return control;
    }

    /// <summary>Đổ nội dung (chữ + công thức) vào một TextBlock. Không có công thức thì chỉ đặt Text.</summary>
    public static void Fill(TextBlock block, string text)
    {
        if (!ExamMath.HasMath(text)) { block.Text = text; return; }
        block.Inlines.Clear();
        AddInlines(block.Inlines, text, block.FontSize, null);
    }

    /// <summary>Thêm chữ và công thức vào một dãy Inline (TextBlock hoặc đoạn FlowDocument).</summary>
    public static void AddInlines(InlineCollection inlines, string text, double fontSize, Brush? foreground)
    {
        bool first = true;
        foreach (var s in ExamMath.Split(text))
        {
            if (!s.IsMath)
            {
                var run = new Run(s.Text);
                if (foreground is not null) run.Foreground = foreground;
                inlines.Add(run);
                first = false;
                continue;
            }
            var element = Formula(s.Text, fontSize, foreground);
            if (element is null)
            {
                inlines.Add(new Run(s.IsDisplay ? "$$" + s.Text + "$$" : "$" + s.Text + "$") { Foreground = ErrorBrush });
                continue;
            }
            if (s.IsDisplay)
            {
                if (!first) inlines.Add(new LineBreak());
                element.Margin = new Thickness(24, 4, 0, 4);
                inlines.Add(new InlineUIContainer(element) { BaselineAlignment = BaselineAlignment.Center });
                inlines.Add(new LineBreak());
            }
            else
            {
                element.Margin = new Thickness(1, 0, 1, 0);
                inlines.Add(new InlineUIContainer(element) { BaselineAlignment = BaselineAlignment.Center });
            }
            first = false;
        }
    }

    /// <summary>Ảnh PNG của một công thức (xuất Word). null nếu lỗi.</summary>
    public static byte[]? Png(string latex, double fontSize = 20)
    {
        if (Error(latex) is not null) return null;
        try
        {
            var formula = WpfTeXFormulaParser.Instance.Parse(latex);
            return WpfMath.Extensions.RenderToPng(formula, fontSize * 2, 0, 0, "Times New Roman");
        }
        catch (Exception) { return null; }
    }
}
