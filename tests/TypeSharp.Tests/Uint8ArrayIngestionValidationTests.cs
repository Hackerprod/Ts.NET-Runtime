using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using Xunit;

namespace TypeSharp.Tests;

public sealed class Uint8ArrayIngestionValidationTests
{
    [Fact]
    public void V8RowCountIsCheckedBeforeArrayReservation()
    {
        const int max = Uint8LengthOrigins.MaxRows;
        foreach (int count in new[] { -1, 0, max + 1, int.MaxValue })
        {
            var error = Assert.Throws<BytecodeVerificationException>(
                () => BytecodeSerializer.ValidateUint8LengthProofCount(count));
            Assert.Equal("Invalid Uint8Array length proof size", error.Message);
        }

        Assert.Equal(1, BytecodeSerializer.ValidateUint8LengthProofCount(1));
        Assert.Equal(max, BytecodeSerializer.ValidateUint8LengthProofCount(max));
    }

    [Fact]
    public void InheritedDeclarationMustHaveAnEarlierBaseInItsOwnGroup()
    {
        var (image, proof, site, _) = BuildVerifiedControl();
        var rows = proof.Declarations.ToArray();
        var child = rows[site.Declaration];
        Assert.InRange(child.Base, 0, site.Declaration - 1);
        Assert.Equal(child.Group, rows[child.Base].Group);
        rows[site.Declaration] = child with { Base = site.Declaration };

        AssertRejected(ValidationInput(image, proof, declarations: rows), "base declaration");
    }

    [Fact]
    public void ALogicalHomonymDoesNotSubstituteForTheExactSiteGetter()
    {
        var (image, proof, site, other) = BuildVerifiedControl();
        var left = proof.Declarations[proof.Declarations[site.Declaration].Base];
        var right = proof.Declarations[proof.Declarations[other.Declaration].Base];
        Assert.Equal(left.Owner, right.Owner);
        Assert.EndsWith(left.Owner + "::get:length", image.Functions[left.Getter].Name);
        Assert.EndsWith(right.Owner + "::get:length", image.Functions[right.Getter].Name);
        Assert.NotEqual(left.Getter, right.Getter);

        var sites = proof.Sites.Select(row => row == site ? row with { Getter = right.Getter } : row).ToArray();
        AssertRejected(ValidationInput(image, proof, sites: sites), "site ancestry");
    }

    [Fact]
    public void AGetterDeclarationCannotTargetAnotherSourceGroupsFunction()
    {
        var (image, proof, site, other) = BuildVerifiedControl();
        var rows = proof.Declarations.ToArray();
        int owner = rows[site.Declaration].Base;
        var declaration = rows[owner];
        int target = other.Getter;
        var group = proof.Groups[declaration.Group];
        var distinctGroup = proof.Groups[rows[other.Declaration].Group];
        Assert.InRange(declaration.Getter, group.FunctionStart, group.FunctionStart + group.FunctionCount - 1);
        Assert.InRange(target, distinctGroup.FunctionStart, distinctGroup.FunctionStart + distinctGroup.FunctionCount - 1);
        Assert.False(target >= group.FunctionStart && target < group.FunctionStart + group.FunctionCount);

        rows[owner] = declaration with { Getter = target };
        AssertRejected(ValidationInput(image, proof, declarations: rows), "getter source function");
    }

    // The linker and compiler only see ordinary, valid source. The rejected
    // inputs below are typed verifier controls, never serialized or executed.
    private static (BytecodeModule Image, Uint8LengthOrigins Proof, Uint8LengthSite First, Uint8LengthSite Second)
        BuildVerifiedControl()
    {
        var dir = Directory.CreateTempSubdirectory("typesharp-byte-validation-");
        try
        {
            var compilation = new TypeScriptCompilation(dir.FullName);
            foreach (var (module, value) in new[] { ("alpha", 1), ("bravo", 2) })
            {
                var file = Path.Combine(dir.FullName, module + ".ts");
                File.WriteAllText(file, $$"""
                    class Parent { get length(): number { return {{value}}; } }
                    class Child extends Parent {}
                    export function make_{{module}}(): any { return new Child(); }
                    """);
                compilation.AddSourceFile(file);
            }
            var compiled = compilation.Compile();
            Assert.Empty(compilation.Diagnostics.GetErrors());
            Assert.Equal(2, compiled.Count);
            var registrations = compiled.Values.ToDictionary(
                item => item.ModuleId, item => new TsModule(item.ModuleId, item.SourcePath, item.Bytecode, 1),
                StringComparer.Ordinal);
            var generation = new RuntimeGeneration(1, registrations);
            var empty = new HashSet<string>(StringComparer.Ordinal);
            var image = TypeSharpRuntime.CreateLinkedModule(generation, empty, empty);
            BytecodeVerifier.Verify(image);
            var proof = Assert.IsType<Uint8LengthOrigins>(image.Uint8LengthOrigins);
            Assert.Equal(2, proof.Groups.Count);
            Assert.Equal(2, proof.Sites.Count);
            var first = Assert.Single(proof.Sites, row => image.Functions[row.Function].Name == "make_alpha");
            var second = Assert.Single(proof.Sites, row => image.Functions[row.Function].Name == "make_bravo");
            Assert.NotEqual(proof.Declarations[first.Declaration].Group, proof.Declarations[second.Declaration].Group);
            Assert.NotEqual(first.Getter, second.Getter);
            return (image, proof, first, second);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static BytecodeModule ValidationInput(BytecodeModule image, Uint8LengthOrigins proof,
        Uint8LengthDeclaration[]? declarations = null, Uint8LengthSite[]? sites = null) =>
        new(image.Name, image.Functions, image.MathHookSites, image.NumberCallSites, image.StringCallSites,
            proof.Groups, declarations ?? proof.Declarations, sites ?? proof.Sites);

    private static void AssertRejected(BytecodeModule input, string condition)
    {
        var error = Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(input));
        Assert.Equal("Invalid Uint8Array length proof: " + condition, error.Message);
    }
}
