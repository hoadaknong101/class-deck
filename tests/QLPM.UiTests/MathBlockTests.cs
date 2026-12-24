using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using QLPM.Console.Common;

namespace QLPM.UiTests;

/// <summary>Chữ có công thức trong bảng và danh sách: dựng TextBlock thật rồi xếp bố cục ở vài bề rộng.</summary>
public class MathBlockTests
{
    private const string Wide = @"$\frac{a+b+c}{x+y+z} + \frac{a+b+c}{x+y+z} + \frac{a+b+c}{x+y+z} + \frac{a+b+c}{x+y+z} + \frac{a+b+c}{x+y+z}$";

    /// <summary>WPF chỉ dựng được phần tử trên luồng STA.</summary>
    private static void OnSta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static List<Viewbox> Formulas(TextBlock block) =>
        block.Inlines.OfType<InlineUIContainer>().Select(b => b.Child).OfType<Viewbox>().ToList();

    private static void Layout(FrameworkElement host, double width)
    {
        host.Width = width;
        host.Measure(new Size(width, 600));
        host.Arrange(new Rect(0, 0, width, 600));
        host.UpdateLayout();
    }

    [Theory]
    [InlineData("$x^2 - 5x + 6 = 0$", 1)]
    [InlineData("Giải $x^2 = 4$ rồi so với $\\frac{1}{2}$ và $\\sqrt{2}$", 3)]
    [InlineData("Không có công thức", 0)]
    public void Every_Formula_Is_Drawn(string text, int count) => OnSta(() =>
    {
        var block = new TextBlock();
        MathBlock.SetLead(block, "Câu 01.");
        MathBlock.SetText(block, text);
        Assert.Equal(count, Formulas(block).Count);
        // bảng dùng lại ô cho dòng khác: đổi nội dung nhiều lần vẫn đúng
        MathBlock.SetText(block, "Chỉ có chữ");
        Assert.Empty(Formulas(block));
        MathBlock.SetText(block, text);
        Assert.Equal(count, Formulas(block).Count);
    });

    [Fact]
    public void Wide_Formula_Shrinks_And_Grows_Back() => OnSta(() =>
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        MathBlock.SetText(block, Wide);
        var host = new Border { Child = block };

        Layout(host, 2000);
        var formula = Assert.Single(Formulas(block));
        double full = formula.ActualWidth;
        Assert.True(full > 200, $"công thức thử phải rộng, đang là {full}");
        Assert.Null(formula.ToolTip);

        Layout(host, 150);
        Assert.InRange(formula.ActualWidth, 100, 150);
        Assert.NotNull(formula.ToolTip); // quá nhỏ để đọc: rê chuột thấy cỡ đầy đủ

        Layout(host, 2000);
        Assert.Equal(full, formula.ActualWidth, 1.0);
        Assert.Null(formula.ToolTip);
    });
}
