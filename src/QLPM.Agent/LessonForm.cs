using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using QLPM.Core.Agent;

namespace QLPM.Agent;

/// <summary>
/// Bài giảng / game HTML trong WebView2. Thư mục bài được ánh xạ thành https://lesson.qlpm/ (không mở cổng mạng nào).
/// Chặn điều hướng ra ngoài, cửa sổ mới, DevTools; trang chỉ gửi được dữ liệu về GV qua qlpm.report().
/// </summary>
internal sealed class LessonForm : Form
{
    private const string Host = "lesson.qlpm";
    private readonly AgentClient _client;
    private readonly LessonSession _session;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };

    public string LessonId => _session.Args.Id;

    public LessonForm(AgentClient client, LessonSession session)
    {
        _client = client;
        _session = session;
        Text = "Bài giảng: " + session.Args.Title;
        Icon = AppIcon.Window;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Width = 1200;
        Height = 800;
        if (session.Args.Fullscreen) { WindowState = FormWindowState.Maximized; TopMost = true; }
        Controls.Add(_web);
        Load += async (_, _) => await InitAsync();
    }

    private async Task InitAsync()
    {
        try
        {
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QLPM", "webview2");
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _client.ReportLesson(LessonId, JsonSerializer.Serialize(new { error = "no-webview2" }));
            QLPM.Ui.FluentMessageBox.Show(null, "Máy này chưa có Microsoft Edge WebView2 Runtime nên không mở được bài giảng.\n\nHãy báo giáo viên.",
                Text, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            Close();
            return;
        }
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, _session.Folder, CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Host != Host || uri.Scheme != "https") e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += (_, e) =>
        {
            string json;
            try { json = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { json = e.WebMessageAsJson; }
            _client.ReportLesson(LessonId, json);
        };
        string student = JsonSerializer.Serialize(_client.StudentName);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            "window.qlpm = Object.freeze({ student: " + student + ", report: function (d) { window.chrome.webview.postMessage(JSON.stringify(d)); } });");
        core.Navigate($"https://{Host}/{Uri.EscapeDataString(_session.Entry).Replace("%2F", "/")}");
    }
}

