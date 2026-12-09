using System.Windows;
using Wpf.Ui.Controls;

namespace Sonora.Helpers;

/// <summary>
/// 底部胶囊导航项的附加属性，用于在 <c>SonoraNavItemStyle</c> 模板中声明式传入图标。
/// </summary>
public static class NavItem
{
    public static readonly DependencyProperty SymbolProperty = DependencyProperty.RegisterAttached(
        "Symbol",
        typeof(SymbolRegular),
        typeof(NavItem),
        new PropertyMetadata(SymbolRegular.Home24));

    public static SymbolRegular GetSymbol(DependencyObject obj)
        => (SymbolRegular)obj.GetValue(SymbolProperty);

    public static void SetSymbol(DependencyObject obj, SymbolRegular value)
        => obj.SetValue(SymbolProperty, value);
}
