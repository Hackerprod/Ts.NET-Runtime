using System.Globalization;
using System.Security.Cryptography;
using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeMathScriptConformanceTests
{
    // The 110 authenticated Scout fixtures, byte for byte. Base64 preserves
    // literal UTF-8 spelling, whitespace, and final newlines independently of editors.
    [Theory]
    [InlineData("abs_primitive", "3a2eb7984c4fc03b67cc40d12a6a7d5923efd6fecca8c522e8f5a4960798eaf4", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicygiLTQiKTsgfQo=", "4")]
    [InlineData("abs_array", "c8f736fa43a76e880547dd53cce3aaacd3805fd4ae83c55b40a14bdc2e0f130d", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyhbLTRdKTsgfQo=", "4")]
    [InlineData("floor_primitive", "9512865c5841a605334aef5922ad3a2f508cc066cad70d34fe0056436725564b", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmZsb29yKCIyLjc1Iik7IH0K", "2")]
    [InlineData("floor_array", "133a90212f53af5231cfe6220fddcfedddcac3f180ed891de341fdc4be455814", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmZsb29yKFsyLjc1XSk7IH0K", "2")]
    [InlineData("ceil_primitive", "3d31cd852d7b43955127949a1a99ecdf52f409bfeef4aa78bb0ceeff120a3821", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNlaWwoIjIuMjUiKTsgfQo=", "3")]
    [InlineData("ceil_array", "4b1f06e2dbba7360cd91c022ca45e3d3c1fe9ebcdf799669bea75f8bf11407e8", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNlaWwoWzIuMjVdKTsgfQo=", "3")]
    [InlineData("round_primitive", "81198752ad22368b009e94945bbb22982e2e3060120b3f99a79695148a46df6f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnJvdW5kKCItMC41Iik7IH0K", "-0")]
    [InlineData("round_array", "dc5cfc3f3883885f3dcb50a081a03b8293b7c421a508bf0bd8448d362d7254f7", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnJvdW5kKFstMC41XSk7IH0K", "-0")]
    [InlineData("trunc_primitive", "3b36addd67ac6b40d19354d7b0e16b92b12a49162eb8460d264fea712da20583", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnRydW5jKCItMi43NSIpOyB9Cg==", "-2")]
    [InlineData("trunc_array", "8247037e75413a8d867fc04e5046f536bb007ec4056b22c1894bd05423ec5e98", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnRydW5jKFstMi43NV0pOyB9Cg==", "-2")]
    [InlineData("sqrt_primitive", "277f0e037e4c93d78bf9ea96919b31230902bdfba179bffc92cb9b4415363397", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnNxcnQoIjkiKTsgfQo=", "3")]
    [InlineData("sqrt_array", "7058324dfd05294b3a80afdadb5ef8ec2e7510bf310ca251f9c00c0f205af814", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnNxcnQoWzldKTsgfQo=", "3")]
    [InlineData("cbrt_primitive", "68ba1685840d4ec50771f0f7d8f5456ccb097ba60b74f877d0e815fe2d603e04", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNicnQoIi0wIik7IH0K", "-0")]
    [InlineData("cbrt_array", "cda1f53cd368a4f38200ea8a34cbfaabf49174ef5ef5d0c3b7e1cfaf5ebab419", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNicnQoWyItMCJdKTsgfQo=", "-0")]
    [InlineData("log_primitive", "0da3a6e7f670117e2a204414c3156441473f6a78c07609bf221662b6892a800f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmxvZygiMSIpOyB9Cg==", "0")]
    [InlineData("log_array", "6a646336804c0ee55a87d899f6bdb2108d2a4b81a3bb63e420b814ba5b59d8bb", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmxvZyhbMV0pOyB9Cg==", "0")]
    [InlineData("log2_primitive", "5dd81db26a3a285033cce9a3e4db6e03ff5abe9b858e19f6e6575796c7c8e533", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmxvZzIoIjgiKTsgfQo=", "3")]
    [InlineData("log2_array", "d84b3d7463016842e557f95994c8d6d50f271f51c719d6b51e7a1f6bf9d44ad4", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmxvZzIoWzhdKTsgfQo=", "3")]
    [InlineData("log10_primitive", "fc83ccf6021c6302f82c8f540134945aaa732ab798e52e3c5ef13d4f4fa10bfc", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmxvZzEwKCIxMDAiKTsgfQo=", "2")]
    [InlineData("log10_array", "24c119aa2d9152f13366324c7eab1420e0cb344ebe4c108e6a3d58b4ffeae1c4", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmxvZzEwKFsxMDBdKTsgfQo=", "2")]
    [InlineData("exp_primitive", "f86a0f2284d3d215d9b58cdf186477e8b37ec434e0fc0dce2b97e8f6f19fdc0a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmV4cCgiMCIpOyB9Cg==", "1")]
    [InlineData("exp_array", "5ed5186ff5c984f44a36d3b5652d8d723bec623780dd3042d01b0fed58fe4301", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmV4cChbMF0pOyB9Cg==", "1")]
    [InlineData("sign_primitive", "b2f2fe294a21b071c4c028a601f7d6cb296ea3bf7ab69664deb46ccabfd21084", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnNpZ24oIi0wIik7IH0K", "-0")]
    [InlineData("sign_array", "3a639a2b98ef202c2a6a39f0d9f9c7656721353974267a1f90d373f70a025a9c", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnNpZ24oWyItMCJdKTsgfQo=", "-0")]
    [InlineData("sin_primitive", "cdab2b6ae4c7f00b646dbe2924ae5666933b897ba1e862890684ee44068f878a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnNpbigiLTAiKTsgfQo=", "-0")]
    [InlineData("sin_array", "c146d4d0295c03753bf0b15e1cff9c3025d5594b6efde57c28416463f3aca4da", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnNpbihbIi0wIl0pOyB9Cg==", "-0")]
    [InlineData("cos_primitive", "20233e1b591ed115f41a29a1bbc857c4db56c4d2d5e7fdf0fc75a94130d878d3", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNvcygiMCIpOyB9Cg==", "1")]
    [InlineData("cos_array", "1debfa552936a5c7c58b71874730ad60c583db13822d411369c40e714ffaf838", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNvcyhbMF0pOyB9Cg==", "1")]
    [InlineData("fround_primitive", "43cdf686382c98be78120ba88e5a604407ae733e641fff39949c93a4db63aed1", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmZyb3VuZCgiMS41Iik7IH0K", "1.5")]
    [InlineData("fround_array", "509ab711fb872e3f6b844014c9802de92d230a158aa20272fcf0b365b952afee", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmZyb3VuZChbMS41XSk7IH0K", "1.5")]
    [InlineData("clz32_primitive", "44a8d777ca5e4f8abb0405ec8af23a7ceb93ef5b32d19ebc3755f7cae0a22be4", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNsejMyKCIxIik7IH0K", "31")]
    [InlineData("clz32_array", "f8a44447ad018bb8eacbeefe4ec695dd8207e070172ea3fdeac255499bdb8d03", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNsejMyKFsxXSk7IH0K", "31")]
    [InlineData("acos_primitive", "dbfe77e953859f51275c0e71d7b14b4241349b177bc4c9343059f5e8a22e6a05", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFjb3MoIjEiKTsgfQo=", "0")]
    [InlineData("acos_array", "66435249444b27a6be4fff99ea0b3c85b1278944f5833a3da090cb46e23802da", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFjb3MoWzFdKTsgfQo=", "0")]
    [InlineData("acosh_primitive", "0cb5b51d499e025168924ce7313697c9077902926921f371c75ed32ec81780dc", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFjb3NoKCIxIik7IH0K", "0")]
    [InlineData("acosh_array", "898a889c3e12cca52fa39f3c8a603338b6278931f4bd4cfcbca91c9edd4af04f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFjb3NoKFsxXSk7IH0K", "0")]
    [InlineData("asin_primitive", "203fffccad4de1df849edb22666e72c1170f7c95f6f28e5980f1f7a52c64794a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFzaW4oIi0wIik7IH0K", "-0")]
    [InlineData("asin_array", "bf37f3471f28daf9aa5091866262627a69bd8a654d8980a378de2f8b83886edd", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFzaW4oWyItMCJdKTsgfQo=", "-0")]
    [InlineData("asinh_primitive", "e453c14b3354e5a5aaea3dbcf6d56f1fe771d40cd9ef7757f75d1247468db5c4", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFzaW5oKCItMCIpOyB9Cg==", "-0")]
    [InlineData("asinh_array", "6331c3bb1d52e97e46a2aa8f8ff7ebaff45d5f9891af60e728d7a28cf038f6f8", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFzaW5oKFsiLTAiXSk7IH0K", "-0")]
    [InlineData("sinh_primitive", "6578d13152a4010b2cf37682a2d440f23a7ab35650979fd8fe0d4cf12b439ff0", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnNpbmgoIi0wIik7IH0K", "-0")]
    [InlineData("sinh_array", "882c6668dd14ab09f3d57e8356e9c91ac5ff5d18e0167e072811952aa554eee1", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnNpbmgoWyItMCJdKTsgfQo=", "-0")]
    [InlineData("cosh_primitive", "e251954b25f13fe0c20755855b6ca1350aa62053330dfdc85a4fb50426a7654b", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNvc2goIjAiKTsgfQo=", "1")]
    [InlineData("cosh_array", "e2ead7e8652dff6fad04a3f219bad9f43e56695a85b017c1772ef981ee95c361", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNvc2goWzBdKTsgfQo=", "1")]
    [InlineData("tan_primitive", "ad46b4cf3c1036fbdc0376b38637ad68ff14d407aec114e6d58c8f1462892bb6", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnRhbigiLTAiKTsgfQo=", "-0")]
    [InlineData("tan_array", "76686a72ec820d01f743b6f15974ad70ca4e41961741b429a61c67acc6fad6cf", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnRhbihbIi0wIl0pOyB9Cg==", "-0")]
    [InlineData("atan_primitive", "f1552363712293135fbd0555b02ab670165636e99678a760f9dc7a9da0c59266", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmF0YW4oIi0wIik7IH0K", "-0")]
    [InlineData("atan_array", "a68d45425f853c8c89992d1e4e7af707d29ee01b5af6ed8b05e8752d68b25c19", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmF0YW4oWyItMCJdKTsgfQo=", "-0")]
    [InlineData("atanh_primitive", "db78adf6ee09845bb43bf5c89fef3ead2a605a1c7aa22f79e47f8bd40d285928", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmF0YW5oKCItMCIpOyB9Cg==", "-0")]
    [InlineData("atanh_array", "1024b88c35d077c6ffa10d1c0605c0742c628df5743be9489198ddb9ceb82714", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmF0YW5oKFsiLTAiXSk7IH0K", "-0")]
    [InlineData("tanh_primitive", "1de49bc7f9588a8e5917af4d10e131030056a417c35bc4fc3dcf3711fa01521e", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnRhbmgoIi0wIik7IH0K", "-0")]
    [InlineData("tanh_array", "c609ab4ff58063b506806ee2d55ccad61ede1b4e519b6b20a9189ff919b6080e", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnRhbmgoWyItMCJdKTsgfQo=", "-0")]
    [InlineData("pow_primitive", "b1c925936692031be8b0ee37e2ee7c75972d7cfd6e9b1c006585bec7fe3e45b2", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnBvdygiMiIsICIzIik7IH0K", "8")]
    [InlineData("pow_array", "82ae8a985b19902e1083961b6286d55598c47bf100159eb3dff151c68aaeb3a2", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnBvdyhbMl0sIFszXSk7IH0K", "8")]
    [InlineData("imul_primitive", "3d06f8b91a2112296c364446d13e6a56072d50a7b2a66e1958dda9a35c6afd87", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmltdWwoIjQyOTQ5NjcyOTUiLCAiNSIpOyB9Cg==", "-5")]
    [InlineData("imul_array", "6a87a2407c106a114b3f3919aadbeed89e103ed6cc382d7f180c09d5c790131b", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmltdWwoWzZdLCBbN10pOyB9Cg==", "42")]
    [InlineData("atan2_primitive", "ae7edf4109a6a6ce2708586e286689fe7ba52aa460fe7ac694b99c623d4410df", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmF0YW4yKCItMCIsICIxIik7IH0K", "-0")]
    [InlineData("atan2_array", "9e826d37259e247216b303b92bef302f78a03f18a1c2ce86cca2142198261d15", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmF0YW4yKFsiLTAiXSwgWzFdKTsgfQo=", "-0")]
    [InlineData("min_primitive", "dd78d455cc6d0bf34fde78ff449acdb9e362280f74ba7a03ffa7e5769bc41a82", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLm1pbigwLCAiLTAiKTsgfQo=", "-0")]
    [InlineData("min_array", "353065edeb0a3128a498e9a73c1449bc4fd11805ab97b707f6bb5790a85644ee", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLm1pbihbNl0sIFszXSwgWzRdKTsgfQo=", "3")]
    [InlineData("max_primitive", "2c96589a03c139abcafd788013b32dbe93cf8a53e9573add4e79908d98d1d093", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLm1heCgiLTAiLCAwKTsgfQo=", "0")]
    [InlineData("max_array", "20a0dd24cdd92b258ae5b109cbb42f3c22f57bd7e661f7c85fcf55c61ac571fe", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLm1heChbNl0sIFszXSwgWzRdKTsgfQo=", "6")]
    [InlineData("hypot_primitive", "99208a3a33c62ce7ead686166224a560280461dd4dfc7b0e3dc86ba50070dc88", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmh5cG90KDMsIDQpOyB9Cg==", "5")]
    [InlineData("hypot_array", "2d8b16387e40a9cab139c723509aa73b37366161590691e563834390c4400468", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmh5cG90KFszXSwgWzRdKTsgfQo=", "5")]
    [InlineData("random_predicate", "a543e92ea90e76a2495fe352a97b5e471c8552b739873f432517728bf81923f7", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY29uc3QgbiA9IE1hdGgucmFuZG9tKDFuKTsgcmV0dXJuIHR5cGVvZiBuID09PSAibnVtYmVyIiAmJiBuID49IDAgJiYgbiA8IDE7IH0K", "true")]
    [InlineData("pi_constant", "e7c0d92a0ee9592dd33212b00d48ab631bb299b7201c74393211076020d9bbe7", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLlBJID09PSAzLjE0MTU5MjY1MzU4OTc5MzsgfQo=", "true")]
    [InlineData("e_constant", "e0d12cc3acc890b6f46ae418e9bbf0815f22107f11758e52e87053f172b9a25c", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLkUgPT09IDIuNzE4MjgxODI4NDU5MDQ1OyB9Cg==", "true")]
    [InlineData("abs_empty_array", "1081f67c8018d5952d0d69ca67d2aaaa008032b4ecc52fc0660b9b24d3379a19", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyhbXSk7IH0K", "0")]
    [InlineData("abs_nested_array", "8d9c1152c51584dc14a5f2409b0c930db9a3804b03c379e512191c8cc482b7af", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyhbWzEyXV0pOyB9Cg==", "12")]
    [InlineData("abs_array_default_nan", "0eab262c9b6d6d04c6d2ca0ad4cfc322ff037254b14c52801561c0fec114131d", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyhbMiwgM10pOyB9Cg==", "NaN")]
    [InlineData("abs_plain_object_default_nan", "66ee955f7a90cc6994f3f5cad443d7856bd665c4ae49973a03365bcf1cbcafe5", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyh7YTogMX0pOyB9Cg==", "NaN")]
    [InlineData("abs_null_and_void", "070dee051d607320f0f97a628e0f6ff4c32b8b9297e471b2d9206415386cc4a2", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBbTWF0aC5hYnMobnVsbCksIE1hdGguYWJzKHVuZGVmaW5lZCksIE1hdGguYWJzKCldOyB9Cg==", "[0,NaN,NaN]")]
    [InlineData("abs_bigint_type_error", "5b508b0c989bb46093c74daf098011b26a9cbfe48430088ec6b5c92a8ae8c2a4", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHRhZyA9ICJyZXR1cm5lZCI7IHRyeSB7IE1hdGguYWJzKDFuKTsgfSBjYXRjaCAoZSkgeyB0YWcgPSAoZSBhcyBhbnkpLm5hbWU7IH0gcmV0dXJuIHRhZzsgfQo=", "s:0054007900700065004500720072006F0072")]
    [InlineData("atan2_signed_quadrant", "c1342822f120c62e388ffed60f0e696bb3d88e591ca2a42dc2d0198770c6f99a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmF0YW4yKCItMCIsICItMCIpID09PSAtTWF0aC5QSTsgfQo=", "true")]
    [InlineData("atan2_missing_x", "621c1af9d18037af20a3edbf2a9a05ec7ed8fb9e623b8b6c6bb7b3996a0c7c65", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmF0YW4yKDEpOyB9Cg==", "NaN")]
    [InlineData("pow_nan_zero", "83b1cfd0ecb6b09e338b815945f1c8c73c5cbfac8e1d18d0dd69603baef580f4", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnBvdyhOYU4sIDApOyB9Cg==", "1")]
    [InlineData("pow_neg_one_infinity", "6d4acf81fb3bd09e7a06bd8fa47e5abe8f3841d0004200b70fb73586764484c5", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnBvdygtMSwgSW5maW5pdHkpOyB9Cg==", "NaN")]
    [InlineData("pow_missing_exponent", "2633e7f6abdac8a64b9e2c1df5a13fe9412d7405f28dcfdb97ddd6c58e2ffdb6", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLnBvdygyKTsgfQo=", "NaN")]
    [InlineData("imul_missing_rhs", "860d4d52bdbc966ff30e01e704c6ad3e1337be95a900dd29f5305c5b5d5b1f10", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmltdWwoMik7IH0K", "0")]
    [InlineData("clz32_invalid_input", "26f00930916d3dbcdc46bd22f6eace92f3768717c36871a0b43b47eb4a92d552", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmNsejMyKCJ4Iik7IH0K", "32")]
    [InlineData("min_empty", "a5bec40ed08114270ae954b0af90cff708d6f6851beb41a3090ca36548b2b1db", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLm1pbigpOyB9Cg==", "Infinity")]
    [InlineData("max_empty", "153306082f5c1bc6baf80174424155f9f8fa44e4615398ed98c7483828beb5eb", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLm1heCgpOyB9Cg==", "-Infinity")]
    [InlineData("hypot_empty", "75b07bfe8f81784512e1369d55844c61c47a95779b7a9c16623756a0eef53253", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmh5cG90KCk7IH0K", "0")]
    [InlineData("hypot_nan_infinity", "719d834508c8f3bc59b1b36bac2e92e170f3def98210553b9bdb1527dac9dd8d", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmh5cG90KE5hTiwgSW5maW5pdHkpOyB9Cg==", "Infinity")]
    [InlineData("max_nan_bigint_throws", "a99b8912d6bc0164cbeef46ad7f2634b74c0fefbd563a63bc6151cd6b3a9a69e", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHRhZyA9ICJyZXR1cm5lZCI7IHRyeSB7IE1hdGgubWF4KE5hTiwgMW4pOyB9IGNhdGNoIChlKSB7IHRhZyA9IChlIGFzIGFueSkubmFtZTsgfSByZXR1cm4gdGFnOyB9Cg==", "s:0054007900700065004500720072006F0072")]
    [InlineData("abs_alias_primitive", "a4e5df33fead57689ad84929e4d974069602628df229281a93e1e75e821a0800", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY29uc3QgZm4gPSBNYXRoLmFiczsgcmV0dXJuIGZuKCIweDQiKTsgfQo=", "4")]
    [InlineData("abs_alias_array", "b0fc2f92b2a8c247a30c689f315e9d36c0fe3109bf72b2393411de312aa152d3", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY29uc3QgZm4gPSBNYXRoLmFiczsgcmV0dXJuIGZuKFs0XSk7IH0K", "4")]
    [InlineData("abs_optional_dot", "821de40f1cd8a5132eef5405787c27572d8dcaa1775a4c8b661f3044abc5c90b", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicz8uKC00KTsgfQo=", "4")]
    [InlineData("abs_optional_alias", "f1177ee0505dcf6f8334a1ee4be312866ca79e75e8f9b5e542eb0203937af9d2", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY29uc3QgZm4gPSBNYXRoLmFiczsgcmV0dXJuIGZuPy4oWzRdKTsgfQo=", "4")]
    [InlineData("math_object_alias", "d3cc34a2545162e35bd90f82ff3b2d10ff024c9d786a3399e37e38aa2ea265e3", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY29uc3QgbSA9IE1hdGg7IHJldHVybiBtLmFicygtNCk7IH0K", "4")]
    [InlineData("abs_own_valueof", "70543cd0ad0f2b3956a49f05c14681b1ca7b3cdfbbe6135595f9937b87cd43a2", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyh7IHZhbHVlT2Y6ICgpID0+IC0xMSB9KTsgfQo=", "11")]
    [InlineData("abs_own_tostring", "fae1dd23947f340f93da3f296413ae4ad098598b7243e98d042d0d96cb7d798d", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyh7IHRvU3RyaW5nOiAoKSA9PiAiLTEyIiB9KTsgfQo=", "12")]
    [InlineData("abs_own_fallback", "9342db7084c87c791d256b0030682a0c8acbe1c1c121f1cfbe274f19ce89d93e", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyh7IHZhbHVlT2Y6ICgpID0+ICh7fSksIHRvU3RyaW5nOiAoKSA9PiAiLTEzIiB9KTsgfQo=", "13")]
    [InlineData("abs_hook_order", "78108d41a8503375f11d6d80a44ab4a55c38b9050b6d288f2d1cbad7199aa493", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW4gPSAwOyBjb25zdCBvID0geyB2YWx1ZU9mOiAoKSA9PiB7c2Vlbj1zZWVuKjEwKzE7IHJldHVybiB7fTt9LCB0b1N0cmluZzogKCkgPT4ge3NlZW49c2VlbioxMCsyOyByZXR1cm4gIjE1Ijt9IH07IGNvbnN0IHJlc3VsdCA9IE1hdGguYWJzKG8pOyByZXR1cm4gW3Jlc3VsdCwgc2Vlbl07IH0K", "[15,12]")]
    [InlineData("abs_hook_once", "bf1c5877e38edd4d1d8800c1c77b242d08127c3e6c69c3ec87d324970f2065d8", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW4gPSAwOyBjb25zdCBvID0geyB2YWx1ZU9mOiAoKSA9PiB7c2Vlbj1zZWVuKzE7IHJldHVybiAtMTY7fSwgdG9TdHJpbmc6ICgpID0+IHtzZWVuPXNlZW4rMTA7IHJldHVybiAiMTkiO30gfTsgY29uc3QgcmVzdWx0ID0gTWF0aC5hYnMobyk7IHJldHVybiBbcmVzdWx0LCBzZWVuXTsgfQo=", "[16,1]")]
    [InlineData("abs_hook_type_error", "bd69da87b43f7d1b817e9d7e6ecdd4ae4a3d233e908e0e3458fbc113431d98f3", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgTWF0aC5hYnMoe3ZhbHVlT2Y6ICgpID0+ICh7fSksIHRvU3RyaW5nOiAoKSA9PiAoe30pfSk7IH0gY2F0Y2ggKGUpIHsgcmV0dXJuIChlIGFzIGFueSkubmFtZTsgfSByZXR1cm4gInJldHVybmVkIjsgfQo=", "s:0054007900700065004500720072006F0072")]
    [InlineData("abs_hook_bigint", "b191a9cf144b27e5a74945b7f64061b0e059077f18858cba7075d667495620aa", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgTWF0aC5hYnMoe3ZhbHVlT2Y6ICgpID0+IDJufSk7IH0gY2F0Y2ggKGUpIHsgcmV0dXJuIChlIGFzIGFueSkubmFtZTsgfSByZXR1cm4gInJldHVybmVkIjsgfQo=", "s:0054007900700065004500720072006F0072")]
    [InlineData("abs_hook_thrown_value", "a50c5313d4287d07e7d906c2d12ede2f45e7fe2fb9620df11c4b6d700da8670c", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgTWF0aC5hYnMoe3ZhbHVlT2Y6ICgpID0+IHsgdGhyb3cgMjM7IH19KTsgfSBjYXRjaCAoZSkgeyByZXR1cm4gZTsgfSByZXR1cm4gInJldHVybmVkIjsgfQo=", "23")]
    [InlineData("pow_hook_order", "1191e6ddedc55509fa3e57170cbd89007c7bad044d88276bd0aba51f22364c1f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW4gPSAwOyBjb25zdCBsZWZ0ID0geyB2YWx1ZU9mOiAoKSA9PiB7c2Vlbj1zZWVuKjEwKzE7IHJldHVybiAyO30gfTsgY29uc3QgcmlnaHQgPSB7IHZhbHVlT2Y6ICgpID0+IHtzZWVuPXNlZW4qMTArMjsgcmV0dXJuIDM7fSB9OyBjb25zdCByZXN1bHQgPSBNYXRoLnBvdyhsZWZ0LCByaWdodCk7IHJldHVybiBbcmVzdWx0LCBzZWVuXTsgfQo=", "[8,12]")]
    [InlineData("min_hook_after_nan", "e6aa8d3b49830dbbb59053912bbb19dcac6091c1b6b8be5de88e8db49042f0cc", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW4gPSAwOyBjb25zdCBsYXN0ID0geyB2YWx1ZU9mOiAoKSA9PiB7c2Vlbj1zZWVuKzE7IHJldHVybiA1O30gfTsgY29uc3QgcmVzdWx0ID0gTWF0aC5taW4oTmFOLCBsYXN0KTsgcmV0dXJuIFtyZXN1bHQsIHNlZW5dOyB9Cg==", "[NaN,1]")]
    [InlineData("hypot_hook_after_infinity", "c1b51ac9bffbf00d4b71e227ca469ca93ef284abd94dcdfc93635106d147b645", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgTWF0aC5oeXBvdChJbmZpbml0eSwge3ZhbHVlT2Y6ICgpID0+IHt0aHJvdyAxOTt9fSk7IH0gY2F0Y2ggKGUpIHsgcmV0dXJuIGU7IH0gcmV0dXJuICJyZXR1cm5lZCI7IH0K", "19")]
    [InlineData("random_ignores_hook", "8da14f735f1ea1870c2cd7b1ec9779f430b128f3fb881ef0743c8887dd86c18f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW4gPSAwOyBjb25zdCBvID0geyB2YWx1ZU9mOiAoKSA9PiB7c2Vlbj1zZWVuKzE7IHJldHVybiA3O30gfTsgY29uc3QgbiA9IE1hdGgucmFuZG9tKG8pOyByZXR1cm4gbiA+PSAwICYmIG4gPCAxICYmIHNlZW4gPT09IDA7IH0K", "true")]
    [InlineData("abs_date_valueof", "734d3ffd975f7e3484e5d5b787ce766c189f6d65a426ebb747d51ebc4120da3e", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyhuZXcgRGF0ZSgtMTcpKTsgfQo=", "17")]
    [InlineData("abs_bytes_default", "b619961645260683fe159fdc92a43a5f572150b06961a301d7ba2505f6308bbd", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyhuZXcgVWludDhBcnJheShbMThdKSk7IH0K", "18")]
    [InlineData("abs_regex_default", "89bd531152ab8dcf6f50449ec843189df8493d5b6b745c4f89cad824f7e5b9ec", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicygvMi8pOyB9Cg==", "NaN")]
    [InlineData("abs_map_default", "c4fbe4039e6820159504ef922a8e3c99415f3802fc52f304e7e894907a2c5ed1", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyhuZXcgTWFwKCkpOyB9Cg==", "NaN")]
    [InlineData("abs_set_default", "9d80d841e30360b23087dacca196feaba29e4c968423568080424fb8ae72a756", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicyhuZXcgU2V0KCkpOyB9Cg==", "NaN")]
    [InlineData("abs_function_default", "3398301614020c92576410b0bca7282e935e7ceb1b0149566557b64c7fc0168f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgIHJldHVybiBNYXRoLmFicygoKSA9PiAxKTsgfQo=", "NaN")]
    [InlineData("abs_class_valueof", "50eb7757ba3af9dc59022032088e926c9ae1c2973b21cdced45b8b8ace52c589", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgU2FtcGxlIHsgdmFsdWVPZigpIHsgcmV0dXJuIC0yMDsgfSB9IHJldHVybiBNYXRoLmFicyhuZXcgU2FtcGxlKCkpOyB9Cg==", "20")]
    [InlineData("abs_own_function_receiver", "5bee9015abd44da7cc810206b4533004adb28bdeecbb9e4cc5a3fff041b7c554", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsKICAgIGNvbnN0IHZhbHVlOiBhbnkgPSB7IGNvdW50OiAwLCBzdGFtcDogLTE0IH07CiAgICB2YWx1ZS52YWx1ZU9mID0gZnVuY3Rpb24gKCk6IG51bWJlciB7ICh0aGlzIGFzIGFueSkuY291bnQgKz0gMTsgcmV0dXJuICh0aGlzIGFzIGFueSkuc3RhbXA7IH07CiAgICByZXR1cm4gW01hdGguYWJzKHZhbHVlKSwgdmFsdWUuY291bnRdOwp9Cg==", "[14,1]")]
    public Task ExactOriginalMathSemantics(string id, string sha, string script, string expected) =>
        RunExact(expected, [(id + ".ts", sha, script)]);

    // Stock-admitted scope witnesses, separate from the 110 original rows.
    [Theory]
    [InlineData("static_only.ts", "1b03e4b3595c37117304b50f2b06c25e0ba4cd85c422a64326131bf91d6036dc", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsKICAgIGNsYXNzIFN0YXRpY09ubHkgeyBzdGF0aWMgdmFsdWVPZigpOiBudW1iZXIgeyByZXR1cm4gLTMxOyB9IH0KICAgIHJldHVybiBbTWF0aC5hYnMobmV3IFN0YXRpY09ubHkoKSksIFN0YXRpY09ubHkudmFsdWVPZigpXTsKfQo=", "[NaN,-31]")]
    [InlineData("instance_own_shadow.ts", "398dc1ace89fe438d6545fd183c28e241504ef3f68db12a386cee58d13ed81f5", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsKICAgIGNsYXNzIFJlY2VpdmVyIHsKICAgICAgICBzdGFtcDogbnVtYmVyID0gLTMyOwogICAgICAgIGNvdW50OiBudW1iZXIgPSAwOwogICAgICAgIHZhbHVlT2YoKTogbnVtYmVyIHsgdGhpcy5jb3VudCArPSAxOyByZXR1cm4gdGhpcy5zdGFtcDsgfQogICAgICAgIHRvU3RyaW5nKCk6IHN0cmluZyB7IHJldHVybiAiMzQiOyB9CiAgICB9CiAgICBjb25zdCBvcmlnaW5hbDogYW55ID0gbmV3IFJlY2VpdmVyKCk7CiAgICBjb25zdCBhID0gTWF0aC5hYnMob3JpZ2luYWwpOwogICAgY29uc3Qgb3duOiBhbnkgPSBuZXcgUmVjZWl2ZXIoKTsKICAgIG93bi52YWx1ZU9mID0gZnVuY3Rpb24gKCk6IG51bWJlciB7ICh0aGlzIGFzIGFueSkuY291bnQgKz0gMjsgcmV0dXJuIC0zMzsgfTsKICAgIGNvbnN0IGIgPSBNYXRoLmFicyhvd24pOwogICAgY29uc3QgYmxvY2tlZDogYW55ID0gbmV3IFJlY2VpdmVyKCk7CiAgICBibG9ja2VkLnZhbHVlT2YgPSAwOwogICAgcmV0dXJuIFthLCBvcmlnaW5hbC5jb3VudCwgYiwgb3duLmNvdW50LCBNYXRoLmFicyhibG9ja2VkKSwgYmxvY2tlZC5jb3VudF07Cn0K", "[32,1,33,2,34,0]")]
    public Task StockAdmittedStandaloneClassSemantics(string filename, string sha, string script, string expected) =>
        RunExact(expected, [(filename, sha, script)]);

    [Fact]
    public Task StockAdmittedCombinedLinkKeepsBothClassIdentities() =>
        RunExact("[41,42]", [
            ("left.ts", "24655b6699d4193adefc67c41c89ce86ae99b9d853a302363535009784aeacb7", "Y2xhc3MgU2FtcGxlIHsgdmFsdWVPZigpOiBudW1iZXIgeyByZXR1cm4gLTQxOyB9IH0KZXhwb3J0IGZ1bmN0aW9uIG1ha2VMZWZ0KCk6IGFueSB7IHJldHVybiBuZXcgU2FtcGxlKCk7IH0K"),
            ("right.ts", "add312f16846deaa769ef193a8fc72b91d617bc64c3e8716f8171659f027c9e1", "aW1wb3J0IHsgbWFrZUxlZnQgfSBmcm9tICIuL2xlZnQudHMiOwpjbGFzcyBTYW1wbGUgeyB2YWx1ZU9mKCk6IG51bWJlciB7IHJldHVybiAtNDI7IH0gfQpleHBvcnQgZnVuY3Rpb24gbWFpbigpOiBhbnkgeyByZXR1cm4gW01hdGguYWJzKG1ha2VMZWZ0KCkpLCBNYXRoLmFicyhuZXcgU2FtcGxlKCkpXTsgfQo="),
        ]);

    private static async Task RunExact(string expected, (string File, string Sha, string Encoded)[] files)
    {
        string root = Path.Combine(Path.GetTempPath(), "typesharp-native-math-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var builder = new TypeSharpRuntimeBuilder();
            foreach (var item in files)
            {
                byte[] exact = Convert.FromBase64String(item.Encoded);
                Assert.Equal(item.Sha, Convert.ToHexString(SHA256.HashData(exact)).ToLowerInvariant());
                string file = Path.Combine(root, item.File);
                File.WriteAllBytes(file, exact);
                Assert.Equal(item.Sha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant());
                builder.AddSourceFile(file);
            }

            await using var runtime = await builder.BuildAsync();
            Assert.Equal(expected, Display(runtime.Invoke("main")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    static string Number(double n) => n == 0 && double.IsNegative(n) ? "-0" : n.ToString("R", CultureInfo.InvariantCulture);

    static string Display(TsValue? x) => x switch
    {
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i =>
            a.Value.IsHole(i) ? "H" : Display(a.Value.Get(i)))) + "]",
        TsUint8ArrayValue bytes => "b:[" + string.Join(",", Enumerable.Range(0, bytes.Length).Select(i => bytes.Get(i).ToString(CultureInfo.InvariantCulture))) + "]",
        TsBoolValue b => b.Value ? "true" : "false",
        TsInt32Value n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsInt64Value n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsUInt64Value n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsFloat64Value n => Number(n.Value),
        TsFloat32Value n => Number(n.Value),
        TsStringValue s => "s:" + string.Concat(s.Value.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture))),
        TsMapValue => "M",
        TsVoid => "U",
        TsNull => "null",
        _ => throw new InvalidOperationException("Unexpected carrier: " + x?.GetType().Name),
    };
}
