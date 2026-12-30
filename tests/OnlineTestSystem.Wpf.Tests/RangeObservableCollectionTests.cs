using System.Collections.Specialized;
using OnlineTestSystem.Wpf.Collections;

namespace OnlineTestSystem.Wpf.Tests;

public class RangeObservableCollectionTests
{
    [Fact]
    public void AddRange_RaisesSingleResetNotification()
    {
        var collection = new RangeObservableCollection<int>();
        var events = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => events.Add(e.Action);

        collection.AddRange(Enumerable.Range(0, 5000));

        Assert.Equal(5000, collection.Count);
        Assert.Equal(Enumerable.Range(0, 5000), collection);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Reset }, events);
    }

    [Fact]
    public void ReplaceAll_RaisesSingleResetNotification()
    {
        var collection = new RangeObservableCollection<int> { 1, 2, 3 };
        var events = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => events.Add(e.Action);

        collection.ReplaceAll(new[] { 9, 8 });

        Assert.Equal(new[] { 9, 8 }, collection);
        Assert.Equal(new[] { NotifyCollectionChangedAction.Reset }, events);
    }

    [Fact]
    public void AddRange_EmptyBatch_DoesNotNotify()
    {
        var collection = new RangeObservableCollection<int>();
        int raised = 0;
        collection.CollectionChanged += (_, _) => raised++;

        collection.AddRange(Array.Empty<int>());

        Assert.Equal(0, raised);
        Assert.Empty(collection);
    }
}
