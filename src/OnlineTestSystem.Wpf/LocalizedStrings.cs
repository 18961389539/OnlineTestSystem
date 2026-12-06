using System.ComponentModel;

namespace OnlineTestSystem.Wpf;

/// <summary>
/// 供 DataGridColumn 等“不在可视化树中”的元素绑定的语言代理。
/// DataGridColumn 上的 DynamicResource 在运行时切换语言时不会重新求值，
/// 表头统一绑定此索引器，语言切换后调用 <see cref="Refresh"/> 触发全部表头刷新。
/// </summary>
public sealed class LocalizedStrings : INotifyPropertyChanged
{
    /// <summary>XAML 通过 x:Static 直接引用；不依赖 App.xaml 资源，单元测试加载页面时同样可用。</summary>
    public static LocalizedStrings Instance { get; } = new();

    public string this[string key] => Loc.T(key, key);

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
}
