using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Ui;

namespace QLPM.Console.Features.Assignments;

/// <summary>Phần bản nháp và bài mẫu của trang Giao bài (specs/001-giao-bai, đợt E).</summary>
public partial class AssignmentsPage
{
    private const int DraftFilterIndex = 3;
    private bool _browsing;
    private TemplatesPanel? _templatesPanel;

    private bool ShowsDrafts => StateFilter.SelectedIndex == DraftFilterIndex;

    private void SaveAll()
    {
        _grading.Save();
        _composer?.SaveDraft();
    }

    private void CloseComposer()
    {
        _composer?.Detach();
        _composer = null;
        ComposerHost.Content = null;
        _composing = false;
    }

    /// <summary>Cất form đang mở thành bản nháp để mở form khác. False: chưa lưu được, GV ở lại form cũ.</summary>
    private bool PutAside()
    {
        if (_composer is null || _composer.SaveDraft()) return true;
        _composing = true; // lý do hiện dưới form
        RefreshAll();
        return false;
    }

    // ───────────── Bản nháp ─────────────

    private void UpdateDraftCount()
    {
        int count = _drafts.All.Count, others = _drafts.All.Count(d => d.Id != _composer?.DraftId);
        DraftFilter.Content = $"Bản nháp ({count})";
        DraftFilter.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DraftsButton.Content = $"{others} bản nháp chưa giao";
        DraftsButton.Visibility = others > 0 && !ShowsDrafts ? Visibility.Visible : Visibility.Collapsed;
        if (count == 0 && ShowsDrafts) StateFilter.SelectedIndex = 0; // bản cuối vừa giao hoặc xóa
    }

    private void Drafts_Click(object sender, RoutedEventArgs e)
    {
        SearchInput.Text = "";
        StateFilter.SelectedIndex = DraftFilterIndex;
    }

    /// <summary>Gọi trong RefreshList, khi đang lọc "Bản nháp".</summary>
    private void RefreshDrafts()
    {
        string search = SearchInput.Text.Trim();
        var drafts = _drafts.All.Where(d => search.Length == 0 || d.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
            || d.ClassName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true).ToList();
        if (!drafts.Select(d => d.Id).SequenceEqual(_items.Select(i => i.Id)))
        {
            _items.Clear();
            foreach (var d in drafts) _items.Add(new AssignmentItem(d.Id) { IsDraft = true });
        }
        for (int i = 0; i < drafts.Count; i++) _items[i].Update(drafts[i]);
        AssignmentList.SelectedItem = _composing ? _items.FirstOrDefault(i => i.Id == _composer?.DraftId) : null;
    }

    private void OpenDraft(string id)
    {
        if (_composer?.DraftId == id) { _composing = true; RefreshAll(); return; }
        if (!PutAside() || _drafts.Get(id) is not { } draft) return;
        OpenComposer(new AssignmentComposer(_book, _drafts, _templates, _host, draft, "Soạn tiếp bản nháp", isDraft: true));
    }

    private void AssignmentList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // Chuột phải đã chọn dòng đó nên bản nháp cũng đang mở ở bên phải
        if (AssignmentList.SelectedItem is not AssignmentItem { IsDraft: true }) e.Handled = true;
    }

    private void AssignmentList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || AssignmentList.SelectedItem is not AssignmentItem { IsDraft: true }) return;
        e.Handled = true;
        DeleteDraft_Click(sender, e);
    }

    private void DeleteDraft_Click(object sender, RoutedEventArgs e)
    {
        if (AssignmentList.SelectedItem is not AssignmentItem { IsDraft: true } item) return;
        if (!FluentMessageBox.Confirm(OwnerWindow, "Xóa bản nháp", $"Xóa bản nháp \"{item.Title}\"?", "Xóa", FluentMessageBox.Kind.Danger)) return;
        bool open = _composer?.DraftId == item.Id;
        if (open) CloseComposer(); // trước khi xóa, để form không tự lưu lại bản vừa xóa
        try { _drafts.Delete(item.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail("Xóa bản nháp", ex); }
        RefreshAll();
    }

    // ───────────── Bài mẫu ─────────────

    private void Templates_Click(object sender, RoutedEventArgs e)
    {
        if (!_grading.Save()) return;
        if (_templatesPanel is null)
        {
            _templatesPanel = new TemplatesPanel(_templates, _host);
            _templatesPanel.Used += UseTemplate;
            _templatesPanel.CloseRequested += () => ShowAssignment(_currentId);
            TemplatesHost.Content = _templatesPanel;
        }
        (_composing, _browsing) = (false, true);
        _templatesPanel.Refresh();
        RefreshAll();
    }

    private void UseTemplate(TemplateEntry entry)
    {
        if (!PutAside()) return;
        var t = entry.Template;
        var content = new AssignmentDraft(StreamIds.New(), DateTimeOffset.UtcNow, t.Title, null, null, t.Instructions, entry.Files.Select(f => new DraftFile(f.Path, f.Name)).ToList(),
            t.DueMinutes is null ? DueKinds.None : DueKinds.After, t.DueMinutes, null, false, t.MaxSubmitMB, t.Title);
        _browsing = false;
        OpenComposer(new AssignmentComposer(_book, _drafts, _templates, _host, content, "Soạn bài từ bài mẫu"));
    }

    private async void SaveTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        if (_book.FilePaths(record) is not { } paths)
        {
            FluentMessageBox.Show(OwnerWindow, "Không còn bản chép file kèm của bài này. Hãy nhân bản bài, thêm lại file rồi cất từ form soạn.", "Cất thành bài mẫu", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var school = _host.Classes().FirstOrDefault(c => c.Id == record.ClassId);
        var content = AssignmentTemplateLibrary.ContentOf(record, record.Args.Title, school?.Grade, school?.Subject);
        if (await TemplateDialogs.SaveAsync(OwnerWindow, _templates, _host.Classes(), content, paths.Zip(record.Args.Files, (p, f) => (p, f.Name)).ToList()) is { } saved) Note($"Đã cất bài mẫu \"{saved}\".");
    }
}
