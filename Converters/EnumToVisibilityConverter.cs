using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Sonora.Converters;

/// <summary>
/// 枚举到 <see cref="Visibility"/> 的转换器：当绑定值等于 <c>ConverterParameter</c> 时显示，否则折叠。
/// </summary>
public sealed class EnumToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null || parameter is null)
        {
            return Visibility.Collapsed;
        }

        var matched = value.GetType() == parameter.GetType()
            ? value.Equals(parameter)
            : string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);

        return matched ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
