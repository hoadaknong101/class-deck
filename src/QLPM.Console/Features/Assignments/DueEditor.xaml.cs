using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Assignments;

/// <summary>Ô chọn hạn nộp: không hạn, sau N phút, hoặc đến giờ HH:mm hôm nay.</summary>
public partial class DueEditor : UserControl
{
    public DueEditor() => InitializeComponent();

    public event Action? KindChanged;

    public bool HasDue => NoneOption.IsChecked != true;

    /// <summary>Để biết GV đã đổi gì chưa.</summary>
    public string Snapshot => NoneOption.IsChecked == true ? "" : AfterOption.IsChecked == true ? "sau " + MinutesInput.Text : "đến " + TimeInput.Text;

    /// <summary>Hiện hạn đang có của một bài.</summary>
    public void Show(DateTimeOffset? due)
    {
        if (due is not { } d) return;
        AtOption.IsChecked = true;
        TimeInput.Text = d.ToLocalTime().ToString("HH:mm");
    }

    public string Kind => NoneOption.IsChecked == true ? DueKinds.None : AfterOption.IsChecked == true ? DueKinds.After : DueKinds.At;

    /// <summary>Số phút đang gõ, null khi chưa hợp lệ.</summary>
    public int? Minutes => AssignmentDue.After(MinutesInput.Text, DateTimeOffset.Now).Error is null ? int.Parse(MinutesInput.Text.Trim()) : null;

    /// <summary>Điền lại từ bản nháp hoặc bài mẫu. False: giờ hết hạn đã qua, ô giờ để trống.</summary>
    public bool Load(string kind, int? minutes, DateTimeOffset? at)
    {
        if (minutes is { } m) MinutesInput.Text = m.ToString();
        if (kind == DueKinds.After) AfterOption.IsChecked = true;
        if (kind != DueKinds.At) return true;
        AtOption.IsChecked = true;
        if (at is null) return true;
        if (at <= DateTimeOffset.Now) return false;
        TimeInput.Text = at.Value.ToLocalTime().ToString("HH:mm");
        return true;
    }

    /// <summary>Tính hạn từ lúc gọi. Lỗi trả bằng chữ để hiện dưới ô.</summary>
    public (DateTimeOffset? Due, string? Error) Read()
    {
        if (NoneOption.IsChecked == true) return (null, null);
        var (due, error) = AfterOption.IsChecked == true ? AssignmentDue.After(MinutesInput.Text, DateTimeOffset.Now) : AssignmentDue.At(TimeInput.Text, DateTimeOffset.Now);
        return (due, error switch
        {
            null => null,
            "bad-minutes" => $"Nhập số phút từ 1 đến {AssignmentDue.MaxMinutes}.",
            "past-time" => "Giờ hết hạn phải sau giờ hiện tại.",
            _ => "Nhập giờ dạng HH:mm, ví dụ 08:45.",
        });
    }

    public void FocusInput() => (AfterOption.IsChecked == true ? MinutesInput : TimeInput).Focus();

    private void Option_Checked(object sender, RoutedEventArgs e) => KindChanged?.Invoke();

    // Bấm vào ô nhập thì chọn luôn cách đó
    private void Input_Focused(object sender, KeyboardFocusChangedEventArgs e) => (sender == MinutesInput ? AfterOption : AtOption).IsChecked = true;
}
