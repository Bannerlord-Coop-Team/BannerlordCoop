using System;
using System.Linq.Expressions;
using System.Reflection;

namespace Coop.Api.AutoSync;

/// <summary>
/// Adds fields and properties for AutoSync to keep the same on every machine. When the server changes one, the new
/// value is sent to every client.
/// </summary>
/// <remarks>
/// <para>
/// AutoSync finds the changed object on each client by its co-op id. Game objects already have one, and an addon's own
/// classes get one from a <see cref="Coop.Api.CoopObjectRegistry{T}"/>.
/// </para>
/// <para>
/// A member can hold a value protobuf can serialize, such as a number, string, enum or struct, an object with a co-op
/// id, or an array, <c>List</c>, <c>MBList</c>, <c>Queue</c> or <c>Dictionary</c> of those. Adding a member of another
/// type throws a <see cref="NotSupportedException"/>. So does a class that is generic, has no namespace or has the same
/// name as another synced class.
/// </para>
/// <para>
/// Prefer a property: it syncs wherever its setter runs, while a field syncs only when its own class sets it. Mark the
/// setter <c>[MethodImpl(MethodImplOptions.NoInlining)]</c>, because a Release build inlines a short setter into its
/// callers, which skips AutoSync's patch and leaves the clients behind.
/// </para>
/// </remarks>
// Each overload takes a different first parameter, so the optional parameters can't make a call ambiguous.
#pragma warning disable RS0026
public interface IAutoSyncRegistry
{
    /// <summary>
    /// Syncs a field whenever a method of its own class sets it. If a method in another class sets it, add that method
    /// with <see cref="AddTargetMethod"/> too.
    /// </summary>
    /// <param name="field">The field to sync.</param>
    /// <param name="debug">Logs every change, to help track down a sync problem.</param>
    /// <param name="coalesce">
    /// Sends only the latest value once per server tick. Use it for a value that changes often where only the latest one
    /// matters. Co-op uses coalescing for <c>HeroDeveloper._totalXp</c> as an example.
    /// </param>
    void AddField(FieldInfo field, bool debug = false, bool coalesce = false);

    /// <summary>Syncs the field of <typeparamref name="T"/> with this name, which may be private.</summary>
    /// <inheritdoc cref="AddField(FieldInfo, bool, bool)"/>
    /// <exception cref="MissingFieldException"><typeparamref name="T"/> has no field with this name.</exception>
    void AddField<T>(string name, bool debug = false, bool coalesce = false);

    /// <summary>Syncs the field the expression reads, like <c>(Board board) =&gt; board.total</c>.</summary>
    /// <inheritdoc cref="AddField(FieldInfo, bool, bool)"/>
    /// <exception cref="ArgumentException">The expression doesn't read a field of its parameter.</exception>
    void AddField<T, TValue>(Expression<Func<T, TValue>> field, bool debug = false, bool coalesce = false);

    /// <summary>Syncs a property whenever its setter runs.</summary>
    /// <param name="property">The property to sync. It needs a setter.</param>
    /// <param name="debug">Logs every change, to help track down a sync problem.</param>
    /// <param name="coalesce">
    /// Sends only the latest value once per server tick. Use it for a value that changes often where only the latest one
    /// matters. Co-op uses coalescing for <c>Hero.Gold</c> as an example.
    /// </param>
    void AddProperty(PropertyInfo property, bool debug = false, bool coalesce = false);

    /// <summary>Syncs the property of <typeparamref name="T"/> with this name, which may be private.</summary>
    /// <inheritdoc cref="AddProperty(PropertyInfo, bool, bool)"/>
    /// <exception cref="MissingMemberException"><typeparamref name="T"/> has no property with this name.</exception>
    /// <exception cref="ArgumentException">The property has no setter.</exception>
    void AddProperty<T>(string name, bool debug = false, bool coalesce = false);

    /// <summary>Syncs the property the expression reads, like <c>(Board board) =&gt; board.Total</c>.</summary>
    /// <inheritdoc cref="AddProperty(PropertyInfo, bool, bool)"/>
    /// <exception cref="ArgumentException">
    /// The expression doesn't read a property of its parameter, or the property has no setter.
    /// </exception>
    void AddProperty<T, TValue>(Expression<Func<T, TValue>> property, bool debug = false, bool coalesce = false);

    /// <summary>Also syncs the fields a method in another class sets on <paramref name="type"/>.</summary>
    /// <param name="type">The class whose synced fields the method sets.</param>
    /// <param name="method">The method that sets them.</param>
    /// <returns>False when the method was already added.</returns>
    bool AddTargetMethod(Type type, MethodInfo method);
}
#pragma warning restore RS0026
