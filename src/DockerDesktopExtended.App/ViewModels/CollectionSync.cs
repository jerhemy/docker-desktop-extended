using System.Collections.ObjectModel;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>
/// Updates observable collections in place rather than replacing them, so grids keep
/// their selection, scroll position and sort, and row view models keep their state.
/// </summary>
internal static class CollectionSync
{
    /// <summary>Make <paramref name="target"/> mirror <paramref name="latest"/>, matched by key.</summary>
    public static void ByKey<TVm, TModel, TKey>(
        ObservableCollection<TVm> target,
        IEnumerable<TModel> latest,
        Func<TVm, TKey> vmKey,
        Func<TModel, TKey> modelKey,
        Func<TModel, TVm> create,
        Action<TVm, TModel> update) where TKey : notnull
    {
        var existing = target.ToDictionary(vmKey);
        var keep = new HashSet<TKey>();

        foreach (var model in latest)
        {
            var key = modelKey(model);
            if (!keep.Add(key)) continue; // engine returned a duplicate; ignore it
            if (existing.TryGetValue(key, out var vm)) update(vm, model);
            else target.Add(create(model));
        }

        for (var i = target.Count - 1; i >= 0; i--)
            if (!keep.Contains(vmKey(target[i])))
                target.RemoveAt(i);
    }

    /// <summary>Mutate <paramref name="target"/> into <paramref name="desired"/> (same instances, new order).</summary>
    public static void InPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> desired) where T : class
    {
        var wanted = new HashSet<T>(desired, ReferenceEqualityComparer.Instance as IEqualityComparer<T>);
        for (var i = target.Count - 1; i >= 0; i--)
            if (!wanted.Contains(target[i])) target.RemoveAt(i);

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            var at = IndexOfReference(target, desired[i]);
            // Remove + insert rather than Move: the DataGrid's collection view doesn't apply
            // Move notifications, so a moved row would stay where it was on screen.
            if (at >= 0) target.RemoveAt(at);
            target.Insert(i, desired[i]);
        }
    }

    private static int IndexOfReference<T>(ObservableCollection<T> list, T item) where T : class
    {
        for (var i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], item)) return i;
        return -1;
    }
}
