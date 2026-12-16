using GameInterface.AutoSync.Builders;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using Coop.Api.AutoSync;

namespace GameInterface.AutoSync;

public class AutoSyncRegistry : IAutoSyncRegistry
{
    public readonly Dictionary<Type, AutoSyncRegistryItem> Registrations = new Dictionary<Type, AutoSyncRegistryItem>();

    public readonly Dictionary<Type, AutoSyncRegistrySerializer> Serializers = new Dictionary<Type, AutoSyncRegistrySerializer>();
    public readonly AutoSyncRegistrySerializer DefaultSerializer = new AutoSyncRegistrySerializer
    {
        Serialize = AccessTools.Method(typeof(RawSerializer), nameof(RawSerializer.Serialize)),
        Deserialize = AccessTools.Method(typeof(RawSerializer), nameof(RawSerializer.Deserialize))
    };
    
    public readonly List<Action<object, object>> ReadonlySetters = new List<Action<object, object>>();

    public void AddField(
        FieldInfo field,
        bool debug = false,
        bool coalesce = false,
        bool suppressClientDiagnosticWhenUnregistered = false)
    {
        if (field == null) throw new ArgumentNullException(nameof(field));

        if (!AddMember(field.DeclaringType, field, debug, coalesce, suppressClientDiagnosticWhenUnregistered)) throw new ArgumentException($"{nameof(AutoSyncBuilder)} Field: {field.Name} has already been registered as a synced field");
    }

    public void AddProperty(PropertyInfo property, bool debug = false, bool coalesce = false)
    {
        if (property == null) throw new ArgumentNullException(nameof(property));

        // only prevent properties from being added if they are no collection like type
        if (property.CanWrite == false) throw new ArgumentException($"{nameof(AutoSyncBuilder)} Property: {property.Name} does not have a set method");

        if (!AddMember(property.DeclaringType, property, debug, coalesce, false)) throw new ArgumentException($"{nameof(AutoSyncBuilder)} Property: {property.Name} has already been registered as a synced property");
    }

    public void AddField<T>(string name, bool debug = false, bool coalesce = false)
    {
        var field = AccessTools.Field(typeof(T), name);
        if (field == null) throw new MissingFieldException(typeof(T).FullName, name);

        AddField(field, debug, coalesce);
    }

    public void AddField<T, TValue>(Expression<Func<T, TValue>> field, bool debug = false, bool coalesce = false)
    {
        AddField(GetMember<FieldInfo>(field, nameof(field)), debug, coalesce);
    }

    public void AddProperty<T>(string name, bool debug = false, bool coalesce = false)
    {
        var property = AccessTools.Property(typeof(T), name);
        if (property == null) throw new MissingMemberException(typeof(T).FullName, name);

        AddProperty(property, debug, coalesce);
    }

    public void AddProperty<T, TValue>(Expression<Func<T, TValue>> property, bool debug = false, bool coalesce = false)
    {
        AddProperty(GetMember<PropertyInfo>(property, nameof(property)), debug, coalesce);
    }

    // The parameter name doubles as the member kind in the message, because the callers' parameters are field and property.
    private static TMember GetMember<TMember>(LambdaExpression expression, string parameterName) where TMember : MemberInfo
    {
        var parameter = expression.Parameters[0];
        if (expression.Body is MemberExpression { Member: TMember member } body
            && body.Expression == parameter)
            return member;

        throw new ArgumentException(
            $"{expression} doesn't read a {parameterName} of {parameter.Type.FullName}. Write it like ({parameter.Type.Name} x) => x.Member.",
            parameterName);
    }

    void IAutoSyncRegistry.AddField(FieldInfo field, bool debug, bool coalesce) => AddField(field, debug, coalesce);

    bool IAutoSyncRegistry.AddTargetMethod(Type type, MethodInfo method) => AddTargetMethod(type, method);

    public bool AddTargetMethod(Type type, MethodInfo methodInfo, string patchCategory = null)
    {

        if (!Registrations.ContainsKey(type))
        {
            Registrations.Add(type, new AutoSyncRegistryItem());
        }

        if (Registrations[type].ContainsTargetMethod(methodInfo))
            return false;

        Registrations[type].AddTargetMethod(methodInfo, patchCategory);

        return true;
    }

    /// <summary>
    /// Add CustomSerializers for AutoSync
    /// </summary>
    /// <typeparam name="TargetType"></typeparam>
    /// <param name="serialize"></param>
    /// <param name="deserialize"></param>
    public void AddSerializer<TargetType>(Func<TargetType, byte[]> serialize, Func<byte[], TargetType, TargetType> deserialize)
    {
        AutoSyncRegistrySerializer serializer = new AutoSyncRegistrySerializer
        {
            Serialize = serialize.GetMethodInfo(),
            Deserialize = deserialize.GetMethodInfo()
        };
        Serializers.Add(typeof(TargetType), serializer);
    }

    public int AddReadOnlySetter(Action<object, object> accessor)
    {
        ReadonlySetters.Add(accessor);

        return ReadonlySetters.Count - 1;
    }

    private bool AddMember(
        Type type,
        MemberInfo memberInfo,
        bool debug,
        bool coalesce,
        bool suppressClientDiagnosticWhenUnregistered)
    {
        if (memberInfo is not FieldInfo && memberInfo is not PropertyInfo)
            return false;

        if (!Registrations.ContainsKey(type))
        {
            Registrations.Add(type, new AutoSyncRegistryItem());
        }
        if(memberInfo is FieldInfo fieldInfo)
        {
            if (Registrations[type].Contains(fieldInfo))
                return false;

            Registrations[type].AddField(fieldInfo, debug, coalesce, suppressClientDiagnosticWhenUnregistered);
        }
        else if (memberInfo is PropertyInfo propertyInfo)
        {
            if (Registrations[type].Contains(propertyInfo))
                return false;

            Registrations[type].AddProperty(propertyInfo, debug, coalesce);
        }
        else
            throw new NotSupportedException($"Unsupported MemberInfo Type: {memberInfo.MemberType}");

        return true;
    }
}
