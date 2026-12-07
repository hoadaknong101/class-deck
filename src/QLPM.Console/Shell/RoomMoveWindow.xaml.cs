using System.Windows;
using QLPM.Core.Config;

namespace QLPM.Console.Shell;

public partial class RoomMoveWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly string _current;

    public RoomMoveWindow(IReadOnlyList<string> machines, string currentRoom)
    {
        InitializeComponent();
        _current = currentRoom;
        MachinesText.Text = machines.Count <= 4
            ? $"Chuyển {string.Join(", ", machines)} khỏi phòng {currentRoom}"
            : $"Chuyển {machines.Count} máy ({string.Join(", ", machines.Take(3))}…) khỏi phòng {currentRoom}";
        foreach (var r in StartWindow.SavedRooms(currentRoom).Where(r => !string.Equals(r, currentRoom, StringComparison.OrdinalIgnoreCase)))
            RoomBox.Items.Add(r);
        Loaded += (_, _) => RoomBox.Focus();
    }

    public string? Result { get; private set; }

    private void Move_Click(object sender, RoutedEventArgs e)
    {
        string room = RoomBox.Text.Trim();
        if (!StudentConfig.IsValidRoomId(room))
        {
            ErrorText.Text = "Tên phòng chỉ gồm chữ không dấu, số, gạch ngang hoặc gạch dưới (tối đa 32 ký tự).";
            return;
        }
        if (string.Equals(room, _current, StringComparison.OrdinalIgnoreCase))
        {
            ErrorText.Text = "Máy đang ở phòng này rồi.";
            return;
        }
        Result = room;
        DialogResult = true;
    }
}
