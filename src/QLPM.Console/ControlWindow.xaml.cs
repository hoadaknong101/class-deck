using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Console;

/// <summary>
/// Xem/điều khiển một máy: nhận khung hình của phiên (thumb có Stream), gửi chuột/bàn phím theo lô mỗi ~15 ms.
/// Phiên mở bằng lệnh ký control.start; đóng cửa sổ gửi control.stop. Máy HS hiện chỉ báo suốt phiên.
/// </summary>
public partial class ControlWindow : Window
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

    public ControlWindow(TeacherServer server, string machine, ILogger logger)
    {
        InitializeComponent();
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
        Loaded += async (_, _) => { Surface.Focus(); await StartAsync(); };
        Closing += async (_, _) => await StopAsync();
    }

    private bool ControlMode => ControlToggle.IsChecked == true;

    private async Task StartAsync()
    {
        var args = new ControlArgs(_stream, ViewOnly: !ControlMode);
        var result = await _server.SendCommandAsync(_machine, CommandTypes.ControlStart, CommandArgs.ToElement(args));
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

    // ───────────── Khung hình ─────────────

    private void OnFrame(string machine, ThumbnailMessage frame)
    {
        if (!string.Equals(machine, _machine, StringComparison.OrdinalIgnoreCase) || frame.Stream != _stream) return;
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
            StatusText.Text = $"{frame.Width}×{frame.Height} · {_fps:0.#} khung/s · JPEG {frame.Quality} · đã gửi {_sentEvents} sự kiện" +
                              (_sendFailures > 0 ? $" ({_sendFailures} lỗi gửi)" : "");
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
