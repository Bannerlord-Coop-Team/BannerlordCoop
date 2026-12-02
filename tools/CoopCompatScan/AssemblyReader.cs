using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>Reads a DLL's metadata without loading it into the runtime or opening the files beside it.</summary>
internal interface IAssemblyReader
{
    /// <summary>Hashes and reads one snapshot of the file, so the hash and the metadata describe the same bytes.</summary>
    DllSnapshot Read(string path, ReaderParameters parameters);
}

/// <inheritdoc cref="IAssemblyReader"/>
internal sealed class AssemblyReader : IAssemblyReader
{
    public DllSnapshot Read(string path, ReaderParameters parameters)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DllSnapshot.Unreadable(sha256: null, exception.Message);
        }

        var sha256 = Convert.ToHexString(SHA256.HashData(bytes));
        var image = new MemoryStream(bytes, writable: false);
        var snapshot = ReadImage(image, sha256, parameters);
        // Only a managed snapshot keeps the image, because Cecil reads method bodies from it later.
        if (snapshot.Kind != AssemblyKind.Managed) image.Dispose();
        return snapshot;
    }

    private static DllSnapshot ReadImage(MemoryStream image, string sha256, ReaderParameters parameters)
    {
        AssemblyDefinition? assembly = null;
        try
        {
            using (var pe = new PEReader(image, PEStreamOptions.LeaveOpen))
            {
                if (pe.PEHeaders.PEHeader == null) return DllSnapshot.Unreadable(sha256, "No PE image header");
                if (pe.PEHeaders.CorHeader == null) return DllSnapshot.Native(sha256);
                var manifest = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
                if (manifest.AssemblyFiles.Any(file => manifest.GetAssemblyFile(file).ContainsMetadata))
                    return DllSnapshot.Unreadable(sha256, "Assembly metadata is split over several module files");
            }

            image.Position = 0;
            assembly = AssemblyDefinition.ReadAssembly(image, parameters);
            ReadDeferredMetadata(assembly.MainModule);
            return DllSnapshot.Managed(sha256, assembly, image);
        }
        // What the readers throw on malformed metadata is not a closed set, so any of it makes the DLL unreadable.
        catch (Exception exception)
        {
            assembly?.Dispose();
            return DllSnapshot.Unreadable(sha256, $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>Reads the metadata Cecil defers, so a malformed table fails here and not in the middle of a scan.</summary>
    private static void ReadDeferredMetadata(ModuleDefinition module)
    {
        _ = (module.ExportedTypes.Count, module.AssemblyReferences.Count, module.ModuleReferences.Count);
        foreach (var type in module.GetTypes())
        {
            _ = type.BaseType;
            _ = type.Interfaces.Sum(i => i.CustomAttributes.Count);
            _ = type.CustomAttributes.Count;
            _ = type.GenericParameters.Sum(g => g.Constraints.Count);
            foreach (var method in type.Methods)
            {
                _ = method.ReturnType;
                _ = method.MethodReturnType.CustomAttributes.Count;
                _ = method.Parameters.Sum(p => p.CustomAttributes.Count);
                _ = method.CustomAttributes.Count;
                _ = method.GenericParameters.Sum(g => g.Constraints.Count);
                _ = method.Overrides.Count;
                _ = method.SecurityDeclarations.Count;
                // PInvokeInfo is null for a P/Invoke method with no ImplMap row (C++/CLI DLLs ship those).
                if (method.HasPInvokeInfo) _ = method.PInvokeInfo?.Module?.Name;
            }
            foreach (var field in type.Fields) _ = field.FieldType;
            foreach (var property in type.Properties)
                _ = (property.PropertyType, property.GetMethod, property.SetMethod, property.OtherMethods.Count, property.Parameters.Count);
            foreach (var @event in type.Events) _ = (@event.EventType, @event.AddMethod, @event.RemoveMethod, @event.InvokeMethod);
            if (HasLocalBaseLoop(type)) throw new BadImageFormatException($"{type.FullName} has a base type loop");
        }
    }

    /// <summary>Checks base loops inside the DLL without resolving references into another assembly.</summary>
    private static bool HasLocalBaseLoop(TypeDefinition type)
    {
        var seen = new HashSet<TypeDefinition>();
        for (TypeDefinition? current = type; current != null; current = current.BaseType as TypeDefinition)
            if (!seen.Add(current)) return true;
        return false;
    }
}
