using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace GameInterface.AutoSync;

public class AutoSyncRegistryItem
{
    public HashSet<Debuggable<FieldInfo>> Fields = new();
    public HashSet<Debuggable<PropertyInfo>> Properties = new();

    public HashSet<MethodInfo> InlinableWriters = new();
    public List<MethodInfo> TargetMethods = new();
    public Dictionary<string, List<MethodInfo>> CategorizedTargetMethods = new();

    public bool Contains(FieldInfo field)
    {
        return Fields.Any(item => item.Value == field);
    }

    public bool Contains(PropertyInfo property)
    {
        return Properties.Any(item => item.Value == property);
    }

    public void AddField(FieldInfo field, bool debug, bool coalesce, bool suppressClientDiagnosticWhenUnregistered)
    {
        Fields.Add(new Debuggable<FieldInfo>(field, debug, coalesce, suppressClientDiagnosticWhenUnregistered));
    }

    public void AddProperty(PropertyInfo property, bool debug, bool coalesce)
    {
        Properties.Add(new Debuggable<PropertyInfo>(property, debug, coalesce));
    }

    public void AddTargetMethod(MethodInfo targetMethod, string patchCategory = null)
    {
        if (patchCategory == null)
        {
            TargetMethods.Add(targetMethod);
            return;
        }

        if (!CategorizedTargetMethods.TryGetValue(patchCategory, out var targetMethods))
        {
            targetMethods = new List<MethodInfo>();
            CategorizedTargetMethods.Add(patchCategory, targetMethods);
        }

        targetMethods.Add(targetMethod);
    }

    public void RemoveTargetMethod(MethodInfo targetMethod)
    {
        TargetMethods.Remove(targetMethod);
        foreach (var targetMethods in CategorizedTargetMethods.Values) targetMethods.Remove(targetMethod);
    }

    public bool ContainsTargetMethod(MethodInfo targetMethod)
    {
        return TargetMethods.Contains(targetMethod) ||
            CategorizedTargetMethods.Values.Any(methods => methods.Contains(targetMethod));
    }
}

public class Debuggable<T>
{
    public T Value;
    public bool Debug;
    // Route this member's per-change sends through the per-tick coalescer instead of SendAll.
    public bool Coalesce;
    public bool SuppressClientDiagnosticWhenUnregistered;

    public Debuggable(
        T value,
        bool debug,
        bool coalesce = false,
        bool suppressClientDiagnosticWhenUnregistered = false)
    {
        Value = value;
        Debug = debug;
        Coalesce = coalesce;
        SuppressClientDiagnosticWhenUnregistered = suppressClientDiagnosticWhenUnregistered;
    }
}
