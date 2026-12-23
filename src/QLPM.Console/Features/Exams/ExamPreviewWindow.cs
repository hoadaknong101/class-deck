using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Exams;

/// <summary>Xem trước đề như bản in: phần, câu, phương án, ảnh; bật "Hiện đáp án" để tô đáp án và lời giải. In được.</summary>
public sealed class ExamPreviewWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly ExamPaper _paper;
    private readonly FlowDocumentScrollViewer _viewer = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly CheckBox _showKey = new() { Content = "Hiện đáp án và lời giải", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0 };

    public ExamPreviewWindow(ExamPaper paper, Action<ExamPaper>? exportWord)
    {
        _paper = paper;
        Title = "Xem trước – " + paper.Title;
        Width = 900;
        Height = 820;
        MinWidth = 600;
        MinHeight = 400;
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
        if (exportWord is not null)
        {
            var word = new Wpf.Ui.Controls.Button { Content = "Xuất Word…", Style = (Style)System.Windows.Application.Current.FindResource("PrimaryButton"), Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.DocumentText24), Margin = new Thickness(0, 0, 8, 0) };
            word.Click += (_, _) => exportWord(_paper);
            buttons.Children.Add(word);
        }
        var print = new Wpf.Ui.Controls.Button { Content = "In…", Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Print24), Margin = new Thickness(0, 0, 8, 0) };
        print.Click += (_, _) => Print();
        buttons.Children.Add(print);
        var close = new Button { Content = "Đóng", IsCancel = true };
        close.SetResourceReference(StyleProperty, "DialogButton");
        buttons.Children.Add(close);
        footer.Children.Add(buttons);
        footer.Children.Add(_showKey);
        _showKey.Checked += (_, _) => Render();
        _showKey.Unchecked += (_, _) => Render();

        var root = new DockPanel();
        root.Children.Add(bar);
        root.Children.Add(footer);
        var sheet = new Border
        {
            Child = _viewer, Margin = new Thickness(20, 4, 20, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Background = Brushes.White,
        };
        sheet.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        root.Children.Add(sheet);
        Content = root;
        Render();
    }

    private static readonly Brush KeyBrush = new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D));
    private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));

    private FlowDocument Build(bool key)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Times New Roman"), FontSize = 17, PagePadding = new Thickness(48, 36, 48, 36), Foreground = Brushes.Black,
            Background = Brushes.White, ColumnWidth = double.PositiveInfinity,
        };
        doc.Blocks.Add(new Paragraph(new Bold(new Run(_paper.Title.ToUpperInvariant()))) { TextAlignment = TextAlignment.Center, FontSize = 20, Margin = new Thickness(0, 0, 0, 4) });
        string meta = $"Môn: {_paper.Subject}" + (_paper.Grade.Length > 0 ? $" – Lớp {_paper.Grade}" : "") + $" | Thời gian: {_paper.DurationMinutes} phút" +
                      $" | {_paper.Questions.Count} câu, {ExamText.FormatPoints(_paper.MaxScore)} điểm";
        doc.Blocks.Add(new Paragraph(new Italic(new Run(meta))) { TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 16) });

        string? part = null;
        int n = 0;
        foreach (var q in _paper.Questions)
        {
            n++;
            if (q.Part != part && q.Part is { Length: > 0 })
                doc.Blocks.Add(new Paragraph(new Bold(new Run(q.Part))) { Margin = new Thickness(0, 14, 0, 6) });
            part = q.Part;
            var head = new Paragraph { Margin = new Thickness(0, 8, 0, 2) };
            head.Inlines.Add(new Bold(new Run($"Câu {n}. ")));
            if (q.Kind == ExamQuestionKinds.Fill)
            {
                // chỗ trống: bản HS là "……(1)……", bản có đáp án hiện đáp án tô màu
                var segments = ExamText.BlankPattern().Split(q.Text);
                for (int s = 0; s < segments.Length; s++)
                {
                    if (s % 2 == 0) { QLPM.Maths.MathText.AddInlines(head.Inlines, segments[s], 17, Brushes.Black); continue; }
                    head.Inlines.Add(key ? new Bold(new Underline(new Run(" " + segments[s].Replace(";", " / ") + " "))) { Foreground = KeyBrush } : new Run($"……({s / 2 + 1})……"));
                }
            }
            else QLPM.Maths.MathText.AddInlines(head.Inlines, q.Text, 17, Brushes.Black);
            if (Math.Abs(q.Points - ExamQuestion.DefaultPoints(q.Kind)) > 0.0001) head.Inlines.Add(new Italic(new Run($" ({ExamText.FormatPoints(q.Points)} điểm)")));
            doc.Blocks.Add(head);
            if (q.Image is { } bytes && Decode(bytes) is { } image)
                doc.Blocks.Add(new BlockUIContainer(new Image { Source = image, MaxWidth = Math.Min(image.PixelWidth, 520), Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left }) { Margin = new Thickness(24, 4, 0, 4) });
            if (q.Kind is ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group) AddItems(doc, q, key);
            for (int i = 0; i < q.Choices.Count && q.Kind is not (ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group); i++)
            {
                bool right = key && q.Correct.Contains(i);
                string label = q.Kind == ExamQuestionKinds.TrueFalse ? $"{(char)('a' + i)}) " : $"{(char)('A' + i)}. ";
                var p = new Paragraph { Margin = new Thickness(24, 0, 0, 0) };
                if (right)
                {
                    var bold = new Bold { Foreground = KeyBrush };
                    QLPM.Maths.MathText.AddInlines(bold.Inlines, label + q.Choices[i], 17, KeyBrush);
                    p.Inlines.Add(bold);
                }
                else QLPM.Maths.MathText.AddInlines(p.Inlines, label + q.Choices[i], 17, Brushes.Black);
                if (key && q.Kind == ExamQuestionKinds.TrueFalse) p.Inlines.Add(new Bold(new Run(q.Correct.Contains(i) ? "   (Đúng)" : "   (Sai)")) { Foreground = right ? KeyBrush : MutedBrush });
                doc.Blocks.Add(p);
            }
            if (q.Kind == ExamQuestionKinds.ShortAnswer)
            {
                var p = new Paragraph { Margin = new Thickness(24, 0, 0, 0) };
                p.Inlines.Add(new Run("Trả lời: "));
                p.Inlines.Add(key ? new Bold(new Run(q.Answer?.Replace(";", " / ") ?? "")) { Foreground = KeyBrush } : new Run("……………………"));
                doc.Blocks.Add(p);
            }
            if (key && q.Explanation is { Length: > 0 } ex)
            {
                var italic = new Italic();
                QLPM.Maths.MathText.AddInlines(italic.Inlines, "Lời giải: " + ex, 17, MutedBrush);
                doc.Blocks.Add(new Paragraph(italic) { Margin = new Thickness(24, 2, 0, 0), Foreground = MutedBrush });
            }
        }
        return doc;
    }

    /// <summary>Sắp xếp (bản HS xáo trộn, bản đáp án đúng thứ tự), nối cột (hai cột), phân loại (các nhóm và các mục).</summary>
    private static void AddItems(FlowDocument doc, ExamQuestion q, bool key)
    {
        Paragraph Line(string text, Brush brush, bool bold = false)
        {
            var p = new Paragraph { Margin = new Thickness(24, 0, 0, 0) };
            Span target = bold ? new Bold { Foreground = brush } : new Span { Foreground = brush };
            QLPM.Maths.MathText.AddInlines(target.Inlines, text, 17, brush);
            p.Inlines.Add(target);
            return p;
        }
        string Opt(int j) => j >= 0 && j < q.Options.Count ? q.Options[j] : "?";
        switch (q.Kind)
        {
            case ExamQuestionKinds.Order:
                if (key) for (int i = 0; i < q.Choices.Count; i++) doc.Blocks.Add(Line($"{i + 1}. {q.Choices[i]}", KeyBrush, true));
                else
                {
                    var rng = new Random(q.Text.Length * 31 + q.Choices.Count);
                    var order = Enumerable.Range(0, q.Choices.Count).OrderBy(_ => rng.Next()).ToList();
                    for (int k = 0; k < order.Count; k++) doc.Blocks.Add(Line($"{(char)('a' + k)}) {q.Choices[order[k]]}", Brushes.Black));
                    doc.Blocks.Add(Line("Thứ tự đúng: ……………………", Brushes.Black));
                }
                break;
            case ExamQuestionKinds.Match:
            {
                var table = new Table { CellSpacing = 0, Margin = new Thickness(24, 4, 0, 4) };
                table.Columns.Add(new TableColumn());
                table.Columns.Add(new TableColumn());
                var group = new TableRowGroup();
                for (int i = 0; i < Math.Max(q.Choices.Count, q.Options.Count); i++)
                {
                    var row = new TableRow();
                    string left = i < q.Choices.Count ? $"{i + 1}. {q.Choices[i]}" + (key ? $"  → {(char)('a' + q.Correct.ElementAtOrDefault(i))}" : "") : "";
                    row.Cells.Add(new TableCell(Line(left, key && i < q.Choices.Count ? KeyBrush : Brushes.Black)) { Padding = new Thickness(0, 2, 12, 2) });
                    row.Cells.Add(new TableCell(Line(i < q.Options.Count ? $"{(char)('a' + i)}. {q.Options[i]}" : "", Brushes.Black)) { Padding = new Thickness(0, 2, 0, 2) });
                    group.Rows.Add(row);
                }
                table.RowGroups.Add(group);
                doc.Blocks.Add(table);
                break;
            }
            default:
                doc.Blocks.Add(Line("Các nhóm: " + string.Join(";  ", q.Options.Select((o, j) => $"({j + 1}) {o}")), Brushes.Black, true));
                for (int i = 0; i < q.Choices.Count; i++)
                    doc.Blocks.Add(Line($"{i + 1}. {q.Choices[i]}  → " + (key ? Opt(q.Correct.ElementAtOrDefault(i)) : "nhóm ……"), key ? KeyBrush : Brushes.Black));
                break;
        }
    }

    private void Render() => _viewer.Document = Build(_showKey.IsChecked == true);

    private static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException) { return null; }
    }

    private void Print()
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        var doc = Build(_showKey.IsChecked == true);
        doc.PageWidth = dialog.PrintableAreaWidth;
        doc.PageHeight = dialog.PrintableAreaHeight;
        doc.ColumnWidth = dialog.PrintableAreaWidth;
        dialog.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, _paper.Title);
    }
}
