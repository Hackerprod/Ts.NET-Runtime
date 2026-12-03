using System.Security.Cryptography;
using TypeSharp.Hosting.Compilation;
using TypeSharp.VM.Bytecode;
using Xunit;

namespace TypeSharp.Tests;

// RT-65 stage 1: an array pattern over a statically typed Set, Map or string (literal types included) reads the
// elements in iteration order (the IterableValues snapshot, then the usual index reads). Arrays, tuples, typed
// arrays, `any` and generator sources keep the old reads (stage 2). Expected values come from node on the same text.
public sealed class IteratorDestructuringTests
{
    private const string Matrix = """
        function show(v: any): string { return JSON.stringify(v === undefined ? "u" : v); }
        function cases(): string[] {
          const out: string[] = [];
          { const [a, b] = new Set([1, 2]); out.push("set " + show(a) + show(b)); }
          { const [a, b, c] = new Set([1, 2]); out.push("short " + show(a) + show(b) + show(c)); }
          { const [a, b] = new Set<number>(); out.push("empty " + show(a) + show(b)); }
          { const [, b] = new Set([5, 6, 7]); out.push("hole " + show(b)); }
          { const [, , c] = new Set([5, 6, 7]); out.push("hole2 " + show(c)); }
          { const [a, , c] = "xyz"; out.push("strhole " + a + c); }
          { const m = new Map<string, number>([["k", 1], ["j", 2]]); const [[k, v], [k2, v2]] = m; out.push("map " + k + v + k2 + v2); }
          { const m = new Map<string, number>([["k", 1], ["j", 2]]); const [, [k2, v2]] = m; out.push("maphole " + k2 + v2); }
          { const m = new Map<string, number>([["k", 1]]); const [e1, e2] = m; out.push("mapent " + show(e1) + show(e2)); }
          { const [c, d] = "xy"; out.push("str " + c + d); }
          { const [c, d] = "x😀y"; out.push("strcp " + c + d); }
          { const s: string = "ab"; const [c, d, e] = s; out.push("strvar " + c + d + show(e)); }
          { const f = (): string => "pq"; const [c, d] = f(); out.push("strfn " + c + d); }
          { const n = 3; const [c, d] = `a${n}`; out.push("strtpl " + c + d); }
          { const [c = "z", d = "w"] = ""; out.push("strdef " + c + d); }
          { const s = new Set<any>(); s.add(undefined); s.add(0); const [a = 9, b = 8] = s; out.push("def " + a + b); }
          { const s = new Set<any>(); s.add(null); s.add(0); const [a = 9, b = 8] = s; out.push("defnull " + show(a) + b); }
          { const s = new Set<Set<number>>(); s.add(new Set<number>([1, 2])); s.add(new Set<number>([3])); const [[a, b], [c]] = s; out.push("nested " + show(a) + show(b) + show(c)); }
          { const [[a, b]] = [new Set([1, 2])]; out.push("nestedarr " + show(a) + show(b)); }
          { const [[a, b], [c]] = new Set(["xy", "z"]); out.push("nestedstr " + a + b + c); }
          { const m = new Map<number, Set<number>>(); m.set(1, new Set<number>([7, 8])); const [[a, [b, c]]] = m; out.push("nestedmap " + a + b + c); }
          { const [a, ...r] = new Set([1, 2, 3]); out.push("rest " + a + r.join("|")); }
          { const [a, , ...r] = "wxyz"; out.push("strrest " + a + r.join("|")); }
          { let a: number = 0, b: number = 0; [a, b] = new Set([3, 4]); out.push("assign " + a + b); }
          { let a: number = 0, b: number = 0; const s = new Set([3, 4]); const r = ([a, b] = s); out.push("assignval " + (r === s) + a + b); }
          { let a: any = 0, b: any = 0; const m = new Map([[1, 2]]); const r = ([a, b] = m); out.push("assignmap " + (r === m) + show(a) + show(b)); }
          { let a: string = "", b: string = ""; const s: string = "hi"; const r = ([a, b] = s); out.push("assignstr " + (r === s) + a + b); }
          { let a: string = "", b: string = ""; const r = ([a, b] = "hi"); out.push("assignlit " + r + a + b); }
          { let a: number = 0, c: number = 0; [a, , c] = new Set([1, 2, 3]); out.push("assignhole " + a + c); }
          { let a: number = 0, b: number = 0; const s = new Set<any>(); s.add(undefined); [a = 5, b = 6] = s; out.push("assigndef " + a + b); }
          { let a: number = 0, b: number = 0; [[a, b]] = [new Set([1, 2])]; out.push("assignnested " + a + b); }
          { let a: number = 1, b: number = 2; [a, b] = [b, a]; out.push("swap " + a + b); }
          { const arr: number[] = [1, 2]; const [a, b] = arr; out.push("arr " + a + b); }
          { const t: [number, string] = [1, "s"]; const [a, b] = t; out.push("tuple " + a + b); }
          { const f = ([a, b]: Set<number>) => a + "," + b; out.push("param " + f(new Set<number>([1, 2]))); }
          { const f = ([a, b]: string) => a + "," + b; out.push("paramstr " + f("xy")); }
          { const f = ([a, b]: Set<number> = new Set<number>([7, 8])) => a + "," + b; out.push("paramdef " + f()); }
          { const m = new Map([["a", 1], ["b", 2]]); const o: string[] = []; for (const [k, v] of m) o.push(k + v); out.push("forof " + o.join("|")); }
          { const sets = [new Set([1, 2]), new Set([3, 4])]; const o: string[] = []; for (const [a, b] of sets) o.push(a + "" + b); out.push("forofset " + o.join("|")); }
          { const words = ["xy", "zw"]; const o: string[] = []; for (const [a, b] of words) o.push(a + b); out.push("forofstr " + o.join("|")); }
          { const [a, b] = new Set([[1, 2], [3, 4]]); const [x, y] = a; out.push("setofarr " + x + y + show(b)); }
          { const [[x, y]] = new Set([[1, 2]]); out.push("setofarrnest " + x + y); }
          return out;
        }
        export function main(): string { return cases().join(";"); }
        """;

    // Produced by node (type annotations stripped) from the program above.
    private static readonly string[] Expected =
    [
        "set 12",
        "short 12\"u\"",
        "empty \"u\"\"u\"",
        "hole 6",
        "hole2 7",
        "strhole xz",
        "map k1j2",
        "maphole j2",
        "mapent [\"k\",1]\"u\"",
        "str xy",
        "strcp x😀",
        "strvar ab\"u\"",
        "strfn pq",
        "strtpl a3",
        "strdef zw",
        "def 90",
        "defnull null0",
        "nested 123",
        "nestedarr 12",
        "nestedstr xyz",
        "nestedmap 178",
        "rest 12|3",
        "strrest wy|z",
        "assign 34",
        "assignval true34",
        "assignmap true[1,2]\"u\"",
        "assignstr truehi",
        "assignlit hihi",
        "assignhole 13",
        "assigndef 56",
        "assignnested 12",
        "swap 21",
        "arr 12",
        "tuple 1s",
        "param 1,2",
        "paramstr x,y",
        "paramdef 7,8",
        "forof a1|b2",
        "forofset 12|34",
        "forofstr xy|zw",
        "setofarr 12[3,4]",
        "setofarrnest 12",
    ];

    [Fact]
    public async Task TypedSetMapAndStringPatternsFollowIterationOrder()
    {
        var lines = (await Rt08Harness.Run<string>(Matrix)).Split(';');
        for (int i = 0; i < Expected.Length; i++)
            Assert.Equal(Expected[i], lines[i]);
        Assert.Equal(Expected.Length, lines.Length);
    }

    // `any` and generator sources are not changed here (RT-65 stage 2); a null `any` source keeps its old read error.
    [Fact]
    public async Task AnyGeneratorAndNullSourcesKeepTheirBehaviour()
    {
        Assert.Equal("undefined,undefined;undefined,undefined;TypeError:Cannot read properties of null (reading '0')", await Rt08Harness.Run<string>("""
            function* gen(): any { yield 1; yield 2; }
            export function main(): string {
                const s: any = new Set([1, 2]);
                const [a, b] = s;
                const [c, d] = gen();
                let msg = "";
                try { const n: any = null; const [e] = n; } catch (ex: any) { msg = ex.name + ":" + ex.message; }
                return [String(a) + "," + String(b), String(c) + "," + String(d), msg].join(";");
            }
            """));
    }

    // A typed Set or Map that holds null at run time fails like any other iteration of null.
    [Fact]
    public async Task ANullTypedSetSourceIsANotIterableTypeError()
    {
        Assert.Equal("TypeError:null is not iterable", await Rt08Harness.Run<string>("""
            export function main(): string {
                const n: any = null;
                const s: Set<number> = n;
                try { const [a] = s; return "no error"; } catch (ex: any) { return ex.name + ":" + ex.message; }
            }
            """));
    }

    private static byte[] Image(string source)
    {
        var root = Directory.CreateTempSubdirectory("ts-rt65-");
        try
        {
            var path = Path.Combine(root.FullName, "app.ts");
            File.WriteAllText(path, source);
            var compilation = new TypeScriptCompilation(root.FullName);
            compilation.AddSourceFile(path);
            var modules = compilation.Compile();
            Assert.Empty(compilation.Diagnostics.GetErrors());
            using var stream = new MemoryStream();
            BytecodeSerializer.Serialize(stream, modules["app"].Bytecode);
            return stream.ToArray();
        }
        finally { root.Delete(recursive: true); }
    }

    // Hash of the instruction streams only: constants and names may embed the (machine specific) source path.
    private static string Hash(byte[] image)
    {
        using var sha = SHA256.Create();
        foreach (var function in BytecodeSerializer.Deserialize(new MemoryStream(image)).Functions)
            sha.TransformBlock(function.Instructions, 0, function.Instructions.Length, null, 0);
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!)[..16];
    }

    private static bool Contains(byte[] image, byte opcode)
    {
        foreach (var function in BytecodeSerializer.Deserialize(new MemoryStream(image)).Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (function.Instructions[at] == opcode) return true;
        return false;
    }

    // Instruction hashes taken before RT-65: destructuring of arrays, tuples and typed arrays is byte for byte unchanged.
    [Theory]
    [InlineData("export function main(): number { const a: number[] = [1, 2]; const [x, y] = a; return x + y; }", "8DC45FA748331F47")]
    [InlineData("export function main(): number { const t: [number, string] = [1, 's']; const [x, y] = t; return x; }", "630698C2DE4D124C")]
    [InlineData("export function main(): number { const u = new Uint8Array(2); const [x, y] = u; return x + y; }", "99A9FF00D02EFB18")]
    [InlineData("export function main(): number { let a = 1; let b = 2; [a, b] = [b, a]; return a * 10 + b; }", "ED77ECE4ED4D2671")]
    [InlineData("export function main(): number { const a: number[][] = [[1, 2]]; const [[x, y]] = a; return x + y; }", "462CB3903C38E681")]
    [InlineData("export function main(): number { const a: number[] = [1, 2, 3]; const [x, , ...r] = a; return x + r.length; }", "72A2248CC2B9468C")]
    [InlineData("export function main(): number { const m = new Map<string, number>(); let s = 0; for (const [k, v] of m) { s += v; } return s; }", "B754C77B7F34B9FB")]
    [InlineData("function f([x, y]: number[]): number { return x + y; }\nexport function main(): number { return f([1, 2]); }", "F7774D00D84D549B")]
    [InlineData("export function main(): any { const a: any = [1, 2]; const [x, y] = a; return x + y; }", "06169344B8F36CA2")]
    public void ArrayPatternsOverArraysKeepTheirBytes(string source, string baselineHash)
    {
        var image = Image(source);
        var hash = Hash(image); Assert.True(hash == baselineHash, $"{hash} <= {source}");
    }

    [Theory]
    [InlineData("export function main(): number { const [a, b] = new Set<number>([1, 2]); return a + b; }")]
    [InlineData("export function main(): number { const m = new Map<number, number>(); const [[k, v]] = m; return k + v; }")]
    [InlineData("export function main(): string { const [a, b] = 'xy'; return a + b; }")]
    [InlineData("export function main(): number { let a = 0; let b = 0; [a, b] = new Set<number>([1, 2]); return a + b; }")]
    public void SetMapAndStringPatternsReadThroughTheExistingSnapshotOpcode(string source) =>
        Assert.True(Contains(Image(source), Opcodes.IterableValues));
}
