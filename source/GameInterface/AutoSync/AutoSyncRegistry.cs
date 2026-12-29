using GameInterface.AutoSync.Builders;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Coop.Api.AutoSync;
using GameInterface.Registry.Auto;
using ProtoBuf.Meta;
using TaleWorlds.Core;
using TaleWorlds.Library;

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

    private readonly IAutoRegistryFactory autoRegistryFactory;

    // Removes each member and target method AddAddonMembers added so far, newest first. Null outside of it.
    private Stack<Action> undoAdds;

    // Co-op's own members skip the addon-only checks, because they're added before co-op's protobuf surrogates.
    private bool addingAddonMembers;

    public AutoSyncRegistry(IAutoRegistryFactory autoRegistryFactory)
    {
        this.autoRegistryFactory = autoRegistryFactory;
    }

    /// <summary>
    /// Runs <paramref name="add"/> for a coop addon, with the checks only addon members get, and removes every member and
    /// target method it added when it throws, so an auto sync that fails halfway doesn't sync the half it added.
    /// </summary>
    public void AddAddonMembers(Action add)
    {
        undoAdds = new Stack<Action>();
        addingAddonMembers = true;
        try
        {
            add();
        }
        catch
        {
            while (undoAdds.Count > 0) undoAdds.Pop()();
            throw;
        }
        finally
        {
            undoAdds = null;
            addingAddonMembers = false;
        }
    }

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

    // The public overloads take an extra co-op-only parameter that the addon API leaves out.
    void IAutoSyncRegistry.AddField(FieldInfo field, bool debug, bool coalesce) => AddField(field, debug, coalesce);

    bool IAutoSyncRegistry.AddTargetMethod(Type type, MethodInfo method) => AddTargetMethod(type, method);

    /// <summary>Detour a synced field's writer before Harmony compiles any of its callers.</summary>
    internal void AddInlinableWriter(Type type, MethodInfo writer)
    {
        if (writer == null) throw new ArgumentNullException(nameof(writer));

        var writers = GetOrAddItem(type).InlinableWriters;
        if (writers.Add(writer))
            undoAdds?.Push(() => writers.Remove(writer));
    }

    public bool AddTargetMethod(Type type, MethodInfo methodInfo, string patchCategory = null)
    {
        if (methodInfo == null) throw new ArgumentNullException(nameof(methodInfo));
        // Only an addon's, because co-op's own would fail loudly on its first start, while an addon's would stop the session.
        string unsupportedReason = addingAddonMembers ? AutoSyncPatchBuilder.GetUnsupportedTargetReason(methodInfo) : null;
        if (unsupportedReason != null)
            throw new NotSupportedException($"AutoSync can't patch {methodInfo.DeclaringType}.{methodInfo.Name}, because {unsupportedReason}");

        var item = GetOrAddItem(type);
        if (item.ContainsTargetMethod(methodInfo))
            return false;

        item.AddTargetMethod(methodInfo, patchCategory);
        undoAdds?.Push(() => item.RemoveTargetMethod(methodInfo));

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
        ThrowIfMemberIsUnsupported(memberInfo);

        var item = GetOrAddItem(type);
        if(memberInfo is FieldInfo fieldInfo)
        {
            if (item.Contains(fieldInfo))
                return false;

            item.AddField(fieldInfo, debug, coalesce, suppressClientDiagnosticWhenUnregistered);
            undoAdds?.Push(() => item.Fields.RemoveWhere(added => added.Value == fieldInfo));
        }
        else if (memberInfo is PropertyInfo propertyInfo)
        {
            if (item.Contains(propertyInfo))
                return false;

            item.AddProperty(propertyInfo, debug, coalesce);
            undoAdds?.Push(() => item.Properties.RemoveWhere(added => added.Value == propertyInfo));
        }

        return true;
    }

    private AutoSyncRegistryItem GetOrAddItem(Type type)
    {
        if (!Registrations.TryGetValue(type, out var item))
        {
            ThrowIfClassIsUnsupported(type);

            item = new AutoSyncRegistryItem();
            Registrations.Add(type, item);
            undoAdds?.Push(() => Registrations.Remove(type));
        }

        return item;
    }

    // Every synced class compiles into one assembly, so a class it can't compile would stop co-op from starting.
    private void ThrowIfClassIsUnsupported(Type type)
    {
        if (type.IsGenericType) throw new NotSupportedException($"AutoSync can't sync {type}, because it's generic");
        // The generated handlers only take classes.
        if (type.IsValueType) throw new NotSupportedException($"AutoSync can't sync {type}, because it's a struct");
        if (type.Namespace == null) throw new NotSupportedException($"AutoSync can't sync {type}, because it has no namespace");

        // The generated handler is named after the class alone.
        var sameName = Registrations.Keys.FirstOrDefault(other => other.Name == type.Name);
        if (sameName != null)
            throw new NotSupportedException($"AutoSync can't sync {type}, because it already syncs {sameName}, which has the same class name");
    }

    private void ThrowIfMemberIsUnsupported(MemberInfo member)
    {
        var type = member switch
        {
            FieldInfo field => field.FieldType,
            PropertyInfo property => property.PropertyType,
            _ => throw new NotSupportedException($"Unsupported MemberInfo Type: {member.MemberType}"),
        };

        // The generated code reads and writes the member of one instance, and patches a property's setter.
        if (member is FieldInfo { IsStatic: true }) throw Unsupported("it's static");
        if (member is PropertyInfo synced)
        {
            if (synced.GetMethod == null) throw Unsupported("it has no getter");
            if (synced.SetMethod == null) throw Unsupported("it has no setter");
            if (synced.GetMethod.IsStatic) throw Unsupported("it's static");
            if (synced.GetIndexParameters().Length > 0) throw Unsupported("it's an indexer");
            if (synced.SetMethod.IsAbstract) throw Unsupported("its setter is abstract");
            if (synced.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Any(modifier => modifier.FullName == IsExternalInit))
                throw Unsupported("its setter is init-only");
        }

        if (type.IsArray && type.GetArrayRank() > 1) throw Unsupported("it has more than one dimension");
        if (type.IsGenericType && !AutoSyncPatchBuilder.IsSupportedGeneric(type.GetGenericTypeDefinition(), member is FieldInfo))
        {
            // Name drops the arity after the backtick, so List`1 reads as List.
            string supported = string.Join(", ", AutoSyncPatchBuilder.SupportedCollections.Select(collection => collection.Name.Split('`')[0]));
            throw Unsupported($"the only generic types it supports are {supported}");
        }

        foreach (var valueType in GetValueTypes(type))
        {
            if (valueType.IsArray || valueType.IsGenericType) throw Unsupported($"it holds another collection or generic type, {valueType}");
            if (valueType.Namespace == null) throw Unsupported($"{valueType} has no namespace");
            if (addingAddonMembers && valueType.IsValueType && !RuntimeTypeModel.Default.CanSerialize(valueType))
                throw Unsupported($"protobuf can't serialize the struct {valueType}, so it needs [ProtoContract]");
        }

        // An addon's registries are created before its auto syncs, so they count here. Co-op's own get this check when they build.
        if (addingAddonMembers && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            var unsyncable = type.GetGenericArguments()
                .FirstOrDefault(entry => !AutoSyncDictionaryBuilderBase.CanSyncEntry(entry, autoRegistryFactory.IsManaged(entry)));
            if (unsyncable != null)
                throw Unsupported($"protobuf can't serialize {unsyncable} and no registry manages it");
        }

        NotSupportedException Unsupported(string reason) =>
            new NotSupportedException($"AutoSync can't sync {member.DeclaringType}.{member.Name} of type {type}, because {reason}");
    }

    // Marks an init-only setter. Each assembly declares its own IsExternalInit, so an addon's is matched by name, not by type.
    private const string IsExternalInit = "System.Runtime.CompilerServices.IsExternalInit";

    // The values a member of this type holds: an array's elements, a generic collection's type arguments, or the type itself.
    private static Type[] GetValueTypes(Type type)
    {
        if (type.IsArray) return new[] { type.GetElementType() };
        if (type.IsGenericType) return type.GetGenericArguments();
        return new[] { type };
    }
}
