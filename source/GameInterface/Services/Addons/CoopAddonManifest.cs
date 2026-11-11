using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Addons;

/// <summary>
/// A module's <c>CoopAddon.xml</c>, which gives a small mod co-op support without code: methods that only run on the
/// server, members AutoSync keeps the same on every machine, and single objects that get the same id everywhere.
/// </summary>
public class CoopAddonManifest
{
    internal const string FileName = "CoopAddon.xml";

    /// <summary>A member AutoSync keeps the same on every machine.</summary>
    public record SyncMember(MemberInfo Member, bool Coalesce);

    /// <summary>An object every machine has one of, held by a static field or property, or a campaign behavior when <see cref="Instance"/> is null.</summary>
    public record Singleton(Type Type, MemberInfo Instance);

    /// <summary>The module the manifest ships in, used in logs and crash reports.</summary>
    public string Name { get; }
    public int ApiVersion { get; }
    public IReadOnlyList<MethodInfo> ServerOnlyMethods { get; }
    public IReadOnlyList<SyncMember> SyncMembers { get; }
    public IReadOnlyList<Singleton> Singletons { get; }

    public CoopAddonManifest(string name, int apiVersion, IReadOnlyList<MethodInfo> serverOnlyMethods,
        IReadOnlyList<SyncMember> syncMembers, IReadOnlyList<Singleton> singletons)
    {
        Name = name;
        ApiVersion = apiVersion;
        ServerOnlyMethods = serverOnlyMethods;
        SyncMembers = syncMembers;
        Singletons = singletons;
    }

    /// <summary>Reads a manifest, resolving every type and member it names. Throws <see cref="InvalidDataException"/> naming the first problem.</summary>
    public static CoopAddonManifest Read(string name, XDocument document)
    {
        var root = document.Root;
        if (root == null || root.Name != "CoopAddon") throw new InvalidDataException("the root element must be <CoopAddon>");
        if (!int.TryParse((string)root.Attribute("ApiVersion"), out int apiVersion))
            throw new InvalidDataException("<CoopAddon> needs an ApiVersion number");

        var serverOnlyMethods = new List<MethodInfo>();
        var syncMembers = new List<SyncMember>();
        var singletons = new List<Singleton>();

        foreach (var element in root.Elements())
        {
            var type = ResolveType(element);
            switch (element.Name.LocalName)
            {
                case "ServerOnly":
                    serverOnlyMethods.Add(ResolveMethod(element, type));
                    break;
                case "Sync":
                    syncMembers.Add(new SyncMember(ResolveSyncMember(element, type), (bool?)element.Attribute("Coalesce") ?? false));
                    break;
                case "Singleton":
                    singletons.Add(new Singleton(type, ResolveInstance(element, type)));
                    break;
                default:
                    throw new InvalidDataException($"<{element.Name}> isn't a CoopAddon.xml element, use <ServerOnly>, <Sync> or <Singleton>");
            }
        }

        return new CoopAddonManifest(name, apiVersion, serverOnlyMethods, syncMembers, singletons);
    }

    private static Type ResolveType(XElement element)
    {
        string typeName = Required(element, "Type");
        // Searches every loaded assembly, which includes each active module's mod.
        var type = AccessTools.TypeByName(typeName);
        if (type == null) throw new InvalidDataException($"<{element.Name}> names type {typeName}, which no loaded mod has");
        return type;
    }

    private static MethodInfo ResolveMethod(XElement element, Type type)
    {
        string methodName = Required(element, "Method");
        var methods = AccessTools.GetDeclaredMethods(type).Where(method => method.Name == methodName).ToArray();
        if (methods.Length == 0) throw new InvalidDataException($"{type.FullName} has no method {methodName}");
        if (methods.Length > 1) throw new InvalidDataException($"{type.FullName} has {methods.Length} methods named {methodName}, put it in a DLL addon to pick one");
        return methods[0];
    }

    private static MemberInfo ResolveSyncMember(XElement element, Type type)
    {
        string fieldName = (string)element.Attribute("Field");
        string propertyName = (string)element.Attribute("Property");
        if ((fieldName == null) == (propertyName == null))
            throw new InvalidDataException($"<Sync Type=\"{type.FullName}\"> needs either a Field or a Property");

        MemberInfo member = fieldName != null ? AccessTools.DeclaredField(type, fieldName) : AccessTools.DeclaredProperty(type, propertyName);
        if (member == null) throw new InvalidDataException($"{type.FullName} has no {(fieldName != null ? "field" : "property")} {fieldName ?? propertyName}");
        return member;
    }

    private static MemberInfo ResolveInstance(XElement element, Type type)
    {
        string instanceName = (string)element.Attribute("Instance");
        if (instanceName == null)
        {
            if (!typeof(CampaignBehaviorBase).IsAssignableFrom(type))
                throw new InvalidDataException($"<Singleton Type=\"{type.FullName}\"> needs an Instance, the static field or property that holds it, because it isn't a campaign behavior");
            return null;
        }

        MemberInfo instance = (MemberInfo)AccessTools.DeclaredField(type, instanceName) ?? AccessTools.DeclaredProperty(type, instanceName);
        bool isStatic = instance is FieldInfo field ? field.IsStatic : (instance as PropertyInfo)?.GetGetMethod(true)?.IsStatic == true;
        if (!isStatic) throw new InvalidDataException($"{type.FullName} has no static field or property {instanceName}");
        return instance;
    }

    private static string Required(XElement element, string attribute)
    {
        string value = (string)element.Attribute(attribute);
        if (string.IsNullOrEmpty(value)) throw new InvalidDataException($"<{element.Name}> needs a {attribute}");
        return value;
    }
}
