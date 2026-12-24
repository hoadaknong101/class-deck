using System.Windows;
using System.Windows.Controls;

namespace QLPM.Console.Common;

/// <summary>Chữ có công thức ($…$) trong khuôn dữ liệu: gắn vào TextBlock thay cho Text để vẽ công thức, không hiện mã LaTeX.</summary>
public static class MathBlock
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached("Text", typeof(string), typeof(MathBlock), new PropertyMetadata(null, Changed));

    public static string? GetText(TextBlock block) => (string?)block.GetValue(TextProperty);
    public static void SetText(TextBlock block, string? text) => block.SetValue(TextProperty, text);

    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock block) QLPM.Maths.MathText.Fill(block, e.NewValue as string ?? "");
    }
}
