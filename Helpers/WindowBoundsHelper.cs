using System.Windows;

namespace Sonora.Helpers;

/// <summary>
/// 窗口屏幕边界校验与迷你条顶部吸附工具（基于 WPF 逻辑像素 / DIP）。
/// 统一按 <see cref="SystemParameters.WorkArea"/> 计算，防止跨分辨率、高 DPI 缩放或外接投影切换时窗口移出屏幕。
/// </summary>
public static class WindowBoundsHelper
{
    public const double DefaultInset = 8;
    public const double DefaultMiniTopSnapThreshold = 48;
    public const double DefaultMiniTopSnapOffset = 8;
    public const double DefaultMiniVisualMargin = 10;
    public const double DefaultSummaryOffset = 16;
    public const double DefaultSummaryVisualMargin = 12;

    /// <summary>
    /// 把窗口位置夹紧到指定工作区内，保证窗口可视区域完全可见。
    /// </summary>
    /// <param name="left">当前窗口 Left。</param>
    /// <param name="top">当前窗口 Top。</param>
    /// <param name="width">窗口总宽度。</param>
    /// <param name="height">窗口总高度。</param>
    /// <param name="workArea">当前屏幕工作区（通常为 <see cref="SystemParameters.WorkArea"/>）。</param>
    /// <param name="inset">可视边缘距工作区边界的最小安全内边距。</param>
    /// <param name="visualMargin">窗口透明阴影留白（例如迷你条外层 Border 的 Margin）。</param>
    public static (double Left, double Top) ClampToWorkArea(
        double left,
        double top,
        double width,
        double height,
        Rect workArea,
        double inset = DefaultInset,
        double visualMargin = 0)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return (double.IsFinite(left) ? left : 0, double.IsFinite(top) ? top : 0);
        }

        var safeWidth = double.IsFinite(width) && width > 0 ? width : 0;
        var safeHeight = double.IsFinite(height) && height > 0 ? height : 0;
        var safeInset = Math.Max(0, inset);
        var safeMargin = Math.Max(0, visualMargin);

        var minLeft = workArea.Left + safeInset - safeMargin;
        var maxLeft = workArea.Right - safeInset - (safeWidth - safeMargin);
        double clampedLeft;
        if (!double.IsFinite(left))
        {
            clampedLeft = workArea.Left + ((workArea.Width - safeWidth) / 2.0);
        }
        else if (minLeft > maxLeft)
        {
            clampedLeft = workArea.Left + ((workArea.Width - safeWidth) / 2.0);
        }
        else
        {
            clampedLeft = Math.Clamp(left, minLeft, maxLeft);
        }

        var minTop = workArea.Top + safeInset - safeMargin;
        var maxTop = workArea.Bottom - safeInset - (safeHeight - safeMargin);
        double clampedTop;
        if (!double.IsFinite(top))
        {
            clampedTop = minTop;
        }
        else if (minTop > maxTop)
        {
            clampedTop = minTop;
        }
        else
        {
            clampedTop = Math.Clamp(top, minTop, maxTop);
        }

        return (Math.Round(clampedLeft), Math.Round(clampedTop));
    }

    /// <summary>计算迷你条默认停靠位置：当前工作区顶部正中。</summary>
    public static (double Left, double Top) GetMiniDefaultPosition(
        double width,
        double height,
        Rect workArea,
        double topOffset = DefaultMiniTopSnapOffset,
        double inset = DefaultInset,
        double visualMargin = DefaultMiniVisualMargin)
    {
        var defaultLeft = workArea.Left + ((workArea.Width - width) / 2.0);
        var defaultTop = workArea.Top + topOffset - visualMargin;
        return ClampToWorkArea(defaultLeft, defaultTop, width, height, workArea, inset, visualMargin);
    }

    /// <summary>
    /// 迷你条拖动后处理：靠近工作区顶部边缘时自动吸附，并将整个可见卡片严格夹紧在工作区内。
    /// </summary>
    public static (double Left, double Top) SnapMiniToTopAndClamp(
        double left,
        double top,
        double width,
        double height,
        Rect workArea,
        double snapThreshold = DefaultMiniTopSnapThreshold,
        double topOffset = DefaultMiniTopSnapOffset,
        double inset = DefaultInset,
        double visualMargin = DefaultMiniVisualMargin)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top))
        {
            return GetMiniDefaultPosition(width, height, workArea, topOffset, inset, visualMargin);
        }

        var visualTop = top + visualMargin;
        if (visualTop - workArea.Top < snapThreshold)
        {
            top = workArea.Top + topOffset - visualMargin;
        }

        return ClampToWorkArea(left, top, width, height, workArea, inset, visualMargin);
    }

    /// <summary>
    /// 解析迷你条在启动或切换模式时的安全位置：
    /// 若保存坐标的可视中心仍位于当前工作区内，则沿用并做顶部吸附与边界夹紧；
    /// 若跨分辨率/高缩放导致保存坐标已离开当前工作区，则回退至顶部正中。
    /// </summary>
    public static (double Left, double Top) ResolveMiniPosition(
        (double Left, double Top)? saved,
        double width,
        double height,
        Rect workArea,
        double snapThreshold = DefaultMiniTopSnapThreshold,
        double topOffset = DefaultMiniTopSnapOffset,
        double inset = DefaultInset,
        double visualMargin = DefaultMiniVisualMargin)
    {
        if (saved is not { } pos || !double.IsFinite(pos.Left) || !double.IsFinite(pos.Top))
        {
            return GetMiniDefaultPosition(width, height, workArea, topOffset, inset, visualMargin);
        }

        var centerX = pos.Left + (width / 2.0);
        var centerY = pos.Top + (height / 2.0);
        var centerInWorkArea = centerX >= workArea.Left
                               && centerX <= workArea.Right
                               && centerY >= workArea.Top
                               && centerY <= workArea.Bottom;

        if (!centerInWorkArea)
        {
            return GetMiniDefaultPosition(width, height, workArea, topOffset, inset, visualMargin);
        }

        return SnapMiniToTopAndClamp(pos.Left, pos.Top, width, height, workArea, snapThreshold, topOffset, inset, visualMargin);
    }

    /// <summary>
    /// 计算早读统计简报浮窗位置：默认停靠在当前工作区右上角（避开顶部正中的迷你条），并夹紧到安全区域内。
    /// </summary>
    public static (double Left, double Top) GetSummaryPosition(
        double width,
        double height,
        Rect workArea,
        double rightOffset = DefaultSummaryOffset,
        double topOffset = DefaultSummaryOffset,
        double inset = DefaultInset,
        double visualMargin = DefaultSummaryVisualMargin)
    {
        var targetLeft = workArea.Right - rightOffset - (width - visualMargin);
        var targetTop = workArea.Top + topOffset - visualMargin;
        return ClampToWorkArea(targetLeft, targetTop, width, height, workArea, inset, visualMargin);
    }
}
