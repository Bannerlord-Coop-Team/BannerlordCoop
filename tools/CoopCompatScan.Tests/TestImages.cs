using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace CoopCompatScan.Tests;

/// <summary>Builds the DLLs a mod can ship that aren't one whole managed assembly.</summary>
internal static class TestImages
{
    /// <summary>A DLL with machine code and no managed metadata.</summary>
    internal static byte[] Native()
    {
        var image = new BlobBuilder();
        new NativeImage().Serialize(image);
        return image.ToArray();
    }

    /// <summary>An assembly whose manifest keeps part of its metadata in a second module file.</summary>
    internal static byte[] SplitAssembly()
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Split.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString("Split"), new Version(1, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.None);
        metadata.AddAssemblyFile(metadata.GetOrAddString("Part.netmodule"), default, containsMetadata: true);
        return Serialize(metadata);
    }

    /// <summary>An assembly with a method that overrides a field, which the metadata reader can't take as a method.</summary>
    internal static byte[] FieldAsOverride()
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Override.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString("Override"), new Version(1, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.None);

        var methodSignature = new BlobBuilder();
        new BlobEncoder(methodSignature).MethodSignature().Parameters(0, returnType => returnType.Void(), parameters => { });
        var fieldSignature = new BlobBuilder();
        new BlobEncoder(fieldSignature).FieldSignature().Int32();

        var noFields = MetadataTokens.FieldDefinitionHandle(1);
        var firstMethod = MetadataTokens.MethodDefinitionHandle(1);
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default, noFields, firstMethod);
        var type = metadata.AddTypeDefinition(TypeAttributes.Abstract, default, metadata.GetOrAddString("Broken"), default, noFields, firstMethod);
        var method = metadata.AddMethodDefinition(MethodAttributes.Abstract | MethodAttributes.Virtual, default,
            metadata.GetOrAddString("Run"), metadata.GetOrAddBlob(methodSignature), bodyOffset: -1, MetadataTokens.ParameterHandle(1));
        var field = metadata.AddMemberReference(type, metadata.GetOrAddString("Value"), metadata.GetOrAddBlob(fieldSignature));
        metadata.AddMethodImplementation(type, method, field);
        return Serialize(metadata);
    }

    private static byte[] Serialize(MetadataBuilder metadata)
    {
        var image = new BlobBuilder();
        var header = new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll);
        new ManagedPEBuilder(header, new MetadataRootBuilder(metadata), ilStream: new BlobBuilder()).Serialize(image);
        return image.ToArray();
    }

    /// <summary>A PE image with one code section and no CLI header.</summary>
    private sealed class NativeImage : PEBuilder
    {
        internal NativeImage()
            : base(new PEHeaderBuilder(imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Dll), deterministicIdProvider: null)
        {
        }

        protected override ImmutableArray<Section> CreateSections() =>
            ImmutableArray.Create(new Section(".text", SectionCharacteristics.ContainsCode | SectionCharacteristics.MemExecute));

        protected override BlobBuilder SerializeSection(string name, SectionLocation location)
        {
            var code = new BlobBuilder();
            code.WriteByte(0xC3);
            return code;
        }

        protected override PEDirectoriesBuilder GetDirectories() => new();
    }
}
