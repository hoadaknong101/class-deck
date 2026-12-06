using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using QLPM.Core;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Logging;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Console;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<StudentRow> _rows = [];
    private readonly ObservableCollection<string> _log = [];
    private readonly Dictionary<string, StudentRow> _rowsByMachine = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly TeacherSettings _settings;
    private readonly AuditLog _audit;
    private TeacherIdentity? _identity;
    private TeacherServer? _server;

    public MainWindow()
    {
        InitializeComponent();
        StudentGrid.ItemsSource = _rows;
        LogList.ItemsSource = _log;

        _loggerFactory = LoggerFactory.Create(b => b
            .SetMinimumLevel(LogLevel.Debug)
            .AddProvider(new FileLoggerProvider(Path.Combine(QlpmPaths.UserDataDir, "logs", "console.log"), LogLevel.Debug))
            .AddProvider(new UiLoggerProvider(AppendLog)));
        _logger = _loggerFactory.CreateLogger("Console");

        _settings = TeacherSettings.LoadOrDefault(TeacherSettings.DefaultPath);
        ApplyCommandLine(_settings);
        RoomBox.Text = _settings.RoomId;
        _audit = new AuditLog(Path.Combine(QlpmPaths.UserDataDir, "audit", "console-audit.jsonl"));

        _ticker.Tick += (_, _) => { foreach (var r in _rows) r.Tick(); };
        _ticker.Start();

        Loaded += (_, _) => LoadIdentity();
    }

    /// <summary>--listen 127.0.0.1 để thử trên một máy mà không mở cổng ra mạng (không hiện hộp thoại Firewall).</summary>
    private static void ApplyCommandLine(TeacherSettings settings)
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length - 1; i++)
        {
            if (args[i] == "--listen") settings.ListenAddress = args[i + 1];
            if (args[i] == "--room") settings.RoomId = args[i + 1];
        }
    }

    private void LoadIdentity()
    {
        try
        {
            _identity = TeacherIdentity.LoadOrCreate(TeacherIdentity.DefaultPath, out bool created);
            FingerprintBox.Text = Fingerprint.Pretty(_identity.Fingerprint);
            if (created)
            {
                _logger.LogInformation("Đã tạo khóa GV mới. Máy HS phải được cài lại student.json chứa vân tay này.");
                _audit.Append("identity.created", new { fingerprint = _identity.Fingerprint });
            }
            ExportButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Không nạp được khóa GV.");
            MessageBox.Show(this, $"Không nạp được khóa GV:\n{ex.Message}", "QLPM", MessageBoxButton.OK, MessageBoxImage.Error);
            StartButton.IsEnabled = false;
        }

        string? exportPath = ArgValue("--export-student");
        if (_identity is not null && exportPath is not null) ExportStudentConfig(exportPath);

        if (Environment.GetCommandLineArgs().Contains("--autostart")) Start_Click(this, new RoutedEventArgs());
    }

    private static string? ArgValue(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_identity is null) return;

        if (_server is not null)
        {
            StartButton.IsEnabled = false;
            await _server.DisposeAsync();
            _server = null;
            foreach (var r in _rows.ToList()) if (!r.Online) RemoveRow(r);
            StartButton.Content = "Bắt đầu";
            StartButton.IsEnabled = true;
            RoomBox.IsEnabled = true;
            StatusText.Text = "Đã dừng.";
            return;
        }

        string room = RoomBox.Text.Trim();
        if (!StudentConfig.IsValidRoomId(room))
        {
            MessageBox.Show(this, "Tên phòng chỉ gồm 1–32 ký tự chữ, số, '-' hoặc '_'.", "QLPM", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _settings.RoomId = room;
        _settings.Save(TeacherSettings.DefaultPath);

        var server = new TeacherServer(_identity, _settings, _audit, _loggerFactory.CreateLogger("Server"));
        server.StudentChanged += info => Dispatcher.BeginInvoke(() => Upsert(info));
        server.StudentDisconnected += info => Dispatcher.BeginInvoke(() => Upsert(info));
        try
        {
            server.Start();
        }
        catch (SocketException ex)
        {
            await server.DisposeAsync();
            _logger.LogError("Không mở được cổng {Port}/{DPort}: {Message}", _settings.TlsPort, _settings.DiscoveryPort, ex.Message);
            MessageBox.Show(this, $"Không mở được cổng TLS {_settings.TlsPort} hoặc UDP {_settings.DiscoveryPort}:\n{ex.Message}",
                "QLPM", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _server = server;
        StartButton.Content = "Dừng";
        RoomBox.IsEnabled = false;
        StatusText.Text = $"Đang nghe {_settings.ListenAddress}:{server.TlsPort} (TLS), UDP {server.DiscoveryPort} — phòng {room}";
    }

    private void Upsert(StudentInfo info)
    {
        if (_rowsByMachine.TryGetValue(info.MachineName, out var row))
        {
            row.Update(info);
        }
        else
        {
            row = new StudentRow(info);
            _rowsByMachine[info.MachineName] = row;
            _rows.Add(row);
        }
        UpdateCommandButtons();
    }

    private void RemoveRow(StudentRow row)
    {
        _rows.Remove(row);
        _rowsByMachine.Remove(row.MachineName);
    }

    private void StudentGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateCommandButtons();

    private void UpdateCommandButtons()
    {
        bool enabled = _server is not null && StudentGrid.SelectedItem is StudentRow { Online: true };
        PingButton.IsEnabled = enabled;
        HelperButton.IsEnabled = enabled;
    }

    private async void PingAgent_Click(object sender, RoutedEventArgs e) => await RunCommandAsync(CommandTypes.AgentPing);
    private async void HelperStatus_Click(object sender, RoutedEventArgs e) => await RunCommandAsync(CommandTypes.HelperStatus);

    private async Task RunCommandAsync(string type)
    {
        if (_server is null || StudentGrid.SelectedItem is not StudentRow row) return;
        row.LastResult = $"{type}: đang gửi…";
        var sw = Stopwatch.StartNew();
        var result = await _server.SendCommandAsync(row.MachineName, type);
        sw.Stop();

        string detail = result.Ok
            ? $"OK ({sw.ElapsedMilliseconds} ms) {Summarize(result.Data)}"
            : $"LỖI: {result.Error}";
        row.LastResult = $"{type}: {detail}";
        _logger.LogInformation("{Machine} ← {Type}: {Detail}", row.MachineName, type, detail);
    }

    private static string Summarize(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } obj) return "";
        return string.Join(", ", obj.EnumerateObject().Select(p => $"{p.Name}={p.Value}"));
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_identity is null) return;
        string room = RoomBox.Text.Trim();
        if (!StudentConfig.IsValidRoomId(room))
        {
            MessageBox.Show(this, "Nhập tên phòng hợp lệ trước khi xuất.", "QLPM", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new SaveFileDialog { FileName = "student.json", Filter = "JSON (*.json)|*.json", Title = "Xuất cấu hình máy học sinh" };
        if (dialog.ShowDialog(this) != true) return;
        _settings.RoomId = room;
        ExportStudentConfig(dialog.FileName);
    }

    private void ExportStudentConfig(string path)
    {
        var config = new StudentConfig
        {
            RoomId = _settings.RoomId,
            TeacherFingerprint = _identity!.Fingerprint,
            TeacherHost = "",
            TeacherPort = _settings.TlsPort,
            DiscoveryPort = _settings.DiscoveryPort,
        };
        config.Save(path);
        _audit.Append("config.exported", new { room = config.RoomId, path });
        _logger.LogInformation("Đã xuất {Path}. Chép file này kèm bộ cài sang máy HS rồi chạy tools\\install-student.ps1.", path);
    }

    private void CopyFingerprint_Click(object sender, RoutedEventArgs e)
    {
        if (_identity is not null) Clipboard.SetText(_identity.Fingerprint);
    }

    private void AppendLog(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _log.Add(line);
            while (_log.Count > 500) _log.RemoveAt(0);
            LogList.ScrollIntoView(line);
        });
    }

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _ticker.Stop();
        if (_server is not null)
        {
            var server = _server;
            _server = null;
            await server.DisposeAsync();
        }
        _identity?.Dispose();
        _loggerFactory.Dispose();
    }
}
