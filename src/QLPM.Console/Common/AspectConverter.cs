using System.Globalization;
using System.Windows.Data;

namespace QLPM.Console.Common;

/// <summary>Chiều cao ô ảnh = chiều rộng × 9/16.</summary>
public sealed class AspectConverter : IValueConverter
{
    public static readonly AspectConverter Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double w && w > 0 ? w * 9 / 16 : 120.0;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
