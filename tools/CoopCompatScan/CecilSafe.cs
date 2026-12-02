using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CoopCompatScan;

/// <summary>Cecil reads references, attribute arguments and method bodies lazily, so each read handles its own failure.
/// What Cecil throws on malformed metadata or IL is not a closed set, so the decoding reads catch all of it.</summary>
internal static class CecilSafe
{
    /// <summary>The definition, or null when its assembly can't be found.</summary>
    internal static TypeDefinition? Resolve(TypeReference reference)
    {
        try
        {
            return reference.Resolve();
        }
        catch (AssemblyResolutionException)
        {
            return null;
        }
    }

    /// <summary>The constructor arguments, or null when a malformed blob or a missing enum assembly stops the decode.</summary>
    internal static IList<CustomAttributeArgument>? Arguments(CustomAttribute attribute)
    {
        try
        {
            var arguments = attribute.ConstructorArguments;
            return attribute.IsResolved && arguments.Count == attribute.Constructor.Parameters.Count ? arguments : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>True when the method's body decodes and every jump in it lands on an instruction.</summary>
    internal static bool HasReadableBody(MethodDefinition method)
    {
        try
        {
            var body = method.Body;
            return body.Instructions.All(HasOperand) && body.ExceptionHandlers.All(HasEntry);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Cecil leaves a null where an operand or a jump target doesn't decode.</summary>
    private static bool HasOperand(Instruction instruction) => instruction.Operand switch
    {
        null => instruction.OpCode.OperandType == OperandType.InlineNone,
        Instruction[] switchTargets => switchTargets.All(target => target != null),
        _ => true,
    };

    private static bool HasEntry(ExceptionHandler handler)
    {
        var filterIsSet = handler.HandlerType != ExceptionHandlerType.Filter || handler.FilterStart != null;
        return handler.TryStart != null && handler.HandlerStart != null && filterIsSet;
    }
}
