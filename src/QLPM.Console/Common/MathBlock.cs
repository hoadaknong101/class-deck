using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using WpfMath.Controls;

namespace QLPM.Console.Common;

/// <summary>Chữ có công thức ($…$) trong khuôn dữ liệu: gắn vào TextBlock thay cho Text để vẽ công thức, không hiện mã LaTeX.</summary>
public static class MathBlock
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached("Text", typeof(string), typeof(MathBlock), new PropertyMetadata(null, Changed));

    /// <summary>Chữ đậm đứng trước nội dung ("Câu 01."), không bắt buộc.</summary>
    public static readonly DependencyProperty LeadProperty =
        DependencyProperty.RegisterAttached("Lead", typeof(string), typeof(MathBlock), new PropertyMetadata(null, Changed));

    public static string? GetLead(TextBlock block) => (string?)block.GetValue(LeadProperty);
    public static void SetLead(TextBlock block, string? text) => block.SetValue(LeadProperty, text);

    public static string? GetText(TextBlock block) => (string?)block.GetValue(TextProperty);
    public static void SetText(TextBlock block, string? text) => block.SetValue(TextProperty, text);

    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        string text = GetText(block) ?? "";
        ShowWhole(block, QLPM.Core.Classroom.ExamMath.HasMath(text));
        if (GetLead(block) is not { Length: > 0 } lead) { QLPM.Maths.MathText.Fill(block, text); Shrink(block); return; }
        block.Inlines.Clear();
        block.Inlines.Add(new Run(lead + " ") { FontWeight = FontWeights.SemiBold });
        QLPM.Maths.MathText.AddInlines(block.Inlines, text, block.FontSize, null);
        Shrink(block);
    }

    /// <summary>Chiều cao tối đa của câu có công thức, khoảng tám dòng chữ.</summary>
    private const double MathMaxHeight = 200;

    private sealed record Look(TextTrimming Trimming, TextWrapping Wrapping, double MaxHeight, bool Clip);

    /// <summary>Kiểu chữ ghi trong XAML, để trả lại khi ô được dùng cho câu không có công thức.</summary>
    private static readonly DependencyProperty PlainLookProperty =
        DependencyProperty.RegisterAttached("PlainLook", typeof(Look), typeof(MathBlock), new PropertyMetadata(null));

    /// <summary>
    /// Rút gọn bằng "…" chỉ bỏ được chữ: WPF vẫn vẽ các công thức phía sau, dồn lên nhau và đè sang dòng dưới.
    /// Câu có công thức vì vậy xuống dòng và hiện đủ, không rút gọn.
    /// </summary>
    private static void ShowWhole(TextBlock block, bool math)
    {
        var plain = (Look?)block.GetValue(PlainLookProperty);
        if (math)
        {
            if (plain is not null) return;
            block.SetValue(PlainLookProperty, new Look(block.TextTrimming, block.TextWrapping, block.MaxHeight, block.ClipToBounds));
            block.TextTrimming = TextTrimming.None;
            block.TextWrapping = TextWrapping.Wrap;
            if (block.MaxHeight < MathMaxHeight) block.MaxHeight = MathMaxHeight;
            block.ClipToBounds = true;
        }
        else if (plain is not null)
        {
            block.TextTrimming = plain.Trimming;
            block.TextWrapping = plain.Wrapping;
            block.MaxHeight = plain.MaxHeight;
            block.ClipToBounds = plain.Clip;
            block.ClearValue(PlainLookProperty);
        }
    }

    /// <summary>Thu nhỏ quá mức này thì chữ khó đọc: rê chuột vào công thức để xem cỡ đầy đủ.</summary>
    private const double ReadableScale = 0.75;

    /// <summary>
    /// Công thức không xuống dòng được: rộng hơn ô chữ thì phần bên phải mất mà không có dấu hiệu gì, người xem tưởng đề chỉ có vậy.
    /// Thu nhỏ công thức cho vừa bề rộng ô.
    /// </summary>
    private static void Shrink(TextBlock block)
    {
        block.SizeChanged -= FitWidth;
        // chốt danh sách trước: thay Child làm Inlines đổi, duyệt thẳng thì WPF ném "Collection was modified"
        var boxes = block.Inlines.OfType<InlineUIContainer>().Where(b => b.Child is FormulaControl).ToList();
        if (boxes.Count == 0) return;
        foreach (var box in boxes)
        {
            var formula = (FormulaControl)box.Child;
            box.Child = null;
            var view = new Viewbox { Child = formula, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            view.SizeChanged += (_, _) => ShowFullOnHover(view, formula);
            box.Child = view;
        }
        block.SizeChanged += FitWidth;
        if (block.ActualWidth > 0) SetWidth(block, block.ActualWidth);
    }

    private static void ShowFullOnHover(Viewbox view, FormulaControl formula)
    {
        double full = formula.ActualWidth + formula.Margin.Left + formula.Margin.Right;
        if (view.ActualWidth >= full * ReadableScale) view.ClearValue(FrameworkElement.ToolTipProperty);
        else if (view.ToolTip is null)
            view.ToolTip = new ToolTip { Content = QLPM.Maths.MathText.Formula(formula.Formula, 16), MaxWidth = double.PositiveInfinity };
    }

    private static void FitWidth(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) SetWidth((TextBlock)sender, e.NewSize.Width);
    }

    private static void SetWidth(TextBlock block, double width)
    {
        foreach (var view in block.Inlines.OfType<InlineUIContainer>().Select(b => b.Child).OfType<Viewbox>().ToList())
            view.MaxWidth = Math.Max(40, width - 2);
    }
}
