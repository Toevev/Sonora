using System.Globalization;
using System.Windows.Data;

namespace Sonora.Converters;

/// <summary>
/// 枚举与布尔值的双向转换器，用于把底部胶囊导航的 <c>RadioButton.IsChecked</c> 绑定到当前页面枚举。
/// </summary>
public sealed class EnumToBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null || parameter is null)
        {
            return false;
        }

        if (value.GetType() == parameter.GetType())
        {
            return value.Equals(parameter);
        }

        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not true || parameter is null)
        {
            return Binding.DoNothing;
        }

        if (targetType.IsEnum)
        {
            if (parameter.GetType() == targetType)
            {
                return parameter;
            }

            if (parameter is string text && Enum.TryParse(targetType, text, ignoreCase: true, out var parsed))
            {
                return parsed;
            }
        }

        return parameter;
    }
}
