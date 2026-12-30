using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace OnlineTestSystem.Wpf.Collections;

/// <summary>
/// 支持批量追加与整表替换的 <see cref="ObservableCollection{T}"/>。
/// AddRange / ReplaceAll 都只发一次 Reset 通知：
/// 逐条 Add 会让绑定列表（DataGrid / 过滤视图）对每行都做一次 CollectionChanged 处理，
/// 5000 行就是 5000 次刷新；合并成一次 Reset 后视图只重算一次。
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    /// <summary>批量追加一组元素，只触发一次 Reset 通知。</summary>
    public void AddRange(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var batch = items as IList<T> ?? items.ToList();
        if (batch.Count == 0) return;

        foreach (var item in batch) Items.Add(item);
        RaiseReset();
    }

    /// <summary>用新集合整体替换现有内容，只触发一次 Reset 通知。</summary>
    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var batch = items as IList<T> ?? items.ToList();

        Items.Clear();
        foreach (var item in batch) Items.Add(item);
        RaiseReset();
    }

    private void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
