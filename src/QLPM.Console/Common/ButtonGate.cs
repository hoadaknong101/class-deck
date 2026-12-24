using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace QLPM.Console.Common;

/// <summary>
/// Bật, khóa nút kèm lý do (FR-046): nút bị khóa thì rê chuột vẫn thấy vì sao chưa bấm được,
/// bấm được thì chỉ còn lời giải thích gốc của nút.
/// </summary>
public static class ButtonGate
{
    private static readonly DependencyProperty TipProperty =
        DependencyProperty.RegisterAttached("Tip", typeof(object), typeof(ButtonGate), new PropertyMetadata(null));

    private static readonly DependencyProperty ReasonProperty =
        DependencyProperty.RegisterAttached("Reason", typeof(string), typeof(ButtonGate), new PropertyMetadata(null));

    /// <summary>Mọi nút và mục menu đều hiện tooltip cả khi bị khóa. Gọi một lần, trước khi tạo cửa sổ đầu tiên.</summary>
    public static void ShowTipsOnDisabled()
    {
        ToolTipService.ShowOnDisabledProperty.OverrideMetadata(typeof(ButtonBase), new FrameworkPropertyMetadata(true));
        ToolTipService.ShowOnDisabledProperty.OverrideMetadata(typeof(MenuItem), new FrameworkPropertyMetadata(true));
    }

    /// <summary>Bật nút khi <paramref name="enabled"/>; không thì khóa và ghi <paramref name="reason"/> lên đầu tooltip.</summary>
    public static void Allow(this FrameworkElement button, bool enabled, string reason)
    {
        KeepTip(button);
        button.IsEnabled = enabled;
        button.SetValue(ReasonProperty, enabled ? null : reason);
        Apply(button);
    }

    /// <summary>Đổi lời giải thích gốc của nút, giữ lý do đang khóa (nếu có).</summary>
    public static void SetTip(this FrameworkElement button, object? tip)
    {
        button.SetValue(TipProperty, tip);
        Apply(button);
    }

    /// <summary>Lời giải thích gốc, không kèm lý do khóa.</summary>
    public static object? Tip(this FrameworkElement button)
    {
        KeepTip(button);
        return button.GetValue(TipProperty);
    }

    private static void KeepTip(FrameworkElement button)
    {
        if (button.ReadLocalValue(TipProperty) == DependencyProperty.UnsetValue) button.SetValue(TipProperty, button.ToolTip);
    }

    private static void Apply(FrameworkElement button)
    {
        object? tip = button.GetValue(TipProperty);
        button.ToolTip = button.GetValue(ReasonProperty) is not string reason ? tip : tip is string text ? reason + "\n" + text : reason;
    }
}
