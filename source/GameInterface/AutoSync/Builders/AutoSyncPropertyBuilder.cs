using GameInterface.AutoSync.Templates;
using GameInterface.Registry.Auto;
using System.Collections.Generic;
using System.Reflection;

namespace GameInterface.AutoSync.Builders;

public class AutoSyncPropertyBuilder : AutoSyncBuilderBase
{
    private readonly AutoSyncRegistry autoSyncRegistry;

    public AutoSyncPropertyBuilder(
        IAutoRegistryFactory autoRegistryFactory,
        AutoSyncRegistry autoSyncRegistry,
        AutoSyncConstantsBuilder autoSyncConstantsBuilder) : base(autoSyncRegistry, autoSyncConstantsBuilder, autoRegistryFactory)
    {
        this.autoSyncRegistry = autoSyncRegistry;
    }
    public string GetPrefix(Debuggable<PropertyInfo> propertyItem) => AutoSyncUtils.GetPrefix(propertyItem);

    public IEnumerable<string> GetMessages(Debuggable<PropertyInfo> propertyItem)
    {
        var propertyInfo = propertyItem.Value;

        var templateData = GetTemplateData(propertyItem);
        string localMessage = AutoSyncUtils.GetLocalSetMessage(propertyInfo);
        string networkMessage;
        var type = propertyInfo.PropertyType;
        if (SyncByValue(type))
        {
            networkMessage = TemplateParser.Parse("Messages.NetworkSetValueMessageTemplate", templateData);
        }
        else
        {
            networkMessage = TemplateParser.Parse("Messages.NetworkSetReferenceMessageTemplate", templateData);
        }

        AutoSyncConfiguration.ExportFile($"{propertyInfo.DeclaringType.Name}/{propertyInfo.DeclaringType.Name}_{propertyInfo.Name}_SetLocalMessage.cs", localMessage);
        AutoSyncConfiguration.ExportFile($"{propertyInfo.DeclaringType.Name}/{propertyInfo.DeclaringType.Name}_{propertyInfo.Name}_SetNetworkMessage.cs", networkMessage);

        yield return localMessage;
        yield return networkMessage;
    }

    public string GetSubscription(Debuggable<PropertyInfo> propertyItem)
    {
        var propertyInfo = propertyItem.Value;

        var templateData = GetTemplateData(propertyItem);
        if (SyncByValue(propertyInfo.PropertyType))
            return TemplateParser.Parse("Handlers.SubscribeSetValueTemplate", templateData);
        else
            return TemplateParser.Parse("Handlers.SubscribeSetReferenceTemplate", templateData);
    }

    private object GetTemplateData(Debuggable<PropertyInfo> propertyItem)
    {
        var propertyInfo = propertyItem.Value;

        var serializerNames = GetSerializerMethodNames(propertyInfo.PropertyType);
        return new
        {
            MemberDeclaringType = AutoSyncUtils.GetSimpleTypeName(propertyInfo.DeclaringType),
            MemberDeclaringTypeName = AutoSyncUtils.GetSimpleTypeName(propertyInfo.DeclaringType).Replace(".", "_"),
            MemberName = propertyInfo.Name,
            MemberType = AutoSyncUtils.GetSimpleTypeName(propertyInfo.PropertyType),
            Libraries = AutoSyncUtils.GetLibraries(propertyInfo),
            SerializeMethod = serializerNames.serialize,
            DeserializeMethod = serializerNames.deserialize,
            Interface = propertyInfo.PropertyType.IsInterface,
            Debug = propertyItem.Debug,
            Coalesce = propertyItem.Coalesce,
            CustomApply = autoSyncRegistry.ValuePropertyAppliers.ContainsKey((propertyInfo.DeclaringType, propertyInfo.Name))
        };
    }
}
