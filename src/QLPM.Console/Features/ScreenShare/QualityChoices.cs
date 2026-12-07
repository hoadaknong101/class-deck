using System.Windows;
using System.Windows.Controls;
using QLPM.Core.Protocol;

namespace QLPM.Console.Features.ScreenShare;

/// <summary>Ô chọn 3 mức chất lượng (dùng ở Cài đặt và hộp chọn màn hình chiếu) và câu ước tính băng thông.</summary>
internal static class QualityChoices
{
    /// <summary>"1600 px · 10 khung/s".</summary>
    public static string Spec(StreamPreset p) => $"{p.MaxWidth} px · {p.Fps:0} khung/s";

    /// <summary>Thêm 3 nút chọn vào <paramref name="host"/>; gọi <paramref name="changed"/> khi GV chọn mức khác.</summary>
    public static void Build(Panel host, string group, Func<string, StreamPreset> presetOf, string selected, Action<string> changed)
    {
        host.Children.Clear();
        foreach (string key in StreamPresets.Keys)
        {
            var p = presetOf(key);
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock { Text = Spec(p), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
            var radio = new RadioButton
            {
                GroupName = group,
                Content = content,
                Tag = key,
                Padding = new Thickness(6, 8, 6, 8),
                Margin = new Thickness(0, 0, 8, 0),
                IsChecked = key == StreamPresets.Normalize(selected),
                Style = (Style)Application.Current.FindResource("ThemeChoice"),
            };
            System.Windows.Automation.AutomationProperties.SetName(radio, $"{p.Name} ({Spec(p)})");
            radio.Checked += (_, _) => changed(key);
            host.Children.Add(radio);
        }
    }

    /// <summary>
    /// Câu ước tính khi chiếu cho <paramref name="viewers"/> máy: băng thông lúc hình thay đổi liên tục, và FPS còn lại
    /// sau khi áp giới hạn (nửa tốc độ card mạng máy GV).
    /// </summary>
    public static string PresentEstimate(StreamPreset p, int viewers, long? linkBps)
    {
        long budget = Bandwidth.DefaultBudgetBps(linkBps);
        string link = linkBps is > 0 ? "card mạng máy GV " + Bandwidth.FormatBps(linkBps.Value) : "chưa đọc được tốc độ card mạng (coi như 100 Mbps)";
        if (viewers <= 0)
            return $"Giới hạn băng thông chiếu: {Bandwidth.FormatBps(budget)} ({link}). Hình tĩnh (slide, văn bản) gần như không tốn băng thông.";
        double need = Bandwidth.WorstCaseMbps(p, viewers);
        double fps = Bandwidth.EffectiveFps(p, viewers, budget);
        string verdict = fps >= p.Fps - 0.05
            ? $"vừa giới hạn {Bandwidth.FormatBps(budget)}, chạy đủ {p.Fps:0} khung/s"
            : $"vượt giới hạn {Bandwidth.FormatBps(budget)}, phần mềm tự giảm còn khoảng {fps:0.#} khung/s";
        return $"{viewers} máy xem · khi hình thay đổi liên tục (video, cuộn trang, rê chuột) cần khoảng {need:0} Mbps → {verdict} ({link}). " +
               "Hình tĩnh gần như không tốn băng thông.";
    }
}
