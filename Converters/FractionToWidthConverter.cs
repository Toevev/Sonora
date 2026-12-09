using System.Globalization;
using System.Windows.Data;

namespace Sonora.Converters;

/// <summary>
/// 把「0~1 的比例 + 容器实际宽度」换算成像素宽度，
/// 用于在不引入 ProgressBar 模板的前提下绘制细进度条。
/// </summary>
public sealed class FractionToWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2)
        {
            return 0d;
        }

        if (values[0] is not double fraction || values[1] is not double totalWidth)
        {
            return 0d;
        }

        if (!double.IsFinite(fraction) || !double.IsFinite(totalWidth) || totalWidth <= 0)
        {
            return 0d;
        }

        return Math.Clamp(fraction, 0d, 1d) * totalWidth;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
