namespace Sonora.ViewModels;

/// <summary>
/// 主窗口底部胶囊导航对应的页面标识。
/// 后续新增功能页时在此追加枚举项，并在 MainWindow 页面宿主与导航栏中注册对应项。
/// </summary>
public enum AppPage
{
    /// <summary>首页：品牌艺术字、主监测卡片、声波动画与核心操作按钮。</summary>
    Home = 0,

    /// <summary>设置页：麦克风、低音量灵敏度、窗口与提示、维护（预留早读定时计划分组）。</summary>
    Settings = 1,

    /// <summary>关于页：品牌矢量标识、版本与开发者信息、配置文件路径。</summary>
    About = 2,
}
