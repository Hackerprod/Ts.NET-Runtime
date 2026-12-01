# GC-01 original bytecode witnesses

The .stock.tsc files are complete, genuine and unmodified frames from published
5431bcdd3e3604cc69e30386570195b53ae36ca5 (tree 8a4bf39ce3b11c81243bb928b2d83ec67372967b).
SDK 9.0.321; stock Hosting assembly informational stamp 0.1.0+5431bcdd3e3604cc69e30386570195b53ae36ca5.

Production used the enclosed Witness.cs.txt / Witness.csproj.txt (rename
to Program.cs / Witness.csproj in a separate directory), with the actual
stock net9.0 Hosting DLL and its TypeSharp dependencies. Restore against
the pinned local NuGet feed, then run:

    dotnet build Witness.csproj --no-restore -m:1 /nr:false /p:Engine=/path/to/exact/stock/dlls
    dotnet bin/Debug/net9.0/TypeSharp.Tests.dll produce /path/to/exact/source/files /path/to/empty/output
    dotnet bin/Debug/net9.0/TypeSharp.Tests.dll consume /path/to/exact/source/files /path/to/output

The producer reads the untouched Box sources; the Own Keys inline test
source written to its exact fixture filename; the unaffected sibling
here; and the original left/right/length/old inline sources in
NativeStringOperandTests. Use the literal source with the original
fixture whitespace (standard LF). The diagnostic explicit-return.ts
source is VMTests.cs's exact incumbent input, with LF. Source hashes:

    66e9e6c24508a2c163d6820729cb5b453d43ac3ca7748a6e45194ace0eff465b  expando.ts
    6de12eb9ffda4c673342b90690cac9c506195d9e9b268cdc624956a35a9b58cf  explicit-return.ts
    9c0343ae03c2cc5f51b43d999d7f89a44d5d0eac40b1cae0505b878a654c2139  hooks.ts
    7a7d75b2e105925296b1257df6dd6ab5d841f69e859f68dee533dd40d12c7e59  left.ts
    1109fcbc4f9c487d709668dc5f7715b9620ee5a1010cc207f5ad3f2e5bd07daa  length.ts
    9585ed163db8da1f11650d9207862e24ba1cec73e5e7ab857e68fd8307bc603b  old.ts
    844f44ce96c7d7857d67c51cbad842bdb8b936475ff4bb2ccb4df50cd593d4f1  ownkeys-unaffected.ts
    27b966772eeced0e543339db7a1bb02b792eb98bb0c02f05867551abc00fc59b  right.ts
    176e06defd8dd6141a9064acb46afee8a056f4f828278e68dd6e06aa629248d8  wire-v2-i32-r4.ts

Archive hashes (original output filenames are mapped to .stock.tsc):

    fe572770e3b1afa979b1d5edf5a1e63a27627d9fed2a528575b219fdb54d32d6  expando.stock.tsc
    0795ec883a1f84e9503762a1043c7540c3c7400b8b973bb644b21f3412429569  hooks.stock.tsc
    59c7036c3bc26997d95afcd25e0a85e1cee37ff54224d315a4ad5b827cc6511c  left.stock.tsc
    5118e1510d26b47da0e180d5912516e52b7acd77a08407343da6ebf0024f3499  linked.stock.tsc
    2d580d3f490b0267d10909be1a125790742c068f8db1cd7c0849d6e3e11aca1f  ownkeys-unaffected.stock.tsc
    d8f58187aec9914eaac418542616224478a51607a004e35982903f3885190d1e  right.stock.tsc
    b4814c3421f61ab743cdbbe7ffd216b820e542cd8a91694311dd54d16f34a30e  wire-v2-i32-r4.stock.tsc

Exact stock Hosting engine assembly hashes:

    8e09c0edf7fc35f6718156442f34c7d0f66bf6ae88e20600c14606727e34634b  TypeSharp.Hosting.dll
    447909ac8cdf3fef6573f4baab0e8e8461622276fe286d4551ebda633f0da727  TypeSharp.IR.dll
    604019b20222926f329198dc7c0746af1d5a5a60c26119c8bd8f6e97a67b00e2  TypeSharp.Interop.dll
    895a6de78a35887880a365ed79005ed41aab48e4cf39ecd7654ca42436790247  TypeSharp.Runtime.dll
    9ce03d72874e1154458b1039f7893dd99e444e32d06f026af7ab0c20abb08996  TypeSharp.Semantics.dll
    84b98ef625523b16026e9a54437bb0b4f93c39bfe4310bfca720c7284da18d88  TypeSharp.Syntax.dll
    ee3f598151d62d0393a202829a422560124839f937b1e5d323115c94f396ffb6  TypeSharp.VM.dll

Stock hooks returns ["Q","Qmanaged","Q","short","original",true] (15/10/7);
expando returns ["RA","oldQ","newQ"] (10/2); both object-rest variants
return 42 (2). The older hooks-legacy.tsc used in the original box test
remains a different legacy witness. Left and right return ["leftl","CL","A"]
and ["rightr","R","A"] (both v9). The original linked witness was produced
by the real stock Hosting linker against its original four-module generation
(Id 1337); it returns the same left/right results, "B" from oldPrimitive, 2
from oldLength, and a legacy Object with no StringLiteralImage from oldPlain.
The original test's v2 unmarked witness is the known separate historical
control, reproduced exactly when making that stock generation. The linked
archive itself was serialized by the real stock engine and was never patched.
