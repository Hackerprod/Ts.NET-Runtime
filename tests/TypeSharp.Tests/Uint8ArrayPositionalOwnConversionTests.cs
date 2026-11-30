using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class Uint8ArrayPositionalOwnConversionTests
{
    // Frozen tuples from native Node on these same source files. Each direct or
    // receiver-resolved selector runs independently so an early miss cannot hide another.
    [Theory]
    [InlineData("r4-abort-writes", """[[true,true,true,true,true,true],[["Uint8Array",4,[10,20,99,40]],["Uint8Array",4,[10,20,99,40]],["Uint8Array",4,[10,20,99,40]],["Uint8Array",4,[10,20,99,40]],["Uint8Array",4,[10,20,99,40]],["Uint8Array",4,[10,20,99,40]]],"VVSVSETTSTSE"]""")]
    [InlineData("r4-controls", """[["Uint8Array",4,[10,40,99,20]],["Uint8Array",3,[20,30,40]],["Uint8Array",3,[40,99,20]],["undefined"],["Uint8Array",4,[40,99,20,10]],true,["Uint8Array",4,[10,30,40,40]],true,["Uint8Array",3,[1,5,5]],"ABC"]""")]
    [InlineData("r4-direct-at", """[9,"A"]""")]
    [InlineData("r4-direct-copy-within", """[["Uint8Array",4,[10,30,30,40]],["Uint8Array",4,[10,30,30,40]],true,"TSE"]""")]
    [InlineData("r4-direct-fill", """[["Uint8Array",3,[10,2,2]],["Uint8Array",3,[10,2,2]],true,"VSE"]""")]
    [InlineData("r4-direct-includes", """[false,"A"]""")]
    [InlineData("r4-direct-index-of", """[2,"A"]""")]
    [InlineData("r4-direct-last-index-of", """[2,"A"]""")]
    [InlineData("r4-direct-with", """[["Uint8Array",3,[10,20,30]],["Uint8Array",3,[10,20,254]],false,"IV"]""")]
    [InlineData("r4-edge", """[["Uint8Array",3,[10,6,6]],["Uint8Array",2,[6,6]],["Uint8Array",2,[0,6]],"TypeError","RangeError","TypeError",false,["undefined"],"FIRJVWXA"]""")]
    [InlineData("r4-fallback", """[[9,7,9,7],"TypeError","TypeError",9,"ABCDEFGHIJ"]""")]
    [InlineData("r4-incumbent-extended", """[["Uint8Array",6,[101,30,2,10,40,102]],["Uint8Array",3,[71,20,30]],["Uint8Array",3,[30,2,10]],["Uint8Array",3,[72,20,10]],["undefined"],"RangeError",true,false,"ABCDEFG"]""")]
    [InlineData("r4-live-writes", """[["Uint8Array",9,[201,202,20,88,40,255,255,203,204]],["Uint8Array",5,[20,88,40,255,255]],["Uint8Array",5,[10,10,20,77,40]],["Uint8Array",5,[20,88,40,88,40]],["Uint8Array",5,[20,88,40,88,40]],["Uint8Array",3,[0,0,3]],["Uint8Array",3,[0,0,0]],["Uint8Array",3,[2,3,3]],["Uint8Array",0,[]],true,true,true,true,true,true,true,"ABCEDFGHIJKLMNOPQRSTUVWX"]""")]
    [InlineData("r4-numeric", """[7,["undefined"],false,2,2,0,0,["Uint8Array",3,[2,2,2]],["Uint8Array",3,[2,3,3]],["Uint8Array",3,[1,2,3]],["Uint8Array",3,[1,2,2]],true,true,false]""")]
    [InlineData("r4-receiver", """[9,"Y"]""")]
    [InlineData("r4-resolved-at", """[9,"A"]""")]
    [InlineData("r4-resolved-copy-within", """[["Uint8Array",4,[10,30,30,40]],["Uint8Array",4,[10,30,30,40]],true,"TSE"]""")]
    [InlineData("r4-resolved-fill", """[["Uint8Array",3,[10,2,2]],["Uint8Array",3,[10,2,2]],true,"VSE"]""")]
    [InlineData("r4-resolved-includes", """[false,"A"]""")]
    [InlineData("r4-resolved-index-of", """[2,"A"]""")]
    [InlineData("r4-resolved-last-index-of", """[2,"A"]""")]
    [InlineData("r4-resolved-with", """[["Uint8Array",3,[10,20,30]],["Uint8Array",3,[10,20,254]],false,"IV"]""")]
    [InlineData("r4-reuse", """[["Uint8Array",4,[10,2,2,40]],true,true]""")]
    [InlineData("r4-search-order", """[[false,-1,-1],[false,-1,-1],true,["undefined"],[7,7,["undefined"],["undefined"],["undefined"],7,2,0,0,0,-1,0,2,-1,-1,0,false,false,false,-1,-1,-1,-1,-1,-1],1,42,["Uint8Array",3,[42,25,7]],"ABCDEFGHIJKLMOPRSTU"]""")]
    [InlineData("r4-with-order", """[true,true,"RangeError","TypeError","TypeError","TypeError",["Uint8Array",7,[201,202,88,20,30,203,204]],["Uint8Array",3,[88,20,30]],["Uint8Array",3,[88,20,30]],["Uint8Array",3,[55,77,255]],["Uint8Array",3,[55,20,255]],["Uint8Array",3,[88,20,0]],false,"ABCDEFGHIJ"]""")]
    public async Task MatchesTypedNodeResult(string name, string expectation)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Uint8ArrayPosition", name + ".ts");
        using var expected = JsonDocument.Parse(expectation);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        AssertTuple(expected.RootElement, runtime.Invoke("main"));
    }

    private static void AssertTuple(JsonElement expected, TsValue? actual)
    {
        switch (expected.ValueKind)
        {
            case JsonValueKind.Array:
                if (expected.GetArrayLength() > 0 && expected[0].ValueKind == JsonValueKind.String)
                {
                    if (expected[0].GetString() == "undefined")
                    {
                        Assert.Same(TsValue.Void, actual);
                        Assert.Equal(TsValueType.Void, actual!.ValueType);
                        return;
                    }
                    if (expected[0].GetString() == "Uint8Array")
                    {
                        var bytes = Assert.IsType<TsUint8ArrayValue>(actual);
                        Assert.Equal(TsValueType.Uint8Array, bytes.ValueType);
                        Assert.Equal(expected[1].GetInt32(), bytes.Length);
                        Assert.Equal(expected[2].EnumerateArray().Select(x => x.GetByte()).ToArray(), bytes.Value);
                        return;
                    }
                }

                var tuple = Assert.IsType<TsArrayValue>(actual);
                Assert.Equal(TsValueType.Array, tuple.ValueType);
                Assert.Equal(expected.GetArrayLength(), tuple.Value.Count);
                for (int i = 0; i < tuple.Value.Count; i++)
                    AssertTuple(expected[i], tuple.Value.Get(i));
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                var flag = Assert.IsType<TsBoolValue>(actual);
                Assert.Equal(TsValueType.Bool, flag.ValueType);
                Assert.Equal(expected.GetBoolean(), flag.Value);
                break;
            case JsonValueKind.Number:
                var number = Assert.IsType<TsInt32Value>(actual);
                Assert.Equal(TsValueType.Int32, number.ValueType);
                Assert.Equal(expected.GetInt32(), number.Value);
                break;
            case JsonValueKind.String:
                var text = Assert.IsType<TsStringValue>(actual);
                Assert.Equal(TsValueType.String, text.ValueType);
                Assert.Equal(expected.GetString(), text.Value);
                break;
            default:
                throw new InvalidOperationException($"Unexpected tuple expectation: {expected.ValueKind}");
        }
    }
}
