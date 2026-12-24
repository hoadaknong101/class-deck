using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QLPM.Core.Classroom;
using WBrush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using WColor = System.Windows.Media.Color;
using WHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace QLPM.Agent;

/// <summary>
/// Điểm và bài chữa GV gửi về (Công bố điểm / Mở bài chữa, hoặc ngay sau khi nộp nếu GV đặt vậy). Chế độ quyết định HS thấy gì:
/// chỉ điểm; câu đúng/sai; thêm đáp án; thêm lời giải.
/// </summary>
internal sealed class QuizReviewWindow : Wpf.Ui.Controls.FluentWindow
{
    private static readonly WBrush Green = Frozen(0x16, 0xA3, 0x4A), Red = Frozen(0xDC, 0x26, 0x26), Amber = Frozen(0xD9, 0x77, 0x06);

    public string QuizId { get; }

    public QuizReviewWindow(QuizReviewMessage review)
    {
        QuizId = review.QuizId;
        bool scoreOnly = review.Mode == ReviewModes.Score || review.Items.Count == 0;
        Title = (scoreOnly ? "Điểm bài thi: " : "Bài chữa: ") + review.Title;
        Width = scoreOnly ? 520 : 900;
        Height = scoreOnly ? 340 : 760;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        FontSize = 15;

        var root = new DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = Title, ShowMaximize = !scoreOnly, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        var head = new StackPanel { Margin = new Thickness(24, 4, 24, 12) };
        head.Children.Add(new TextBlock { Text = review.Title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (review.Score is { } s)
        {
            double ten = review.MaxScore is > 0 ? ExamPaper.ToScale10(s, review.MaxScore.Value) : s;
            head.Children.Add(new TextBlock
            {
                Text = $"Điểm: {s:0.##}" + (review.MaxScore is { } m ? $" / {m:0.##}" : "") + (review.MaxScore is { } mm && mm != 10 ? $"  (thang 10: {ten:0.##})" : ""),
                FontSize = 28, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 0), Foreground = ten >= 5 ? Green : Red,
            });
            head.Children.Add(new TextBlock { Text = "Xếp loại: " + ScoreGrades.Of(ten), FontSize = 15, Margin = new Thickness(0, 4, 0, 0) });
        }
        if (!scoreOnly)
            head.Children.Add(new TextBlock
            {
                Text = $"Đúng hoàn toàn {review.Items.Count(i => i.Correct == true)}/{review.Items.Count} câu." +
                       (review.Mode == ReviewModes.Marks ? " Giáo viên chỉ cho xem câu đúng / sai, không hiện đáp án." : ""),
                Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
            });
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var close = new Wpf.Ui.Controls.Button { Content = "Đóng", Style = (Style)FindResource("PrimaryButton"), MinWidth = 120, HorizontalAlignment = WHorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        var foot = new Border { Padding = new Thickness(24, 12, 24, 14), Child = close };
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);

        if (!scoreOnly)
        {
            var list = new StackPanel { Margin = new Thickness(24, 0, 24, 8) };
            string? part = null;
            foreach (var item in review.Items)
            {
                if (item.Part is { Length: > 0 } p && p != part)
                    list.Children.Add(new TextBlock { Text = p, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 6), TextWrapping = TextWrapping.Wrap });
                part = item.Part;
                list.Children.Add(Card(item));
            }
            root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
        else root.Children.Add(new Border());
        Content = root;
    }

    private static Border Card(QuizReviewItem item)
    {
        var brush = item.Correct == true ? Green : item.Got > 0 ? Amber : Red;
        var box = new StackPanel();
        box.Children.Add(new TextBlock
        {
            Text = $"Câu {item.Number}  ·  {(item.Correct == true ? "✔ Đúng" : item.Got > 0 ? "◐ Đúng một phần" : "✘ Chưa đúng")}  ·  {item.Got:0.##}/{item.Points:0.##} điểm",
            Foreground = brush, FontWeight = FontWeights.SemiBold, FontSize = 13,
        });
        var stem = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
        QLPM.Maths.MathText.Fill(stem, item.Text);
        box.Children.Add(stem);
        if (QuizWindow.QuizImage(item.Image) is { } image) box.Children.Add(image);
        // chữ đầu dòng giống lúc làm bài: ý đúng/sai a) b), dòng nối cột và phân loại 1. 2., mục sắp xếp chỉ gạch đầu dòng
        Func<int, string> label = item.Kind switch
        {
            QuizKinds.TrueFalse => i => $"{(char)('a' + i)}) ",
            QuizKinds.Match or QuizKinds.Group => i => $"{i + 1}. ",
            QuizKinds.Order => _ => "- ",
            _ => i => $"{(char)('A' + i)}. ",
        };
        for (int i = 0; i < item.Choices.Count; i++)
        {
            var c = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 2) };
            QLPM.Maths.MathText.Fill(c, label(i) + item.Choices[i]);
            box.Children.Add(c);
        }
        box.Children.Add(Line("Em trả lời: ", Block(item.Given.Length > 0 ? item.Given : "(bỏ trống)"), brush));
        if (item.Answer is { Length: > 0 } a) box.Children.Add(Line("Đáp án đúng: ", Block(a), Green));
        if (item.Explanation is { Length: > 0 } e)
        {
            var ex = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Foreground = Brushes.DimGray };
            QLPM.Maths.MathText.Fill(ex, "Lời giải: " + e);
            box.Children.Add(ex);
        }
        return new Border
        {
            Child = box, Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 10), CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(4, 1, 1, 1), BorderBrush = brush, Background = Brushes.White,
        };
    }

    /// <summary>Câu trả lời nhiều dòng thì bắt đầu ở dòng dưới nhãn.</summary>
    private static string Block(string s) => s.Contains('\n') ? "\n" + s : s;

    private static TextBlock Line(string label, string value, WBrush color)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        t.Inlines.Add(new System.Windows.Documents.Run(label) { FontWeight = FontWeights.SemiBold });
        var text = new System.Windows.Documents.Span { Foreground = color };
        QLPM.Maths.MathText.AddInlines(text.Inlines, value, 15, color);
        t.Inlines.Add(text);
        return t;
    }

    private static WBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(WColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
