using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CoopCompatScan;

/// <summary>Follows constant IL values used in patch calls and target providers.</summary>
internal static class IlValues
{
    private const string IteratorAttribute = "System.Runtime.CompilerServices.IteratorStateMachineAttribute";

    /// <summary>The compiler keeps the value of each yield return in this field of the iterator class.</summary>
    private const string YieldedValueField = "<>2__current";

    /// <summary>A longer array is not followed, so a length read from a DLL can't make the scan allocate without bound.</summary>
    private const int LongestTrackedArray = 1024;

    /// <summary>A call with the values of its arguments (the instance first for instance calls).</summary>
    internal readonly record struct Call(MethodReference Method, IReadOnlyList<IlValue> Arguments);

    /// <summary>What one pass over a method body saw.</summary>
    private sealed record Pass(List<Call> Calls, List<IlValue> Returned, List<IlValue> Yielded);

    /// <summary>Every call the method makes, with the values of its arguments.</summary>
    internal static IReadOnlyList<Call> Calls(MethodDefinition method) => Walk(method).Calls;

    /// <summary>What the method gives its caller: each returned value, a returned array's elements, or an iterator's yields.</summary>
    internal static IEnumerable<IlValue> ReturnedValues(MethodDefinition method)
    {
        var iterator = IteratorBody(method);
        if (iterator == null) return Walk(method).Returned.SelectMany(Elements);
        return CecilSafe.HasReadableBody(iterator) ? Walk(iterator).Yielded : new[] { IlValue.Unknown };
    }

    /// <summary>The MoveNext method the compiler moved an iterator method's body into, or null for any other method.</summary>
    private static MethodDefinition? IteratorBody(MethodDefinition method)
    {
        var marker = method.CustomAttributes.FirstOrDefault(attribute => attribute.AttributeType.FullName == IteratorAttribute);
        if (marker == null || CecilSafe.Arguments(marker) is not [{ Value: TypeReference iterator }]) return null;
        return CecilSafe.Resolve(iterator)?.Methods.FirstOrDefault(candidate => candidate.Name == "MoveNext" && candidate.HasBody);
    }

    private static IEnumerable<IlValue> Elements(IlValue value) => value is ArrayValue array ? array.Items : new[] { value };

    /// <summary>Runs through a readable method body once.</summary>
    private static Pass Walk(MethodDefinition method)
    {
        var pass = new Pass(new List<Call>(), new List<IlValue>(), new List<IlValue>());
        var body = method.Body;
        // A filter handler is also entered at its filter. Other handlers have none.
        var branchTargets = body.Instructions.SelectMany(BranchTargets)
            .Concat(body.ExceptionHandlers.SelectMany(handler => new[] { handler.HandlerStart, handler.FilterStart }))
            .Where(target => target != null)
            .ToHashSet();
        var trusted = TrustedLocals(body);
        var locals = new Dictionary<int, IlValue>();
        var stack = new List<IlValue>();

        foreach (var instruction in body.Instructions)
        {
            if (branchTargets.Contains(instruction))
                for (var i = 0; i < stack.Count; i++) stack[i] = Forget(stack[i]);

            if (TryPushConstant(instruction, stack)) continue;
            if (TryTrackLocal(instruction, stack, locals, trusted)) continue;
            if (TryTrackArray(instruction, stack)) continue;
            if (TryReadCall(instruction, stack, pass.Calls)) continue;
            if (instruction.OpCode == OpCodes.Ret)
            {
                if (!ReturnsVoid(method)) pass.Returned.Add(Pop(stack));
                stack.Clear();
                continue;
            }
            // A yield store is recorded and then popped like any other stfld below.
            if (instruction.OpCode == OpCodes.Stfld && instruction.Operand is FieldReference { Name: YieldedValueField })
                pass.Yielded.Add(stack.LastOrDefault(IlValue.Unknown));

            for (var i = PopCount(instruction, stack.Count); i > 0; i--) Forget(Pop(stack));
            for (var i = PushCount(instruction.OpCode); i > 0; i--) stack.Add(IlValue.Unknown);
        }
        return pass;
    }

    /// <summary>Stops following a value. An array the walk no longer sees can change, so its elements are forgotten too.</summary>
    private static IlValue Forget(IlValue value)
    {
        if (value is ArrayValue array) Array.Fill(array.Items, IlValue.Unknown);
        return IlValue.Unknown;
    }

    /// <summary>A constant (typeof, string, null, int) or a dup; true when the instruction was one of those.</summary>
    private static bool TryPushConstant(Instruction instruction, List<IlValue> stack)
    {
        var op = instruction.OpCode;
        if (op == OpCodes.Ldtoken)
        {
            stack.Add(instruction.Operand is TypeReference type ? new TypeValue(type.GetElementType().FullName, type) : IlValue.Unknown);
            return true;
        }
        if (op == OpCodes.Dup)
        {
            var top = Pop(stack);
            stack.Add(top);
            stack.Add(top);
            return true;
        }
        IlValue? constant = op.Code switch
        {
            Code.Ldstr => new StringValue((string)instruction.Operand),
            Code.Ldnull => IlValue.Null,
            _ => IntConstant(instruction) is { } number ? new IntValue(number) : null,
        };
        if (constant == null) return false;
        stack.Add(constant);
        return true;
    }

    /// <summary>A local store, clear or load; a load gives the written value only for a trusted local.</summary>
    private static bool TryTrackLocal(Instruction instruction, List<IlValue> stack, Dictionary<int, IlValue> locals, HashSet<int> trusted)
    {
        if (IsStoreLocal(instruction))
        {
            var stored = Pop(stack);
            var store = LocalIndex(instruction);
            // An int local starts as 0 and not as null, so a read before its store could name another target.
            var isFollowed = trusted.Contains(store) && stored is not IntValue;
            locals[store] = isFollowed ? stored : Forget(stored);
            return true;
        }
        if (IsClearLocal(instruction))
        {
            // The initobj that follows takes the address pushed here and leaves the local at its default.
            var cleared = LocalIndex(instruction);
            locals[cleared] = trusted.Contains(cleared) ? IlValue.Null : IlValue.Unknown;
            stack.Add(IlValue.Unknown);
            return true;
        }
        if (!IsLoadLocal(instruction)) return false;
        var index = LocalIndex(instruction);
        stack.Add(locals.GetValueOrDefault(index, IlValue.Unknown));
        return true;
    }

    /// <summary>A new array of constant length, or a store into one. An element stored twice is no longer known.</summary>
    private static bool TryTrackArray(Instruction instruction, List<IlValue> stack)
    {
        if (instruction.OpCode == OpCodes.Newarr)
        {
            var length = Pop(stack);
            stack.Add(length is IntValue { Number: >= 0 and <= LongestTrackedArray and var count }
                ? new ArrayValue(Enumerable.Repeat(IlValue.Null, count).ToArray())
                : IlValue.Unknown);
            return true;
        }
        if (instruction.OpCode != OpCodes.Stelem_Ref) return false;

        var value = Pop(stack);
        var index = Pop(stack);
        var array = Pop(stack);
        // An array stored inside another one can be reached through it.
        if (value is ArrayValue) value = Forget(value);
        if (array is not ArrayValue { Items: var items }) return true;
        var slot = (index as IntValue)?.Number ?? -1;
        var isTrackedSlot = slot >= 0 && slot < items.Length;
        if (isTrackedSlot)
            items[slot] = items[slot] is NullValue ? value : IlValue.Unknown;
        else
            Forget(array);
        return true;
    }

    /// <summary>A call or constructor: pops its arguments, reports it, and pushes what the tracker knows of its result.</summary>
    private static bool TryReadCall(Instruction instruction, List<IlValue> stack, List<Call> calls)
    {
        var op = instruction.OpCode;
        var isNew = op == OpCodes.Newobj;
        var isCall = isNew || op == OpCodes.Call || op == OpCodes.Callvirt;
        if (!isCall || instruction.Operand is not MethodReference callee) return false;

        var hasInstance = callee.HasThis && !isNew;
        var count = callee.Parameters.Count + (hasInstance ? 1 : 0);
        var arguments = new IlValue[count];
        for (var i = count - 1; i >= 0; i--) arguments[i] = Pop(stack);
        calls.Add(new Call(callee, arguments));
        if (isNew || !ReturnsVoid(callee))
            stack.Add(IsPassThrough(callee) ? arguments[0] : MemberLookup.Returned(callee, arguments));
        // The callee can store anything in an array it was handed.
        foreach (var argument in arguments) Forget(argument);
        return true;
    }

    /// <summary>typeof(X) loads a handle that GetTypeFromHandle turns into the type, and the compiler wraps a constant bool?
    /// argument in the Nullable constructor. Both give back their one argument.</summary>
    private static bool IsPassThrough(MethodReference callee)
    {
        var type = callee.DeclaringType.FullName;
        var isTypeOf = type == "System.Type" && callee.Name == "GetTypeFromHandle";
        var isNullableBool = type == "System.Nullable`1<System.Boolean>" && callee.Name == ".ctor";
        var isKnownWrapper = isTypeOf || isNullableBool;
        return isKnownWrapper && callee.Parameters.Count == 1;
    }

    /// <summary>An init only setter returns void behind a modifier, and still pushes nothing.</summary>
    private static bool ReturnsVoid(MethodReference method)
    {
        var type = method.ReturnType;
        while (type is IModifierType modified) type = modified.ElementType;
        return type.MetadataType == MetadataType.Void;
    }

    /// <summary>Trusts locals written by one instruction, a store or a clear, and never passed by reference.</summary>
    private static HashSet<int> TrustedLocals(MethodBody body)
    {
        // C# definite assignment runs that one write before any read, so the written value covers every read.
        var addressTaken = body.Instructions.Where(i => IsLoadLocalAddress(i) && !IsClearLocal(i)).Select(LocalIndex).ToHashSet();
        return body.Instructions.Where(i => IsStoreLocal(i) || IsClearLocal(i)).GroupBy(LocalIndex)
            .Where(writes => writes.Count() == 1 && !addressTaken.Contains(writes.Key))
            .Select(writes => writes.Key)
            .ToHashSet();
    }

    /// <summary>The value of an ldc.i4 instruction, or null for any other instruction.</summary>
    private static int? IntConstant(Instruction instruction) => instruction.OpCode.Code switch
    {
        Code.Ldc_I4_M1 => -1,
        Code.Ldc_I4_0 => 0,
        Code.Ldc_I4_1 => 1,
        Code.Ldc_I4_2 => 2,
        Code.Ldc_I4_3 => 3,
        Code.Ldc_I4_4 => 4,
        Code.Ldc_I4_5 => 5,
        Code.Ldc_I4_6 => 6,
        Code.Ldc_I4_7 => 7,
        Code.Ldc_I4_8 => 8,
        Code.Ldc_I4_S => (sbyte)instruction.Operand,
        Code.Ldc_I4 => (int)instruction.Operand,
        _ => null,
    };

    private static IlValue Pop(List<IlValue> stack)
    {
        if (stack.Count == 0) return IlValue.Unknown;
        var value = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        return value;
    }

    private static IEnumerable<Instruction> BranchTargets(Instruction instruction) => instruction.Operand switch
    {
        Instruction target => new[] { target },
        Instruction[] targets => targets,
        _ => Array.Empty<Instruction>(),
    };

    private static bool IsStoreLocal(Instruction i) =>
        i.OpCode.Code is Code.Stloc or Code.Stloc_S or Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3;

    private static bool IsLoadLocal(Instruction i) =>
        i.OpCode.Code is Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3;

    private static bool IsLoadLocalAddress(Instruction i) => i.OpCode.Code is Code.Ldloca or Code.Ldloca_S;

    /// <summary>The compiler writes default(T) of a value type, such as a bool? left out of a call, as ldloca and initobj.</summary>
    private static bool IsClearLocal(Instruction i) => IsLoadLocalAddress(i) && i.Next?.OpCode == OpCodes.Initobj;

    private static int LocalIndex(Instruction i) => i.OpCode.Code switch
    {
        Code.Stloc_0 or Code.Ldloc_0 => 0,
        Code.Stloc_1 or Code.Ldloc_1 => 1,
        Code.Stloc_2 or Code.Ldloc_2 => 2,
        Code.Stloc_3 or Code.Ldloc_3 => 3,
        _ => i.Operand is VariableDefinition variable
            ? variable.Index
            : throw new ArgumentException($"{i.OpCode} does not name a local", nameof(i)),
    };

    private static int PopCount(Instruction instruction, int depth) => instruction.OpCode.StackBehaviourPop switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8 or
            StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or
            StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or
            StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref => 3,
        // PopAll (leave), and Varpop outside calls (calli) where the callee's shape is unknown: drop what is there.
        _ => depth,
    };

    private static int PushCount(OpCode op) => op.StackBehaviourPush switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1_push1 => 2,
        _ => 1,
    };
}
