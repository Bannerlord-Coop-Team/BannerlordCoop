using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GameInterface.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace GameInterface.Tests.Configuration;

/// <summary>Checks and regenerates the managed options shipped with the mod.</summary>
public class ManagedConfigCatalogTests
{
    private static readonly string Deploy = Path.Combine(StubMsBuild.FindRepoRoot(), "deploy");
    internal static readonly string CatalogPath = Path.Combine(Deploy, "managed-config-catalog.v2.json");

    [Fact]
    public void LegacyCatalogIsByteIdentical()
    {
        // v1 is a snapshot. Never derive it from current defaults, even when an operator omitted a setting.
        var bytes = File.ReadAllBytes(Path.Combine(Deploy, "managed-config-catalog.json"));
        Assert.Equal("389E9EC2F9CD13D8B870984D497386B8DD033C6BD0D2E14C673BCD4185E4A1E4", Convert.ToHexString(SHA256.HashData(bytes)));
    }

    [Fact]
    public void ShippedCatalogMatchesManagedOptions()
    {
        var templatePath = Path.Combine(AppContext.BaseDirectory, "mod-config.default.json");
        using var reader = new JsonTextReader(File.OpenText(templatePath)) { DateParseHandling = DateParseHandling.None };
        var defaults = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        var options = new JArray();
        var groups = ManagedProperties(typeof(ModConfigData)).ToArray();
        Assert.Equal(defaults.Count, groups.Length);
        foreach (var group in groups)
        {
            string name = JsonKey(group.Name);
            if (defaults[name] is not JObject section) throw new InvalidDataException($"Missing template section {name}");
            var properties = ManagedProperties(group.PropertyType).ToArray();
            Assert.Equal(section.Count, properties.Length);
            foreach (var property in properties)
            {
                var option = BuildOption(name, property, section);
                // One option per line keeps catalog diffs readable.
                options.Add(new JRaw(option.ToString(Formatting.None)));
            }
        }

        var catalog = new JObject { ["schemaVersion"] = 2, ["options"] = options };
        var expected = Encoding.UTF8.GetBytes(catalog.ToString(Formatting.Indented).Replace("\r\n", "\n") + "\n");
        var shipped = File.Exists(CatalogPath) ? File.ReadAllBytes(CatalogPath) : Array.Empty<byte>();
        if (!expected.SequenceEqual(shipped)) File.WriteAllBytes(CatalogPath, expected);
        Assert.Equal(expected, shipped);
    }

    private static IEnumerable<PropertyInfo> ManagedProperties(Type type)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        foreach (var property in properties.OrderBy(property => property.MetadataToken))
        {
            if (property.IsDefined(typeof(JsonExtensionDataAttribute)) ||
                property.GetMethod is not { IsPublic: true, IsStatic: false })
            {
                if (property.IsDefined(typeof(ManagedConfigOptionAttribute)))
                    throw new InvalidDataException($"{type.Name}.{property.Name} has metadata without a managed property");
                continue;
            }

            if (!keys.Add(property.Name)) throw new InvalidDataException($"Duplicate {type.Name}.{property.Name}");
            yield return property;
        }
    }

    private static string JsonKey(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    private static JObject BuildOption(string group, PropertyInfo property, JObject defaults)
    {
        string key = JsonKey(property.Name);
        var metadata = property.GetCustomAttribute<ManagedConfigOptionAttribute>();
        if (metadata == null || string.IsNullOrWhiteSpace(metadata.Label))
            throw new InvalidDataException($"{group}.{key} needs ManagedConfigOption metadata with a label");
        if (!Regex.IsMatch(metadata.AvailableSince ?? "", @"^[0-9]+\.[0-9]+\.[0-9]+\z"))
            throw new InvalidDataException($"{key} needs explicit availableSince metadata");

        var clrType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var type = ToCatalogType(clrType, key);
        var option = new JObject
        {
            ["group"] = group,
            ["key"] = key,
            ["type"] = type,
            ["label"] = metadata.Label,
            ["availableSince"] = metadata.AvailableSince,
        };
        var bounds = AddConstraints(metadata, key, type, clrType, option);
        var enumNames = Array.Empty<string>();
        if (clrType.IsEnum)
        {
            enumNames = clrType.GetFields(BindingFlags.Public | BindingFlags.Static)
                .OrderBy(field => field.MetadataToken).Select(field => field.Name).ToArray();
            option.Add("values", new JArray(enumNames));
        }
        option.Add("default", CheckDefault(key, type, metadata, enumNames, defaults, bounds));
        return option;
    }

    private static string ToCatalogType(Type clrType, string key) => clrType switch
    {
        _ when clrType == typeof(bool) => "boolean",
        _ when clrType == typeof(int) => "integer",
        _ when clrType == typeof(float) || clrType == typeof(double) => "number",
        _ when clrType == typeof(List<string>) => "stringList",
        _ when clrType.IsEnum => "enum",
        _ => throw new InvalidDataException($"Unsupported managed option type for {key}: {clrType}")
    };

    private static (double Min, double Max)? AddConstraints(
        ManagedConfigOptionAttribute metadata, string key, string type, Type clrType, JObject option)
    {
        if (type == "stringList") option.Add("itemFormat", metadata.ItemFormat);
        else if (metadata.ItemFormat != null) throw new InvalidDataException($"Invalid list metadata for {key}");

        int threshold = metadata.CoercePositiveBelow;
        if (threshold != 0)
        {
            if (type != "integer" || threshold < 2) throw new InvalidDataException($"Invalid coercePositiveBelow for {key}");
            option.Add("coerceRanges", new JArray { new JArray(1, threshold - 1, threshold) });
        }

        bool hasMin = !double.IsNaN(metadata.Min);
        bool hasMax = !double.IsNaN(metadata.Max);
        if (type is not ("integer" or "number"))
        {
            if (hasMin || hasMax || metadata.GreaterThan != null)
                throw new InvalidDataException($"Invalid numeric metadata for {key}");
            return null;
        }

        double min;
        double max;
        if (type == "integer")
        {
            if ((hasMin && metadata.Min % 1 != 0) || (hasMax && metadata.Max % 1 != 0))
                throw new InvalidDataException($"Expected integer bounds for {key}");
            min = hasMin ? metadata.Min : int.MinValue;
            max = hasMax ? metadata.Max : int.MaxValue;
            option.Add("min", checked((int)min));
            option.Add("max", checked((int)max));
        }
        else
        {
            double limit = clrType == typeof(float) ? float.MaxValue : double.MaxValue;
            if (metadata.Min < -limit || metadata.Max > limit)
                throw new InvalidDataException($"Bounds for {key} exceed {clrType.Name}");
            min = hasMin ? metadata.Min : -limit;
            max = hasMax ? metadata.Max : limit;
            option.Add("min", min);
            option.Add("max", max);
        }

        if (metadata.GreaterThan != null) option.Add("greaterThan", JsonKey(metadata.GreaterThan));
        return (min, max);
    }

    private static JToken CheckDefault(string key, string type, ManagedConfigOptionAttribute metadata,
        string[] enumNames, JObject defaults, (double Min, double Max)? bounds)
    {
        if (!defaults.TryGetValue(key, out var value)) throw new InvalidDataException($"Default is missing for {key}");
        bool valid = type switch
        {
            "boolean" => value.Type == JTokenType.Boolean,
            "integer" => value.Type == JTokenType.Integer,
            "number" => (value.Type is JTokenType.Integer or JTokenType.Float) && double.IsFinite((double)value),
            "enum" => value.Type == JTokenType.String && enumNames.Contains((string)value!, StringComparer.Ordinal),
            "stringList" => metadata.ItemFormat == "steamId64" && value is JArray items && items.All(item =>
                item.Type == JTokenType.String && Regex.IsMatch((string)item!, @"\A[0-9]{17}\z")),
            _ => false
        };
        if (!valid) throw new InvalidDataException($"Invalid default for {type} option {key}");

        bool outOfBounds = (bounds is { } range) && ((double)value < range.Min || (double)value > range.Max);
        if (outOfBounds) throw new InvalidDataException($"Default for {key} is outside its bounds");
        if (metadata.GreaterThan != null)
        {
            string other = JsonKey(metadata.GreaterThan);
            if (defaults[other]?.Type is not (JTokenType.Integer or JTokenType.Float) ||
                (double)value <= (double)defaults[other]!)
                throw new InvalidDataException($"{key} must exceed {other}");
        }
        return value;
    }
}
