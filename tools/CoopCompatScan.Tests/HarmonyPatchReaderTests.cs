using CoopCompatScan.Tests.Fixtures;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CoopCompatScan.Tests;

/// <summary>The reader names the methods the patch fixtures target, and leaves open what only running them settles.</summary>
public sealed class HarmonyPatchReaderTests : IClassFixture<ScannedTestAssembly>
{
    private const string Game = "CoopCompatScan.Tests.Fixtures.Game";
    private const string GameBase = "CoopCompatScan.Tests.Fixtures.GameBase";

    /// <summary>Stands for a patch site the reader reports without a target.</summary>
    private const string Unresolved = "?";

    private readonly ScannedTestAssembly assembly;
    private readonly HarmonyPatchReader reader = new();

    public HarmonyPatchReaderTests(ScannedTestAssembly assembly)
    {
        this.assembly = assembly;
    }

    [Theory]
    [InlineData(typeof(TypeOnClassNameOnMethod), Game + "::Update")]
    [InlineData(typeof(PrefixAndPostfix), Game + "::Update", Game + "::Update")]
    [InlineData(typeof(SetterByMethodType), Game + "::set_Speed")]
    [InlineData(typeof(ConstructorByMethodType), Game + "::.ctor")]
    [InlineData(typeof(EnumeratorByMethodType), Unresolved)]
    [InlineData(typeof(TypeNamedInString), Unresolved)]
    [InlineData(typeof(TypeIsAnArray), Unresolved)]
    [InlineData(typeof(MethodTypeIsAnArray), Unresolved)]
    [InlineData(typeof(MarkedByCategoryOnly), Game + "::Reset")]
    [InlineData(typeof(MarkedByCustomAttribute), Unresolved)]
    [InlineData(typeof(UnmarkedClass))]
    [InlineData(typeof(ReversePatchOnly))]
    [InlineData(typeof(WithoutPatchMethods))]
    [InlineData(typeof(TargetFromBaseClass), Game + "::Update")]
    [InlineData(typeof(SingleTargetProvider), Game + "::Reset")]
    [InlineData(typeof(ArrayProvider), Game + "::Update", Game + "::Reset")]
    [InlineData(typeof(IteratorProvider), Game + "::Update", Unresolved)]
    [InlineData(typeof(ConstructorsProvider), Game + "::.ctor", Game + "::.cctor")]
    [InlineData(typeof(InstanceConstructorsProvider), Game + "::.ctor")]
    [InlineData(typeof(ConstructorsPickedWhileRunning), Unresolved)]
    [InlineData(typeof(ProviderNextToNamedMember), Unresolved)]
    [InlineData(typeof(WholeTypeNextToProvider), Unresolved)]
    [InlineData(typeof(ArrayElementStoredTwice), Unresolved)]
    [InlineData(typeof(ArrayHandedToACall), Unresolved)]
    public void PatchClassGivesTheMethodsHarmonyPatches(Type patchClass, params string[] expected)
    {
        var sites = reader.Read(new[] { assembly.Type(patchClass) });

        AssertTargets(expected, sites);
    }

    [Theory]
    [InlineData(typeof(LookupOnNamedType), Game + "::Update")]
    [InlineData(typeof(LookupOfOverride), Game + "::Tick")]
    [InlineData(typeof(LookupThroughBaseType), GameBase + "::Hidden", GameBase + "::set_Stash", Game + "::get_Speed")]
    [InlineData(typeof(LookupOfOverloadAcrossBaseTypes), Unresolved)]
    [InlineData(typeof(DeclaredLookups), Game + "::Tick", Unresolved)]
    [InlineData(typeof(ReflectionLookups), Game + "::Update", Unresolved)]
    [InlineData(typeof(LookupIgnoringCase), Unresolved)]
    [InlineData(typeof(LookupOfExplicitInterfaceGetter), Unresolved)]
    [InlineData(typeof(ConstructorLookups), Game + "::.ctor", Unresolved, Game + "::.cctor")]
    [InlineData(typeof(LookupOnTypeParameter), Unresolved)]
    [InlineData(typeof(LookupPickedByCondition), Unresolved)]
    [InlineData(typeof(LocalStoredOnce), Game + "::Update")]
    [InlineData(typeof(LocalStoredTwice), Unresolved)]
    [InlineData(typeof(InitOnlySetterBeforePatch), Game + "::Update")]
    public void PatchCallGivesTheMethodItsLookupReturns(Type caller, params string[] expected)
    {
        var sites = reader.Read(new[] { assembly.Type(caller) });

        AssertTargets(expected, sites);
    }

    [Theory]
    [InlineData(typeof(LocalStoredTwice), "Apply")]
    [InlineData(typeof(TypeNamedInString), "Prefix")]
    [InlineData(typeof(ProviderNextToNamedMember), "TargetMethod")]
    public void SiteWithoutATargetNamesTheMethodItIsReadFrom(Type fixture, string method)
    {
        var sites = reader.Read(new[] { assembly.Type(fixture) });

        Assert.Equal(new PatchSite($"{fixture.FullName}::{method}", Target: null), Assert.Single(sites.Sites));
    }

    [Fact]
    public void BodyWithAJumpToNowhereIsNamedAndNotRead()
    {
        using var module = ModuleDefinition.CreateModule("Fixture", ModuleKind.Dll);
        var type = new TypeDefinition("Fixture", "Broken", TypeAttributes.Class, module.TypeSystem.Object);
        var method = new MethodDefinition("Run", MethodAttributes.Static, module.TypeSystem.Void);
        // Cecil leaves a null in a switch whose target lies outside the method.
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Switch, new Instruction[] { null! }));
        type.Methods.Add(method);
        module.Types.Add(type);

        var sites = reader.Read(new[] { type });

        Assert.Equal("Fixture.Broken::Run", Assert.Single(sites.UnreadableBodies));
        Assert.Empty(sites.Sites);
    }

    [Theory]
    [InlineData("base class")]
    [InlineData("attribute")]
    public void PatchClassThatNeedsATypeFromAMissingDllIsLeftOpen(string missing)
    {
        using var module = ModuleDefinition.CreateModule("Fixture", ModuleKind.Dll);
        var elsewhere = new AssemblyNameReference("Elsewhere", new Version(1, 0, 0, 0));
        module.AssemblyReferences.Add(elsewhere);
        var missingType = new TypeReference("Fixture", "Missing", module, elsewhere);
        var baseType = missing == "base class" ? missingType : module.TypeSystem.Object;
        var type = new TypeDefinition("Fixture", "Patch", TypeAttributes.Class, baseType);
        if (missing == "attribute")
            type.CustomAttributes.Add(new CustomAttribute(new MethodReference(".ctor", module.TypeSystem.Void, missingType) { HasThis = true }));
        var prefix = new MethodDefinition("Prefix", MethodAttributes.Static, module.TypeSystem.Void);
        prefix.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        type.Methods.Add(prefix);
        module.Types.Add(type);

        var sites = reader.Read(new[] { type });

        Assert.Equal(new PatchSite("Fixture.Patch::Prefix", Target: null), Assert.Single(sites.Sites));
    }

    private static void AssertTargets(string[] expected, PatchSites sites)
    {
        Assert.Equal(expected.Select(target => target == Unresolved ? null : target), sites.Sites.Select(site => site.Target));
        Assert.Empty(sites.UnreadableBodies);
    }
}
