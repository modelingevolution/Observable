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
    // GetProperty("Id") would throw AmbiguousMatchException.
    private static PropertyInfo? FindId(Type type)
    {
        for (var declaring = type; declaring is not null; declaring = declaring.BaseType)
        {
            var id = declaring.GetProperty("Id", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (id?.GetMethod is { IsPublic: true } && id.GetIndexParameters().Length == 0)
                return id;
        }
        return null;
    }
}
