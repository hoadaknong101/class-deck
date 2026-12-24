using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Classes;

/// <summary>Hộp Lên lớp: chọn lớp của năm học cũ, sửa tên lớp mới, tạo một lần.</summary>
public partial class PromoteWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly ClassBook _book;
    private readonly IReadOnlyList<SchoolClass> _classes;
    private List<Row> _rows = [];

    public sealed class Row(PromotionItem item) : INotifyPropertyChanged
    {
        private bool _selected = item.Suggested;
        private string _newName = item.NewName;

        public SchoolClass Source => item.Source;
        public string OldName => item.Source.Name;
        public string Subject => item.Source.Subject;
        public int Students => item.Source.Students.Count;
        public string Note => item.Note ?? "";
        public string CheckName => $"Lên lớp {OldName}";
        public string NameBoxName => $"Tên lớp mới của lớp {OldName}";
        public bool Selected { get => _selected; set { _selected = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); } }
        public string NewName { get => _newName; set { _newName = value; PropertyChanged?.Invoke(this, new(nameof(NewName))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <param name="year">Năm học đang lọc ở trang, null là tự chọn.</param>
    public PromoteWindow(ClassBook book, string? year)
    {
        InitializeComponent();
        _book = book;
        _classes = book.Classes;
        foreach (var y in book.SchoolYears) YearBox.Items.Add(y);
        YearBox.SelectedItem = year ?? ClassPromotion.SuggestYear(_classes, DateTime.Now);
    }

    public string NewYear { get; private set; } = "";
    public int Created { get; private set; }

    private void Year_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (YearBox.SelectedItem is not string year) return;
        NewYear = ClassPromotion.NextYear(year);
        NewYearText.Text = $"sang năm học {NewYear}";
        _rows = ClassPromotion.Plan(_classes, year).Select(i => new Row(i)).ToList();
        foreach (var row in _rows) row.PropertyChanged += (_, _) => Update();
        Grid.ItemsSource = _rows;
        Update();
    }

    private void Update()
    {
        int count = _rows.Count(r => r.Selected);
        CreateButton.Content = $"Tạo {count} lớp";
        CreateButton.IsEnabled = count > 0;
        ShowError(null);
    }

    private void ShowError(string? error)
    {
        ErrorLine.Text = error ?? "";
        ErrorLine.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var classes = _rows.Where(r => r.Selected).Select(r => ClassPromotion.Promote(r.Source, r.NewName)).ToList();
        string? error;
        try { error = _book.AddClasses(classes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = "Không ghi được sổ lớp: " + ex.Message; }
        if (error is not null) { ShowError(error); return; }
        Created = classes.Count;
        DialogResult = true;
    }
}
