using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace QLPM.Console.Common;

/// <summary>
/// Thanh công cụ thu gọn được (cửa sổ chính, cửa sổ điều khiển máy HS). Nội dung trượt lên/xuống và co/giãn chiều cao
/// trong <see cref="Duration"/>; nút nhỏ có mũi tên ở mép dưới luôn hiện để mở lại.
/// Nội dung đặt trong thẻ (<see cref="Bar"/>); Content của chính control là khung dựng sẵn.
/// </summary>
[System.Windows.Markup.ContentProperty(nameof(Bar))]
public sealed class CollapsibleBar : ContentControl
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(0.3);

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(CollapsibleBar),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((CollapsibleBar)d).OnExpandedChanged((bool)e.NewValue)));

    private readonly Border _clip = new() { ClipToBounds = true };
    private readonly ContentPresenter _presenter = new();
    private readonly TranslateTransform _slide = new();
    private readonly Wpf.Ui.Controls.Button _handle;
    private readonly Wpf.Ui.Controls.SymbolIcon _chevron = new() { Symbol = Wpf.Ui.Controls.SymbolRegular.ChevronUp16, FontSize = 12 };
    private readonly TextBlock _label = new() { Text = "Thanh công cụ", FontSize = 12, Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };

    /// <summary>Người dùng bấm nút thu gọn/mở rộng (để nhớ lựa chọn).</summary>
    public event Action<bool>? Toggled;

    public CollapsibleBar()
    {
        _presenter.RenderTransform = _slide;
        _clip.Child = _presenter;

        _handle = new Wpf.Ui.Controls.Button
        {
            Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 0, 10, 0),
            Height = 18,
            HorizontalAlignment = HorizontalAlignment.Center,
            Focusable = false,
            Cursor = System.Windows.Input.Cursors.Hand,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _chevron, _label } },
        };
        _handle.SetResourceReference(Wpf.Ui.Controls.Button.MouseOverBackgroundProperty, "SubtleFillColorSecondaryBrush");
        _handle.SetResourceReference(Wpf.Ui.Controls.Button.ForegroundProperty, "TextFillColorSecondaryBrush");
        _handle.Click += (_, _) =>
        {
            IsExpanded = !IsExpanded;
            Toggled?.Invoke(IsExpanded);
        };
        UpdateHandle();

        var root = new DockPanel();
        DockPanel.SetDock(_handle, Dock.Bottom);
        root.Children.Add(_handle);
        root.Children.Add(_clip);
        Content = root;
    }

    /// <summary>Thanh công cụ bên trong.</summary>
    public object? Bar
    {
        get => _presenter.Content;
        set => _presenter.Content = value;
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    private void OnExpandedChanged(bool expanded)
    {
        UpdateHandle();
        if (!IsLoaded)
        {
            // Trạng thái ban đầu (nhớ từ lần trước): không chạy hiệu ứng.
            _clip.Height = expanded ? double.NaN : 0;
            _slide.Y = 0;
            return;
        }

        _presenter.Measure(new Size(_clip.ActualWidth > 0 ? _clip.ActualWidth : double.PositiveInfinity, double.PositiveInfinity));
        double full = _presenter.DesiredSize.Height;
        double from = _clip.ActualHeight;
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };

        var height = new DoubleAnimation(from, expanded ? full : 0, Duration) { EasingFunction = ease };
        if (expanded)
        {
            // Mở xong thì trả về chiều cao tự động, để thanh vẫn co giãn theo cửa sổ.
            height.Completed += (_, _) =>
            {
                if (!IsExpanded) return;
                _clip.BeginAnimation(HeightProperty, null);
                _clip.Height = double.NaN;
            };
        }
        _clip.BeginAnimation(HeightProperty, height);
        // Trượt: nội dung đi lên khi thu gọn, đi xuống khi mở ra.
        _slide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(expanded ? -full : 0, expanded ? 0 : -full, Duration) { EasingFunction = ease });
    }

    private void UpdateHandle()
    {
        bool expanded = IsExpanded;
        _chevron.Symbol = expanded ? Wpf.Ui.Controls.SymbolRegular.ChevronUp16 : Wpf.Ui.Controls.SymbolRegular.ChevronDown16;
        _label.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        string tip = expanded ? "Thu gọn thanh công cụ" : "Mở rộng thanh công cụ";
        _handle.ToolTip = tip;
        AutomationProperties.SetName(_handle, tip);
    }
}
