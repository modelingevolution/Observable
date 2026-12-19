using System.Linq.Expressions;
using System.Reflection;

namespace ModelingEvolution.Observable.Blazor;

/// <summary>
/// The identity of an item by convention: its public instance property named <c>Id</c>
/// (owner 2026-12-19: "I'd use duck-typing - "Id""). Found once per item type; a row reads it
/// through a compiled getter, with no reflection and no lookup per call.
/// </summary>
internal static class ItemId<TItem>
{
    /// <summary>
    /// Reads the item's <c>Id</c> (null for a null item), or is null when <typeparamref name="TItem"/>
    /// has no <c>Id</c>.
    /// </summary>
    public static readonly Func<TItem, object?>? Get = CompileGetter();

    private static Func<TItem, object?>? CompileGetter()
    {
        var id = FindId(typeof(TItem));
        if (id is null) return null;

        var item = Expression.Parameter(typeof(TItem), "item");
        Expression read = Expression.Convert(Expression.Property(item, id), typeof(object));
        if (!typeof(TItem).IsValueType)
            read = Expression.Condition(
                Expression.ReferenceEqual(item, Expression.Constant(null, typeof(TItem))),
                Expression.Constant(null, typeof(object)),
                read);
        return Expression.Lambda<Func<TItem, object?>>(read, item).Compile();
    }

    // The most-derived declaration: a type that hides an inherited Id with `new` declares two, and
    // GetProperty("Id") would throw AmbiguousMatchException. An interface inherits nothing through
    // BaseType, so its parent interfaces are searched after it; when two of them declare an Id, item.Id
    // is ambiguous (as in C#) and there is none. An Id counts only when it can be read and boxed into a
    // key: a public getter, not returned by reference, not a ref struct.
    private static PropertyInfo? FindId(Type type)
    {
        const BindingFlags declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        PropertyInfo? id = null;
        for (var declaring = type; declaring is not null && id is null; declaring = declaring.BaseType)
            id = declaring.GetProperty("Id", declared);
        if (id is null && type.IsInterface)
        {
            var inherited = type.GetInterfaces().Select(parent => parent.GetProperty("Id", declared)).OfType<PropertyInfo>().ToList();
            id = inherited.Count == 1 ? inherited[0] : null;
        }
        return id is { GetMethod.IsPublic: true, PropertyType: { IsByRef: false, IsByRefLike: false } } ? id : null;
    }
}
