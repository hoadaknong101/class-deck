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

    [Fact]
    public void Formulas_Do_Not_Overlap_In_A_Trimmed_List_Cell() => OnSta(() =>
    {
        // như danh sách câu ở Trình soạn đề: một dòng, rút gọn bằng "…"
        var block = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var host = new Border { Child = block };
        MathBlock.SetText(block, @"Cho $x > 3$ và $\frac{1}{2}$ cùng với $y < 5$ rồi $z^2 = 4$ và $\sqrt{2}$ thì $a + b$ bằng bao nhiêu?");
        Layout(host, 160);
        var areas = Formulas(block).Select(f => f.TransformToAncestor(block).TransformBounds(new Rect(f.RenderSize))).ToList();
        Assert.Equal(6, areas.Count);
        foreach (var area in areas)
            Assert.True(area.Bottom <= block.ActualHeight + 1, $"công thức ở {area} tràn khỏi ô cao {block.ActualHeight}");
        for (int i = 0; i < areas.Count; i++)
            for (int j = i + 1; j < areas.Count; j++)
            {
                var common = Rect.Intersect(areas[i], areas[j]);
                Assert.True(common.IsEmpty || common.Width < 1 || common.Height < 1, $"công thức {i} đè công thức {j}: {common}");
            }

        // ô được dùng lại cho câu chỉ có chữ: trở về một dòng, rút gọn
        MathBlock.SetText(block, "Câu chỉ có chữ");
        Assert.Equal(TextTrimming.CharacterEllipsis, block.TextTrimming);
        Assert.Equal(TextWrapping.NoWrap, block.TextWrapping);
        Assert.False(block.ClipToBounds);
    });
}
