﻿using System;
using System.Reflection;

namespace GameInterface.AutoSync;

/// <summary>
/// Adds fields and properties for AutoSync to keep the same on every machine. When the server changes one, the new
/// value is sent to every client.
/// </summary>
/// <remarks>
/// AutoSync finds the changed object on each client by its co-op id. Game objects already have one, and an addon's own
/// classes get one from a <see cref="Coop.Api.CoopObjectRegistry{T}"/>.
/// </remarks>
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

    /// <summary>Syncs a property whenever its setter runs.</summary>
    /// <param name="property">The property to sync. It needs a setter.</param>
    /// <param name="debug">Logs every change, to help track down a sync problem.</param>
    /// <param name="coalesce">
    /// Sends only the latest value once per server tick. Use it for a value that changes often where only the latest one
    /// matters. Co-op uses coalescing for <c>Hero.Gold</c> as an example.
    /// </param>
    void AddProperty(PropertyInfo property, bool debug = false, bool coalesce = false);

    /// <summary>Also syncs the fields a method in another class sets on <paramref name="type"/>.</summary>
    /// <param name="type">The class whose synced fields the method sets.</param>
    /// <param name="method">The method that sets them.</param>
    /// <returns>False when the method was already added.</returns>
    bool AddTargetMethod(Type type, MethodInfo method);
}
