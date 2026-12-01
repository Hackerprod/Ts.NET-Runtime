using System.Buffers.Binary;
using System.Security.Cryptography;
using TypeSharp.VM.Bytecode;
using Xunit;

namespace TypeSharp.Tests;

// Paired source-valid evidence for the exact same previously pinned older
// wire versions and the additive v17 envelope on legitimately marked source.
internal static class Gc01Wire
{
    private const byte ScopedPlus = 0xD8;
    private static readonly Dictionary<string, (string Wire, string? Source)> Stock = new()
    {
        ["hooks"] = ("0795ec883a1f84e9503762a1043c7540c3c7400b8b973bb644b21f3412429569", "9c0343ae03c2cc5f51b43d999d7f89a44d5d0eac40b1cae0505b878a654c2139"),
        ["expando"] = ("fe572770e3b1afa979b1d5edf5a1e63a27627d9fed2a528575b219fdb54d32d6", "66e9e6c24508a2c163d6820729cb5b453d43ac3ca7748a6e45194ace0eff465b"),
        ["wire-v2-i32-r4"] = ("b4814c3421f61ab743cdbbe7ffd216b820e542cd8a91694311dd54d16f34a30e", "176e06defd8dd6141a9064acb46afee8a056f4f828278e68dd6e06aa629248d8"),
        ["ownkeys-unaffected"] = ("2d580d3f490b0267d10909be1a125790742c068f8db1cd7c0849d6e3e11aca1f", "844f44ce96c7d7857d67c51cbad842bdb8b936475ff4bb2ccb4df50cd593d4f1"),
        ["left"] = ("59c7036c3bc26997d95afcd25e0a85e1cee37ff54224d315a4ad5b827cc6511c", "7a7d75b2e105925296b1257df6dd6ab5d841f69e859f68dee533dd40d12c7e59"),
        ["right"] = ("d8f58187aec9914eaac418542616224478a51607a004e35982903f3885190d1e", "27b966772eeced0e543339db7a1bb02b792eb98bb0c02f05867551abc00fc59b"),
        ["linked"] = ("5118e1510d26b47da0e180d5912516e52b7acd77a08407343da6ebf0024f3499", null),
    };

    internal static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "Gc01", name);

    internal static byte[] Bytes(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        return stream.ToArray();
    }

    internal static void AssertMarkers(byte[] bytes, params int[] versions)
    {
        Assert.Equal(0x43425354u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        for (int i = 0; i < versions.Length; i++)
            Assert.Equal(versions[i], BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4 + 4 * i)));
    }

    internal static BytecodeModule ReadExact(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var image = BytecodeSerializer.Deserialize(stream);
        Assert.Equal(stream.Length, stream.Position);
        BytecodeVerifier.Verify(image);
        return image;
    }

    internal static BytecodeModule Reload(BytecodeModule image, params int[] versions)
    {
        var bytes = Bytes(image);
        AssertMarkers(bytes, versions);
        var read = ReadExact(bytes);
        Assert.Equal(bytes, Bytes(read));
        return read;
    }

    internal static BytecodeModule ReadStock(string name, byte[]? originalSource, params int[] versions)
    {
        var bytes = File.ReadAllBytes(Fixture(name + ".stock.tsc"));
        var expected = Stock[name];
        Assert.Equal(expected.Wire, Hash(bytes));
        Assert.Equal(expected.Source, originalSource is null ? null : Hash(originalSource));
        AssertMarkers(bytes, versions);
        var image = ReadExact(bytes);
        AssertPlus(image, 0);
        Assert.Equal(bytes, Bytes(image));
        return image;
    }

    internal static void AssertPlus(BytecodeModule module, int count, params string[] sites)
    {
        var found = new List<string>();
        foreach (var fn in module.Functions)
        {
            var code = fn.Instructions;
            for (int offset = 0; offset < code.Length; offset += OpcodeFormats.InstructionSize(code[offset]))
                if (code[offset] == ScopedPlus)
                    found.Add(fn.Name);
        }
        Assert.Equal(count, found.Count);
        if (sites.Length != 0) Assert.Equal(sites.Order().ToArray(), found.Order().ToArray());
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
