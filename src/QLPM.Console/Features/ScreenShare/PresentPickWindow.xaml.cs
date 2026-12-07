using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QLPM.Core.Agent;
using QLPM.Core.Protocol;
using QLPM.Console.Common;

namespace QLPM.Console.Features.ScreenShare;

/// <summary>Chọn màn hình (khi máy GV có từ 2 màn hình) và mức chất lượng trước khi chiếu. Kết quả ở <see cref="DisplayId"/>, <see cref="Quality"/>.</summary>
public partial class PresentPickWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly int _viewers;
    private readonly long? _linkBps;

    public string DisplayId { get; private set; }
    public string Quality { get; private set; }

    public PresentPickWindow(IReadOnlyList<DisplayInfo> displays, string? lastDisplay, string quality, int viewers, long? linkBps)
    {
        InitializeComponent();
        _viewers = viewers;
        _linkBps = linkBps;
        Quality = StreamPresets.Normalize(quality);
        DisplayId = Displays.Resolve(displays, string.IsNullOrEmpty(lastDisplay) ? Displays.Primary : lastDisplay)?.Id ?? "";

        var capturer = new GdiScreenCapturer();
        for (int i = 0; i < displays.Count; i++)
        {
            var d = displays[i];
            var preview = new Image { Width = 300, Height = 300.0 * d.Height / Math.Max(1, d.Width), Stretch = Stretch.Uniform };
            using (var frame = capturer.Capture(300, d.Bounds))
            {
                if (frame is not null) preview.Source = ImageDecode.TryJpeg(Convert.ToBase64String(frame.EncodeJpeg(70)));
            }
            var content = new StackPanel();
            content.Children.Add(new Border { Child = preview, CornerRadius = new CornerRadius(4), ClipToBounds = true, Background = Brushes.Black });
            content.Children.Add(new TextBlock { Text = Displays.Label(d, i), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
            var radio = new RadioButton
            {
                GroupName = "PresentDisplay",
                Content = content,
                Tag = d.Id,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 10, 10),
                IsChecked = d.Id == DisplayId,
                Style = (Style)FindResource("ThemeChoice"),
            };
            System.Windows.Automation.AutomationProperties.SetName(radio, Displays.Label(d, i));
            radio.Checked += (_, _) => DisplayId = d.Id;
            DisplayList.Items.Add(radio);
        }

        QualityChoices.Build(QualityGrid, "PresentPickQuality", StreamPresets.Present, Quality, key => { Quality = key; UpdateEstimate(); });
        UpdateEstimate();
    }

    private void UpdateEstimate() =>
        EstimateText.Text = QualityChoices.PresentEstimate(StreamPresets.Present(Quality), _viewers, _linkBps);

    private void Start_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
