using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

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
        if (GetLead(block) is not { Length: > 0 } lead) { QLPM.Maths.MathText.Fill(block, text); return; }
        block.Inlines.Clear();
        block.Inlines.Add(new Run(lead + " ") { FontWeight = FontWeights.SemiBold });
        QLPM.Maths.MathText.AddInlines(block.Inlines, text, block.FontSize, null);
    }
}
