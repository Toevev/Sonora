using Sonora.Models;

namespace Sonora.Services;

/// <summary>
/// 主窗口 / 迷你条 / 托盘隐藏、简报展示与程序退出的统一控制接口。
/// ViewModel 只依赖该接口，不直接引用 Window，便于解耦与自测。
/// </summary>
public interface IWindowModeController
{
    bool IsMiniMode { get; }

    void EnterMiniMode();

    void ExitMiniMode();

    void ShowMainWindow();

    void HideToTray();

    void ShowSessionSummary(SessionReport report, bool isPreview = false);

    void RequestExit();
}
