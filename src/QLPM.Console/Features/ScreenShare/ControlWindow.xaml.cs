using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using QLPM.Core;
using QLPM.Core.Admin;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;
using QLPM.Console.Common;

namespace QLPM.Console.Features.ScreenShare;

/// <summary>
/// Xem/điều khiển một máy: nhận khung hình của phiên (thumb có Stream), gửi chuột/bàn phím theo lô mỗi ~15 ms.
/// Phiên mở bằng lệnh ký control.start; đóng cửa sổ gửi control.stop. Máy HS hiện chỉ báo suốt phiên.
/// </summary>
public partial class ControlWindow : Wpf.Ui.Controls.FluentWindow
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(15);

    private readonly TeacherServer _server;
    private readonly string _machine;
    private readonly ILogger _logger;
    private readonly string _stream = Guid.NewGuid().ToString("N");
    private readonly List<InputEvent> _pending = [];
    private readonly HashSet<int> _keysDown = [];
    private readonly DispatcherTimer _flush;
    private readonly Stopwatch _fpsWatch = Stopwatch.StartNew();
    private int _framesInWindow;
    private double _fps;
    private bool _sending;
    private int _sentPackets, _sentEvents, _sendFailures;
    private bool _closingSent;

    /// <summary>Do MainWindow cung cấp: bắt đầu/dừng chiếu máy này cho cả lớp (chỉ một buổi chiếu tại một thời điểm).</summary>
    public interface IProjectionHost
    {
        Task<PresentationController?> StartStudentProjectionAsync(string machine);
        Task StopPresentationAsync();
        event Action? PresentationEnded;
        /// <summary>Mức chất lượng chiếu cho cả lớp (dùng khi chiếu máy này).</summary>
        StreamPreset PresentPreset { get; }
        /// <summary>Mức chất lượng xem/điều khiển; gán thì lưu cho lần sau.</summary>
        string ControlQuality { get; set; }
        /// <summary>Thanh công cụ cửa sổ điều khiển thu gọn; gán thì lưu cho lần sau.</summary>
        bool ControlToolbarCollapsed { get; set; }
    }

    private readonly IProjectionHost _host;
    private PresentationController? _projection;

    public ControlWindow(TeacherServer server, string machine, ILogger logger, IProjectionHost host)
    {
        InitializeComponent();
        _host = host;
        ToolBarCollapse.IsExpanded = !host.ControlToolbarCollapsed;
        ToolBarCollapse.Toggled += expanded => _host.ControlToolbarCollapsed = !expanded;
        _host.PresentationEnded += OnPresentationEnded;
        _server = server;
        _machine = machine;
        _logger = logger;
        Title = $"Điều khiển — {machine}";
        _flush = new DispatcherTimer(FlushInterval, DispatcherPriority.Input, async (_, _) => await FlushAsync(), Dispatcher);

        _server.ScreenFrameReceived += OnFrame;
        _server.StudentDisconnected += OnDisconnected;
        PreviewKeyDown += OnKey;
        PreviewKeyUp += OnKey;
        Deactivated += (_, _) => ReleaseKeys();
        FillQualityBox();
        Loaded += async (_, _) =>
        {
            Surface.Focus();
            if (ProjectOnStart) await StartProjectionAsync();
            else await StartAsync();
        };
        Closing += async (_, _) => await StopAsync();
    }

    private bool ControlMode => ControlToggle.IsChecked == true;

    private async Task StartAsync()
    {
        // Khi chiếu cho cả lớp: dùng mức chất lượng chiếu (nhân theo số máy), không dùng mức điều khiển.
        var preset = _projection is null ? StreamPresets.Control(_host.ControlQuality) : _host.PresentPreset;
        var args = ControlArgs.From(_stream, preset, _display, viewOnly: !ControlMode, projected: _projection is not null);
        var result = await _server.SendCommandAsync(_machine, CommandTypes.ControlStart, CommandArgs.ToElement(args));
        if (result.Ok) ShowDisplays(CommandArgs.Read<ControlStartResult>(result.Data));
        if (!result.Ok)
        {
            NoteText.Text = "Không mở được phiên: " + result.Error;
            _logger.LogWarning("{Machine}: không mở được phiên điều khiển: {Error}", _machine, result.Error);
            return;
        }
        _logger.LogInformation("{Machine}: mở phiên {Mode}.", _machine, ControlMode ? "điều khiển" : "chỉ xem");
        _flush.Start();
    }

    private async Task StopAsync()
    {
        if (_closingSent) return;
        _closingSent = true;
        _flush.Stop();
        _server.ScreenFrameReceived -= OnFrame;
        _server.StudentDisconnected -= OnDisconnected;
        _host.PresentationEnded -= OnPresentationEnded;
        if (_projection is not null) { _projection = null; await _host.StopPresentationAsync(); }
        if (_elevateRenew is not null) await SetElevatedAsync(false);
        ReleaseKeys();
        await FlushAsync(force: true);
        var result = await _server.SendCommandAsync(_machine, CommandTypes.ControlStop);
        _logger.LogInformation("{Machine}: kết thúc phiên điều khiển ({Result}). Console đã gửi {Packets} gói / {Events} sự kiện, lỗi gửi {Failures}. Máy HS báo: {Agent}",
            _machine, result.Ok ? "OK" : result.Error, _sentPackets, _sentEvents, _sendFailures, result.Data?.GetRawText() ?? "-");
    }

    private async void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ReleaseKeys();
        await StartAsync(); // mở lại cùng id phiên với chế độ mới
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ───── Màn hình (máy HS nhiều màn hình) và chất lượng ─────

    /// <summary>Màn hình máy HS đang xem: mặc định màn hình chính; "all" = mọi màn hình ghép lại.</summary>
    private string _display = QLPM.Core.Agent.Displays.Primary;
    private bool _syncingChoices;

    private void FillQualityBox()
    {
        _syncingChoices = true;
        QualityBox.Items.Clear();
        foreach (string key in StreamPresets.Keys)
        {
            var p = StreamPresets.Control(key);
            QualityBox.Items.Add(new ComboBoxItem { Content = $"{p.Name} · {p.MaxWidth}px {p.Fps:0}fps", Tag = key });
        }
        QualityBox.SelectedItem = QualityBox.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == _host.ControlQuality);
        _syncingChoices = false;
    }

    /// <summary>Danh sách màn hình từ kết quả control.start; chỉ hiện ô chọn khi máy HS có từ 2 màn hình (Agent cũ: không có danh sách).</summary>
    private void ShowDisplays(ControlStartResult? info)
    {
        if (info?.Displays is not { Count: > 1 } displays) { DisplayBox.Visibility = Visibility.Collapsed; return; }
        _syncingChoices = true;
        DisplayBox.Items.Clear();
        foreach (var d in displays) DisplayBox.Items.Add(new ComboBoxItem { Content = d.Label, Tag = d.Id });
        DisplayBox.Items.Add(new ComboBoxItem { Content = $"Tất cả {displays.Count} màn hình", Tag = QLPM.Core.Agent.Displays.All });
        string current = info.Display ?? QLPM.Core.Agent.Displays.All;
        DisplayBox.SelectedItem = DisplayBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => string.Equals((string)i.Tag, current, StringComparison.OrdinalIgnoreCase))
                                  ?? DisplayBox.Items[0];
        DisplayBox.Visibility = Visibility.Visible;
        _syncingChoices = false;
    }

    private async void Display_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingChoices || !IsLoaded || DisplayBox.SelectedItem is not ComboBoxItem { Tag: string id } || id == _display) return;
        _display = id;
        ReleaseKeys();
        await StartAsync(); // cùng id phiên, chụp màn hình khác
    }

    private async void Quality_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingChoices || !IsLoaded || QualityBox.SelectedItem is not ComboBoxItem { Tag: string key }) return;
        _host.ControlQuality = key;
        if (_projection is null) await StartAsync(); // đang chiếu cho cả lớp thì giữ mức chiếu
    }

    // ───── Quyền SYSTEM: Helper bật bộ phát input quyền SYSTEM trong phiên HS, có hạn thuê 60s, gia hạn mỗi 20s ─────

    private DispatcherTimer? _elevateRenew;

    private async void Elevate_Click(object sender, RoutedEventArgs e)
    {
        bool on = ElevateToggle.IsChecked == true;
        if (on && MessageBox.Show(this,
                "Bật quyền SYSTEM cho phiên điều khiển?\n\n" +
                "• Gửi được chuột/phím vào cửa sổ chạy quyền admin/SYSTEM (bộ cài, hộp UAC).\n" +
                "• Trong lúc bật, chuột và bàn phím của học sinh trên máy này bị khóa.\n" +
                "• Tự tắt khi đóng cửa sổ này, hoặc sau 60 giây nếu Console mất liên lạc với máy.",
                "Quyền SYSTEM", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            ElevateToggle.IsChecked = false;
            return;
        }
        await SetElevatedAsync(on);
    }

    private async Task SetElevatedAsync(bool on)
    {
        ElevateToggle.IsEnabled = false;
        var result = await _server.SendCommandAsync(_machine, CommandTypes.HelperElevatedInput,
            CommandArgs.ToElement(new ElevatedInputArgs(Stop: !on)));
        ElevateToggle.IsEnabled = true;
        if (on && result.Ok)
        {
            _elevateRenew ??= new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, async (_, _) =>
            {
                var renew = await _server.SendCommandAsync(_machine, CommandTypes.HelperElevatedInput, CommandArgs.ToElement(new ElevatedInputArgs()));
                if (!renew.Ok) _logger.LogWarning("{Machine}: gia hạn quyền SYSTEM lỗi: {Error}", _machine, renew.Error);
            }, Dispatcher);
            _elevateRenew.Start();
            SetNotice("🛡 Quyền SYSTEM đang bật: chuột/phím học sinh bị khóa");
            _logger.LogWarning("{Machine}: bật quyền SYSTEM khi điều khiển.", _machine);
        }
        else
        {
            _elevateRenew?.Stop();
            _elevateRenew = null;
            ElevateToggle.IsChecked = false;
            SetNotice(on ? "Không bật được quyền SYSTEM: " + DescribeHelperError(result.Error) : null);
            if (on) _logger.LogWarning("{Machine}: không bật được quyền SYSTEM: {Error}", _machine, result.Error);
            if (!on) _logger.LogInformation("{Machine}: tắt quyền SYSTEM.", _machine);
        }
    }

    private async void Sas_Click(object sender, RoutedEventArgs e)
    {
        SasButton.IsEnabled = false;
        try
        {
            var result = await _server.SendCommandAsync(_machine, CommandTypes.HelperSas);
            SetNotice(result.Ok
                ? (ElevateToggle.IsChecked == true ? "Đã gửi Ctrl+Alt+Del" : "Đã gửi Ctrl+Alt+Del. Bật Quyền SYSTEM để thấy và bấm màn hình bảo mật.")
                : "Không gửi được Ctrl+Alt+Del: " + DescribeHelperError(result.Error));
            _logger.LogInformation("{Machine}: gửi Ctrl+Alt+Del: {Result}", _machine, result.Ok ? "OK" : result.Error);
        }
        finally { SasButton.IsEnabled = true; }
    }

    // Dòng trạng thái: số liệu khung hình (cập nhật liên tục) + thông báo thao tác (giữ tới khi có thông báo khác),
    // để báo lỗi Quyền SYSTEM / Ctrl+Alt+Del không bị số liệu của khung kế tiếp ghi đè.
    private string _stats = "";
    private string? _notice;

    private void SetNotice(string? notice)
    {
        _notice = string.IsNullOrEmpty(notice) ? null : notice;
        ShowStatus();
    }

    private void ShowStatus() => StatusText.Text = _notice is null ? _stats : _stats.Length == 0 ? _notice : _notice + Environment.NewLine + _stats;

    /// <summary>Mã lỗi từ máy HS (Helper/Agent) thành câu GV đọc hiểu được.</summary>
    internal static string DescribeHelperError(string? error) => error switch
    {
        "no-user-session" => "chưa có ai đăng nhập máy",
        "helper-unreachable" => "dịch vụ QLPM Helper trên máy HS không chạy",
        "unknown-command" => "máy HS đang chạy QLPM Học sinh bản cũ, chưa có chức năng này: cập nhật QLPM Học sinh",
        "sas-disabled-by-policy" => "máy chưa cho phép dịch vụ gửi Ctrl+Alt+Del (cài lại QLPM Học sinh bản mới, hoặc chính sách nhóm đang tắt SoftwareSASGeneration)",
        "sas-not-available" => "Windows trên máy HS không có sas.dll (bản Windows rút gọn)",
        "no-console-session" => "máy HS không có phiên màn hình",
        "timeout" => "máy HS không trả lời kịp",
        { } e when e.StartsWith("proxy-start-failed", StringComparison.Ordinal) => "Helper không mở được bộ phát quyền SYSTEM trong phiên HS (" + e + ")",
        { } e when e.StartsWith("proxy-exited-", StringComparison.Ordinal) => "bộ phát quyền SYSTEM thoát ngay sau khi mở (" + e + "), xem helper.log trên máy HS",
        { } e when e.StartsWith("sas-error-", StringComparison.Ordinal) => "Windows từ chối (" + e + ")",
        null or "" => "lỗi không rõ",
        var other => other,
    };

    private async void Project_Click(object sender, RoutedEventArgs e)
    {
        ProjectToggle.IsEnabled = false;
        try
        {
            if (_projection is null)
            {
                await StartProjectionAsync();
                return;
            }
            else
            {
                _projection = null;
                await _host.StopPresentationAsync();
                await StartAsync();
            }
        }
        finally
        {
            ShowProjection();
            ProjectToggle.IsEnabled = true;
        }
    }

    private void ShowProjection()
    {
        ProjectToggle.IsChecked = _projection is not null;
        ProjectText.Text = _projection is null ? "Chiếu cho cả lớp" : "Dừng chiếu";
    }

    /// <summary>Mở cửa sổ là chiếu luôn máy này cho cả lớp (nút "Chiếu màn hình" ở cửa sổ chính khi đang chọn một máy).</summary>
    public bool ProjectOnStart { get; init; }

    /// <summary>Chiếu máy này cho cả lớp. Gọi khi chưa mở phiên (ProjectOnStart) cũng được: phiên mở luôn ở chế độ đang chiếu.</summary>
    public async Task StartProjectionAsync()
    {
        if (_closingSent) return;
        if (_projection is null)
        {
            ProjectToggle.IsEnabled = false;
            try
            {
                _projection = await _host.StartStudentProjectionAsync(_machine);
                await StartAsync(); // mở/ làm mới phiên; nếu đang chiếu thì báo máy HS "đang bị chiếu"
            }
            finally
            {
                ShowProjection();
                ProjectToggle.IsEnabled = true;
            }
        }
    }

    /// <summary>Buổi chiếu bị dừng từ cửa sổ chính (hoặc thay bằng buổi chiếu khác).</summary>
    private void OnPresentationEnded()
    {
        if (_projection is null || _closingSent) return;
        _projection = null;
        ShowProjection();
        StartAsync().Forget(); // gỡ chỉ báo "đang được chiếu" trên máy HS
    }

    // ───────────── Khung hình ─────────────

    private void OnFrame(string machine, ThumbnailMessage frame)
    {
        if (!string.Equals(machine, _machine, StringComparison.OrdinalIgnoreCase) || frame.Stream != _stream) return;
        _projection?.PushFrame(frame);
        var image = ImageDecode.TryJpeg(frame.Jpeg);
        Dispatcher.BeginInvoke(() =>
        {
            if (image is not null)
            {
                Screen.Source = image;
                NoteText.Text = "";
                _framesInWindow++;
            }
            else if (frame.Unavailable is not null)
            {
                NoteText.Text = frame.Unavailable == "locked" ? "Máy học sinh đang ở màn hình khóa / UAC" : frame.Unavailable;
            }
            if (_fpsWatch.Elapsed >= TimeSpan.FromSeconds(1))
            {
                _fps = _framesInWindow / _fpsWatch.Elapsed.TotalSeconds;
                _framesInWindow = 0;
                _fpsWatch.Restart();
            }
            _stats = $"{frame.Width}×{frame.Height} · {_fps:0.#} khung/s · JPEG {frame.Quality} · đã gửi {_sentEvents} sự kiện" +
                     (_sendFailures > 0 ? $" ({_sendFailures} lỗi gửi)" : "");
            ShowStatus();
        });
    }

    private void OnDisconnected(StudentInfo info)
    {
        if (!string.Equals(info.MachineName, _machine, StringComparison.OrdinalIgnoreCase)) return;
        Dispatcher.BeginInvoke(() =>
        {
            NoteText.Text = "Máy học sinh đã mất kết nối.";
            Screen.Source = null;
            _flush.Stop();
        });
    }

    // ───────────── Chuột ─────────────

    private bool TryNormalize(MouseEventArgs e, out int x, out int y)
    {
        x = y = 0;
        if (!ControlMode || Screen.Source is null || Screen.ActualWidth <= 0 || Screen.ActualHeight <= 0) return false;
        var p = e.GetPosition(Screen);
        x = (int)Math.Clamp(p.X / Screen.ActualWidth * 65535, 0, 65535);
        y = (int)Math.Clamp(p.Y / Screen.ActualHeight * 65535, 0, 65535);
        return true;
    }

    private void Screen_MouseMove(object sender, MouseEventArgs e)
    {
        if (!TryNormalize(e, out int x, out int y)) return;
        // Gộp các lần di chuột liên tiếp: chỉ giữ vị trí cuối.
        if (_pending.Count > 0 && _pending[^1].Kind == InputKinds.Move) _pending[^1] = new InputEvent(InputKinds.Move, x, y);
        else _pending.Add(new InputEvent(InputKinds.Move, x, y));
    }

    private void Screen_MouseDown(object sender, MouseButtonEventArgs e) => MouseButtonEvent(e, true);
    private void Screen_MouseUp(object sender, MouseButtonEventArgs e) => MouseButtonEvent(e, false);

    private void MouseButtonEvent(MouseButtonEventArgs e, bool down)
    {
        Surface.Focus();
        if (!TryNormalize(e, out int x, out int y)) return;
        int button = e.ChangedButton switch { MouseButton.Left => 0, MouseButton.Right => 1, MouseButton.Middle => 2, _ => -1 };
        if (button < 0) return;
        if (down) Screen.CaptureMouse(); else Screen.ReleaseMouseCapture();
        _pending.Add(new InputEvent(InputKinds.Move, x, y));
        _pending.Add(new InputEvent(InputKinds.Button, Button: button, Down: down));
        e.Handled = true;
    }

    private void Screen_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!ControlMode) return;
        _pending.Add(new InputEvent(InputKinds.Wheel, Delta: Math.Clamp(e.Delta, -1200, 1200)));
        e.Handled = true;
    }

    // ───────────── Bàn phím ─────────────

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!ControlMode) return;
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key,
        };
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk is < 1 or > 254) return;
        bool down = e.RoutedEvent == Keyboard.PreviewKeyDownEvent; // không dựa vào trạng thái phím toàn cục
        if (down) _keysDown.Add(vk); else _keysDown.Remove(vk);
        _pending.Add(new InputEvent(InputKinds.Key, Vk: vk, Down: down));
        e.Handled = true; // không để Alt mở menu, Tab đổi focus… trên máy GV
    }

    /// <summary>Rời cửa sổ khi đang giữ phím (Alt+Tab…) thì nhả hết ở máy HS để không kẹt phím.</summary>
    private void ReleaseKeys()
    {
        foreach (int vk in _keysDown) _pending.Add(new InputEvent(InputKinds.Key, Vk: vk, Down: false));
        _keysDown.Clear();
    }

    private async Task FlushAsync(bool force = false)
    {
        if (_pending.Count == 0 || (_sending && !force)) return;
        var batch = _pending.Take(InputMessage.MaxEvents).ToList();
        _pending.RemoveRange(0, batch.Count);
        _sending = true;
        try
        {
            bool ok = await _server.SendInputAsync(_machine, new InputMessage(_stream, batch));
            if (ok) { _sentPackets++; _sentEvents += batch.Count; } else _sendFailures++;
        }
        finally
        {
            _sending = false;
        }
    }
}
