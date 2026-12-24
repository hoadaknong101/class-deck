using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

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
        if (GetLead(block) is not { Length: > 0 } lead) { QLPM.Maths.MathText.Fill(block, text); Shrink(block); return; }
        block.Inlines.Clear();
        block.Inlines.Add(new Run(lead + " ") { FontWeight = FontWeights.SemiBold });
        QLPM.Maths.MathText.AddInlines(block.Inlines, text, block.FontSize, null);
        Shrink(block);
    }

    /// <summary>
    /// Công thức không xuống dòng được: rộng hơn ô chữ thì phần bên phải mất mà không có dấu hiệu gì, người xem tưởng đề chỉ có vậy.
    /// Thu nhỏ công thức cho vừa bề rộng ô.
    /// </summary>
    private static void Shrink(TextBlock block)
    {
        block.SizeChanged -= FitWidth;
        bool any = false;
        foreach (var box in block.Inlines.OfType<InlineUIContainer>())
        {
            if (box.Child is not FrameworkElement formula) continue;
            box.Child = null;
            box.Child = new Viewbox { Child = formula, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            any = true;
        }
        if (!any) return;
        block.SizeChanged += FitWidth;
        if (block.ActualWidth > 0) SetWidth(block, block.ActualWidth);
    }

    private static void FitWidth(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) SetWidth((TextBlock)sender, e.NewSize.Width);
    }

    private static void SetWidth(TextBlock block, double width)
    {
        foreach (var box in block.Inlines.OfType<InlineUIContainer>())
            if (box.Child is Viewbox view) view.MaxWidth = Math.Max(40, width - 2);
    }
}
