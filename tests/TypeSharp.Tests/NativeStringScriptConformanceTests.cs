using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeStringScriptConformanceTests
{
    [Theory]
    [InlineData("P02_length_index", "83fb5b5e261e45d1fb7f2669a8e00ad0734cbbbda7c3ebab474a569d4b12f172", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHM6IHN0cmluZyA9ICJB8J+YgFoiOyByZXR1cm4gW3MubGVuZ3RoLCBzWzBdLCBzWzNdLCBzWyItMCJdLCBzWy0wLjBdXTsgfQo=", "[n:4010000000000000,s:0041,s:005A,U,s:0041]")]
    [InlineData("P03_charAt", "2d4bf678c32920ae09072c397169ca1aa819fdbd27120d93d0494fc11ca15d96", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHM6IHN0cmluZyA9ICJB8J+YgFoiOyByZXR1cm4gW3MuY2hhckF0KDApLCBzLmNoYXJBdCg5KV07IH0K", "[s:0041,s:]")]
    [InlineData("P04_charCodeAt", "d83f82dd0361526944493b5f8eb8d5ce346669493e2676f9eb54b6240d83cac3", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHM6IHN0cmluZyA9ICJB8J+YgFoiOyByZXR1cm4gW3MuY2hhckNvZGVBdCgwKSwgcy5jaGFyQ29kZUF0KDkpXTsgfQo=", "[n:4050400000000000,NaN]")]
    [InlineData("P05_codePointAt", "c759cd16638c54162e5b8be191c44cba57d8f68fee4bdfec7b8712bad2b5d6f0", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHM6IHN0cmluZyA9ICJB8J+YgFoiOyByZXR1cm4gW3MuY29kZVBvaW50QXQoMSksIHMuY29kZVBvaW50QXQoOSldOyB9Cg==", "[n:40ff600000000000,U]")]
    [InlineData("P06_at", "133d0b7ae2d9b71a64c8615f6d070d9365683b6822313283337fe630b3a4a588", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHM6IHN0cmluZyA9ICJB8J+YgFoiOyByZXR1cm4gW3MuYXQoLTEpLCBzLmF0KDkpXTsgfQo=", "[s:005A,U]")]
    [InlineData("P07_toUpperCase", "46638ab3141203f9bfaf6716f9be5177390d1793b0c6a3da39afae45ed1a2870", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJTdHJhw59lIi50b1VwcGVyQ2FzZSgpOyB9Cg==", "s:0053005400520041005300530045")]
    [InlineData("P08_toLowerCase", "21080c2b811f2704e61b31a715b085e4658f33c0f25e1862ca02464f9066a69a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICLEsCDOn86jIi50b0xvd2VyQ2FzZSgpOyB9Cg==", "s:00690307002003BF03C2")]
    [InlineData("P09_trim", "8335807441ad539c593bb114c5baba65b771cd8040d182597077ccf18c4a36b7", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJcdUZFRkYgIGFcdTIwMDMiLnRyaW0oKTsgfQo=", "s:0061")]
    [InlineData("P10_trimStart", "13f99f8d688329353e6aeb08e541adaf14a3702a64dadd61a637f541415c6ed9", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJcdCBhICIudHJpbVN0YXJ0KCk7IH0K", "s:00610020")]
    [InlineData("P11_trimEnd", "355dbd863b2321802a602ee8d8ec908c25f78b42a3b571bf18778f12e8279f3b", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICIgYSBcciIudHJpbUVuZCgpOyB9Cg==", "s:00200061")]
    [InlineData("P12_substring", "7abf30532aa10d3ebd3ccd9420153451fca870e5abc95ee2ec251eaa720a9754", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmNkIi5zdWJzdHJpbmcoMywgMSk7IH0K", "s:00620063")]
    [InlineData("P13_slice", "c86b88dd94e7af36b316584a3fd66bc30a6a134a781c73e180ad70dacdb658ff", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmNkIi5zbGljZSgtMywtMSk7IH0K", "s:00620063")]
    [InlineData("P14_repeat", "66d685edacafe7bbeafea362243894efda0a95eb4ccdf468615e33177b4d9c4d", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYiIucmVwZWF0KDIuOCk7IH0K", "s:0061006200610062")]
    [InlineData("P16_includes", "ff0992abdf2d7f133bb3d52154d938cdc74f4d1f5ae44536a4ee04150879f086", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLmluY2x1ZGVzKCJiIiwxKTsgfQo=", "true")]
    [InlineData("P17_startsWith", "f8c595c3b1a1d63671a88f6a5eb9548574e4ef0632b72986ae3e22dca32f688f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLnN0YXJ0c1dpdGgoImIiLDEpOyB9Cg==", "true")]
    [InlineData("P18_endsWith", "921f97f1637fd2b7d339b88d47060270de485d092a076ea4ba7ab427159c7058", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLmVuZHNXaXRoKCJiIiwyKTsgfQo=", "true")]
    [InlineData("P19_indexOf", "4576d65d9e1cb746772ac4b987eac89350265258b219ccb67e183495bd218217", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLmluZGV4T2YoImEiLDEpOyB9Cg==", "n:4000000000000000")]
    [InlineData("P20_lastIndexOf", "02c3e51bc9302c62a9066e561a6b02d90fe40dbe33cb13f135911c65da22b531", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLmxhc3RJbmRleE9mKCJhIiwxKTsgfQo=", "n:0000000000000000")]
    [InlineData("P21_replace", "9aadbbb78b14cd2f12303fdb47d158a85e9a9bc8b20cd6c983386b2f264ef144", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLnJlcGxhY2UoImEiLCJbJCZdIik7IH0K", "s:005B0061005D00620061")]
    [InlineData("P22_replaceAll", "bc830eaf681dd71d84432c3b00496f21bbcbfe3b687f71e1e2b0f73cf6828958", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLnJlcGxhY2VBbGwoImEiLCJbJCZdIik7IH0K", "s:005B0061005D0062005B0061005D")]
    [InlineData("P23_padStart", "233185372ad9f8ecc6d0c79ffc6d24332d32c70cb28880e40d0d2c9a92519896", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJ4Ii5wYWRTdGFydCg0LCJhYiIpOyB9Cg==", "s:0061006200610078")]
    [InlineData("P24_padEnd", "67007cdae7f943ad87dd4cfbb8895852f7fce6b7d163a4f0ade2813f8500c7aa", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJ4Ii5wYWRFbmQoNCwiYWIiKTsgfQo=", "s:0078006100620061")]
    [InlineData("P25_split", "eb61c099aa3b7ba9114a1fb5af2a4269aa526ca45f3565f191fc98f942a2125f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhLGIsYyIuc3BsaXQoIiwiLDIpOyB9Cg==", "[s:0061,s:0062]")]
    [InlineData("R01_charAt", "f29a7380ca8339f677ccbbb658b597f5001b319b499b48489cb23034cb8f47a5", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmMiLmNoYXJBdChbMV0pOyB9Cg==", "s:0062")]
    [InlineData("R02_charCodeAt", "700b923b973f3c99c3a95d7791cfbd743ecac075308dd332dd5dda1b1e3025ed", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmMiLmNoYXJDb2RlQXQoWzFdKTsgfQo=", "n:4058800000000000")]
    [InlineData("R03_codePointAt", "dd9cf3597ba4b0a2446b505bf0cf4c08a932355ce0c76cd5869281322f517899", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJB8J+YgCIuY29kZVBvaW50QXQoWzFdKTsgfQo=", "n:40ff600000000000")]
    [InlineData("R04_at", "63c1315ebd49f2e57538938b42e95cc6311642a5219aa834b3a19e14e640675f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmMiLmF0KFstMV0pOyB9Cg==", "s:0063")]
    [InlineData("R05_substring", "89ab48c8d4c787d30bbf0bfa073c0b08891525fa35e2e58be065a44fde5e01c4", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmNkIi5zdWJzdHJpbmcoWzFdLFszXSk7IH0K", "s:00620063")]
    [InlineData("R06_slice", "a83eff49c9e0ffc9e25ba0c48666d12027838ba2597a612f1486ff4be6019b9a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmNkIi5zbGljZShbLTNdLFstMV0pOyB9Cg==", "s:00620063")]
    [InlineData("R07_repeat", "11ad6e846fc3c1374e4299cda8034d27417b17c554e8446af0721653fdd1f5ae", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYiIucmVwZWF0KFsyXSk7IH0K", "s:0061006200610062")]
    [InlineData("R08_includes", "0c0e8fd57fcbbb4e5cd86b8b713009e147fde613c4b7d76520b13cdce15c45c4", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLmluY2x1ZGVzKCJhIixbM10pOyB9Cg==", "false")]
    [InlineData("R09_startsWith", "c60180206af1cb471ecffad89f389583070f72de88a115ef946686d1e5806ff2", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLnN0YXJ0c1dpdGgoImIiLFsxXSk7IH0K", "true")]
    [InlineData("R10_endsWith", "11916f940bc96a2c8515bbb82c54284c5340df1a8f2062abc0cd233fe723b4d3", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLmVuZHNXaXRoKCJiIixbMl0pOyB9Cg==", "true")]
    [InlineData("R11_indexOf", "4044d555f2814c7993c3778dc0f31242783b13d2c4f555f023bcef061406e6e2", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLmluZGV4T2YoImEiLFsxXSk7IH0K", "n:4000000000000000")]
    [InlineData("R12_lastIndexOf", "c961e16ba0f191cef19d6978c42319b0e34ae587a74188b1fe0ac1cd1097620b", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLmxhc3RJbmRleE9mKCJhIixbMV0pOyB9Cg==", "n:0000000000000000")]
    [InlineData("R13_padStart", "8c6d78e366cf013a3144ec8317cbf5111fd96dab0ac057ae55ecc6bde92a4d11", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJ4Ii5wYWRTdGFydChbNF0sImFiIik7IH0K", "s:0061006200610078")]
    [InlineData("R14_padEnd", "b3af9f7d29aecd1fbcdd65a0a3f2e9da2ef86a6b2aaf2db893931ffd7f0daa8c", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJ4Ii5wYWRFbmQoWzRdLCJhYiIpOyB9Cg==", "s:0078006100620061")]
    [InlineData("R15_split", "58234f5ad5d8f8544ff64954fe6d93a497a8f1c26dc3daea4c05c2861e3bb92a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhLGIsYyIuc3BsaXQoIiwiLFsyXSk7IH0K", "[s:0061,s:0062]")]
    [InlineData("R16_replace", "ab368e718e0c6e4e4e5a7b61cf2d254483e3478087e262f2739ef17dc750aac2", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLnJlcGxhY2UoWyJhIl0sICJbJCZdIik7IH0K", "s:005B0061005D00620061")]
    [InlineData("R17_replaceAll", "4a28a26bde9ff5d8616b93186e90a8cb5e95c85fa899b331dd73100cc22dd731", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLnJlcGxhY2VBbGwoImEiLCBbIlskJl0iXSk7IH0K", "s:005B0061005D0062005B0061005D")]
    [InlineData("R18_split", "f27d6edf8b376ee26f0a1e1396ba285da7fef022bea96a53693fb1dc78967ebe", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhLGIsYyIuc3BsaXQoWyIsIl0sMik7IH0K", "[s:0061,s:0062]")]
    [InlineData("R19_StringMap", "2a4792b75afb796f878064f9c2f704ddb3d5ecc1baf1c7902f44bb7d8b39547f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IG06IE1hcDxzdHJpbmcsIG51bWJlcj4gPSBuZXcgTWFwPHN0cmluZywgbnVtYmVyPigpOyByZXR1cm4gU3RyaW5nKG0pOyB9Cg==", "s:005B006F0062006A0065006300740020004D00610070005D")]
    [InlineData("R20_StringSet", "9667944be0ff73f572bef8a02cb2da6f1761609ccc4fb596f68fdba3e4a148cd", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHM6IFNldDxudW1iZXI+ID0gbmV3IFNldDxudW1iZXI+KCk7IHJldHVybiBTdHJpbmcocyk7IH0K", "s:005B006F0062006A0065006300740020005300650074005D")]
    [InlineData("R21_concatMap", "e7d1b7b703efc2c9d2504b6e3316beb6488560e278a4df59b331ecb2bcb05553", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IG06IE1hcDxzdHJpbmcsIG51bWJlcj4gPSBuZXcgTWFwPHN0cmluZywgbnVtYmVyPigpOyByZXR1cm4gIml0ZW1zOiAiLmNvbmNhdChtKTsgfQo=", "s:006900740065006D0073003A0020005B006F0062006A0065006300740020004D00610070005D")]
    [InlineData("P26_computed", "89e0bf99a00b3c1211487973b3b6dd91d59dbd8c054a9745be09aec379adfcca", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHM6IGFueSA9ICJhYmMiOyByZXR1cm4gc1sic2xpY2UiXSgxKTsgfQo=", "s:00620063")]
    [InlineData("P27_string_regexp_tag", "8774bf4aeac00232b5773d0d604de27d80cad29447c5336a1137927df6fa13ee", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIFN0cmluZygvYS9naSk7IH0K", "s:002F0061002F00670069")]
    [InlineData("P28_search_array_text", "09708bbeffc1edb5e7ff036dcc047d555bf026f3c24e629b4a85d7d5b7c1e3e5", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuICJhYmEiLmluY2x1ZGVzKFsiYiJdKTsgfQo=", "true")]
    [InlineData("P29_string_index_array_key", "cf49fa29f9b78eb114d4ea869d49085ca63c5c929a18b9a4642fda37ef2c9aee", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHM6IGFueSA9ICJhYmMiOyByZXR1cm4gc1tbMV1dOyB9Cg==", "s:0062")]
    [InlineData("R22_String_class_text", "76409d701186539d3a64f43e9f7667e7952d99a38942d284df3e34320dcffb53", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgTGFiZWwgeyB0b1N0cmluZygpIHsgcmV0dXJuICJjcmF0ZSI7IH0gfSByZXR1cm4gU3RyaW5nKG5ldyBMYWJlbCgpKTsgfQo=", "s:00630072006100740065")]
    [InlineData("R23_repeat_class_number", "5799c29225e57c8aa80503cffa8917204e2183c606390ae4b57e8cbf9d23c75b", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgQ291bnQgeyB2YWx1ZU9mKCkgeyByZXR1cm4gMjsgfSB9IHJldHVybiAieCIucmVwZWF0KG5ldyBDb3VudCgpKTsgfQo=", "s:00780078")]
    [InlineData("R24_concat_class_text", "0476fa9fd4648aef8fe45bd4e780e31ee5ebb267730263a05c49b11736a3b27e", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgTGFiZWwgeyB0b1N0cmluZygpIHsgcmV0dXJuICJjcmF0ZSI7IH0gfSByZXR1cm4gIml0ZW06ICIuY29uY2F0KG5ldyBMYWJlbCgpKTsgfQo=", "s:006900740065006D003A002000630072006100740065")]
    public async Task RunExact(string id, string hash, string base64, string expected)
    {
        var bytes = Convert.FromBase64String(base64);
        Assert.Equal(hash, Sha(bytes));
        var temp = Path.Combine(Path.GetTempPath(), "ts343-native-string-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var path = Path.Combine(temp, id + ".ts");
        void Enter(string name) => Console.Error.WriteLine($"ENTER\t{name}");
        void Done(string name) => Console.Error.WriteLine($"PHASE\t{name}");
        try
        {
            Enter("SOURCE");
            File.WriteAllBytes(path, bytes);
            var sourceHash = Sha(File.ReadAllBytes(path));
            Assert.Equal(hash, sourceHash);
            Console.Error.WriteLine($"SOURCE\t{id}\t{sourceHash}\t{path}");
            Done("SOURCE");

            Enter("PARSE");
            var preview = new TypeScriptCompilation(temp);
            preview.AddSourceFile(path);
            preview.Parse();
            if (preview.Diagnostics.HasErrors) throw new InvalidOperationException("Preview Parse reported errors.");
            Done("PARSE");

            Enter("BIND");
            _ = preview.Bind();
            if (preview.Diagnostics.HasErrors) throw new InvalidOperationException("Preview Bind reported errors.");
            Done("BIND");

            Enter("BUILD");
            var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
            Done("BUILD");
            TsValue? result;
            try
            {
                Enter("INVOKE");
                result = runtime.Invoke("main");
                Done("INVOKE");
            }
            finally
            {
                Enter("DISPOSE");
                await runtime.DisposeAsync();
                Done("DISPOSE");
            }
            Enter("OBSERVE");
            var actual = Display(result);
            Console.Error.WriteLine($"VALUE\t{id}\t{actual}");
            Done("OBSERVE");
            Enter("ASSERT");
            Assert.Equal(expected, actual);
            Done("ASSERT");
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string Number(double n) => double.IsNaN(n) ? "NaN" : $"n:{BitConverter.DoubleToInt64Bits(n):x16}";

    private static string Display(TsValue? x) => x switch
    {
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i =>
            a.Value.IsHole(i) ? "H" : Display(a.Value.Get(i)))) + "]",
        TsUint8ArrayValue bytes => "b:[" + string.Join(",", Enumerable.Range(0, bytes.Length).Select(i => bytes.Get(i).ToString(CultureInfo.InvariantCulture))) + "]",
        TsBoolValue b => b.Value ? "true" : "false",
        TsInt32Value n => Number(n.Value),
        TsInt64Value n => Number(n.Value),
        TsUInt64Value n => Number(n.Value),
        TsFloat64Value n => Number(n.Value),
        TsFloat32Value n => Number(n.Value),
        TsStringValue s => "s:" + string.Concat(s.Value.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture))),
        TsMapValue => "M",
        TsVoid => "U",
        TsNull => "null",
        _ => throw new InvalidOperationException("Unexpected carrier: " + x?.GetType().Name),
    };
}
