using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Sonora.Models;

namespace Sonora.Converters;

/// <summary>
/// 计算阈值标签相对于音量条轨道的水平偏移量，使其中心对齐阈值刻度线，
/// 并严格夹紧在左右边界内（可选预留两端刻度文字边距），避免阈值接近 20 dB 或 120 dB 时裁切或重叠。
/// <para>
/// 输入绑定顺序：<c>[0] Threshold (double)</c>、<c>[1] TrackWidth (double)</c>、<c>[2] LabelWidth (double)</c>；
/// 可选 <c>[3] MinDb</c>、<c>[4] MaxDb</c>（默认使用 <see cref="AppConfig.MinLevelDb"/> / <see cref="AppConfig.MaxLevelDb"/>）。
/// <c>ConverterParameter</c> 可传入数值字符串作为左右安全边距（DIP，默认 0）。
/// </para>
/// </summary>
public sealed class ThresholdOffsetConverter : IMultiValueConverter
{
    private const double MeterEndRadius = 11.0;

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var left = ComputeLeftOffset(values, parameter);
        return targetType == typeof(Thickness)
            ? new Thickness(left, 0, 0, 0)
            : left;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    internal static double ComputeLeftOffset(object[] values, object? parameter)
    {
        if (values.Length < 3)
        {
            return 0d;
        }

        if (values[0] is not double threshold
            || values[1] is not double trackWidth
            || values[2] is not double labelWidth)
        {
            return 0d;
        }

        if (!double.IsFinite(threshold)
            || !double.IsFinite(trackWidth)
            || !double.IsFinite(labelWidth)
            || trackWidth <= 0)
        {
            return 0d;
        }

        var min = values.Length >= 4 && values[3] is double vMin && double.IsFinite(vMin)
            ? vMin
            : AppConfig.MinLevelDb;

        var max = values.Length >= 5 && values[4] is double vMax && double.IsFinite(vMax)
            ? vMax
            : AppConfig.MaxLevelDb;

        if (max <= min)
        {
            max = min + 1;
        }

        // 与 LevelMeter 内部阈值刻度线坐标保持一致
        var effectiveRadius = Math.Min(MeterEndRadius, trackWidth / 2.0);
        var ratio = Math.Clamp((threshold - min) / (max - min), 0d, 1d);
        var tickX = Math.Clamp(ratio * trackWidth, effectiveRadius, Math.Max(effectiveRadius, trackWidth - effectiveRadius));

        var maxLeft = Math.Max(0d, trackWidth - Math.Max(0d, labelWidth));
        var requestedEdgePad = 0d;
        if (parameter is double d && double.IsFinite(d))
        {
            requestedEdgePad = Math.Max(0d, d);
        }
        else if (parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed))
        {
            requestedEdgePad = Math.Max(0d, parsed);
        }

        // 安全边距不得超过可用区间的一半，确保小宽度下仍严格落在 [0, maxLeft]
        var edgePad = Math.Min(requestedEdgePad, maxLeft / 2.0);
        var rawLeft = tickX - (labelWidth / 2.0);
        return Math.Clamp(rawLeft, edgePad, maxLeft - edgePad);
    }
}
