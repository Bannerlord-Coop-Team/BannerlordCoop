using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>A value the IL tracker knows, or <see cref="IlValue.Unknown"/>.</summary>
internal abstract record IlValue
{
    internal static readonly IlValue Unknown = new UnknownValue();
    internal static readonly IlValue Null = new NullValue();
}

/// <summary>A value the scan could not recover.</summary>
internal sealed record UnknownValue : IlValue;

/// <summary>A null constant in the scanned method, or the default of a nullable value.</summary>
internal sealed record NullValue : IlValue;

/// <summary>A type from typeof(X), with its Cecil reference so members can be looked up on it.</summary>
internal sealed record TypeValue(string FullName, TypeReference Reference) : IlValue;

/// <summary>An int or bool constant.</summary>
internal sealed record IntValue(int Number) : IlValue;

/// <summary>A string constant.</summary>
internal sealed record StringValue(string Text) : IlValue;

/// <summary>A method found by a constant lookup, as DeclaringType::Name.</summary>
internal sealed record MethodValue(string Key) : IlValue;

/// <summary>An array of constant length built in the scanned method, or the members a lookup of several returns.</summary>
internal sealed record ArrayValue(IlValue[] Items) : IlValue;
