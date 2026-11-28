using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;
namespace TypeSharp.Tests;
public sealed class NativeNumberScriptConformanceTests
{
    // Original fixed 58 tests; preserve source UTF-8, whitespace, SHA, vectors and order.
    [Theory]
    [InlineData("number_primitive", "98d86276262328fa4be66e6ad9e4a4000555940f55e35892d2d49d6c1adbbc67", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIFtOdW1iZXIoKSwgTnVtYmVyKHVuZGVmaW5lZCksIE51bWJlcihudWxsKSwgTnVtYmVyKGZhbHNlKSwgTnVtYmVyKHRydWUpLCBOdW1iZXIoJyBcdUZFRkYweDJhICcpLCBOdW1iZXIoJzBiMTAxJyksIE51bWJlcignMG8xMScpLCBOdW1iZXIoJy0wJyksIE51bWJlcignMTJ0YWlsJyksIE51bWJlcignSW5maW5pdHknKSwgTnVtYmVyKDkwMDcxOTkyNTQ3NDA5OTVuKV07IH0K", "[n:0000000000000000,NaN,n:0000000000000000,n:0000000000000000,n:3ff0000000000000,n:4045000000000000,n:4014000000000000,n:4022000000000000,n:8000000000000000,NaN,n:7ff0000000000000,n:4340000000000002]")]
    [InlineData("number_extra_ignored", "136ba611b9c121e08e79dc648e7aaa5699904d284c4ab0512fdc7b42a1803e45", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcignNDInLCA4bik7IH0K", "n:4045000000000000")]
    [InlineData("number_alias_primitive", "7463934566b12fcf973fb5b4298b41e0d63ce3e438acee01f45f69a3849337be", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY29uc3QgY29udmVydCA9IE51bWJlcjsgcmV0dXJuIGNvbnZlcnQoJzB4MmEnKTsgfQo=", "n:4045000000000000")]
    [InlineData("number_isinteger", "a2d05b2498d79c00f7fb0cfeb2742aa7e851d5b1870a59f09991fe9451a9a949", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIFtOdW1iZXIuaXNJbnRlZ2VyKC0wLjApLCBOdW1iZXIuaXNJbnRlZ2VyKDEuMjUpLCBOdW1iZXIuaXNJbnRlZ2VyKE51bWJlci5QT1NJVElWRV9JTkZJTklUWSksIE51bWJlci5pc0ludGVnZXIoTnVtYmVyKCd4JykpLCBOdW1iZXIuaXNJbnRlZ2VyKCcyMycpLCBOdW1iZXIuaXNJbnRlZ2VyKDJuKSwgTnVtYmVyLmlzSW50ZWdlcigpLCBOdW1iZXIuaXNJbnRlZ2VyKDcsICdpZ25vcmUnKV07IH0K", "[true,false,false,false,false,false,false,true]")]
    [InlineData("number_isfinite", "56f6d5664100463b9ce70d6912e20bd961ff2be4bcdb7f08da44b60842b44d3e", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIFtOdW1iZXIuaXNGaW5pdGUoMS4yNSksIE51bWJlci5pc0Zpbml0ZShOdW1iZXIuTUFYX1ZBTFVFKSwgTnVtYmVyLmlzRmluaXRlKE51bWJlcignTmFOJykpLCBOdW1iZXIuaXNGaW5pdGUoTnVtYmVyLk5FR0FUSVZFX0lORklOSVRZKSwgTnVtYmVyLmlzRmluaXRlKCcxJyksIE51bWJlci5pc0Zpbml0ZSgybiksIE51bWJlci5pc0Zpbml0ZSgpXTsgfQo=", "[true,true,false,false,false,false,false]")]
    [InlineData("number_isnan", "75c25dd604531e6adb0f1ce9c9edff44ee82c7514a8b0ac9ccb8f16daf1845a2", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIFtOdW1iZXIuaXNOYU4oTnVtYmVyKCdOYU4nKSksIE51bWJlci5pc05hTihOdW1iZXIuUE9TSVRJVkVfSU5GSU5JVFkpLCBOdW1iZXIuaXNOYU4oLTAuMCksIE51bWJlci5pc05hTignTmFOJyksIE51bWJlci5pc05hTigybiksIE51bWJlci5pc05hTigpXTsgfQo=", "[true,false,false,false,false,false]")]
    [InlineData("number_issafeinteger", "d0f7a442d2cb0dc3af5a69720d761eba185d517ee1a51dbefe432479eef4f04d", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIFtOdW1iZXIuaXNTYWZlSW50ZWdlcihOdW1iZXIuTUFYX1NBRkVfSU5URUdFUiksIE51bWJlci5pc1NhZmVJbnRlZ2VyKE51bWJlci5NSU5fU0FGRV9JTlRFR0VSKSwgTnVtYmVyLmlzU2FmZUludGVnZXIoOTAwNzE5OTI1NDc0MDk5Mi4wKSwgTnVtYmVyLmlzU2FmZUludGVnZXIoLTkwMDcxOTkyNTQ3NDA5OTIuMCksIE51bWJlci5pc1NhZmVJbnRlZ2VyKDEuNSksIE51bWJlci5pc1NhZmVJbnRlZ2VyKC0wLjApLCBOdW1iZXIuaXNTYWZlSW50ZWdlcignMycpLCBOdW1iZXIuaXNTYWZlSW50ZWdlcigzbiksIE51bWJlci5pc1NhZmVJbnRlZ2VyKCldOyB9Cg==", "[true,true,false,false,false,true,false,false,false]")]
    [InlineData("number_predicates_nocoercion", "da91ab5a8acfaea778f17cf5574f0c849b87bd70723d4629dedb6cc2ca8cf9df", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW4gPSAwOyBjb25zdCBvID0geyB2YWx1ZU9mOiAoKSA9PiB7IHNlZW49c2VlbisxOyByZXR1cm4gMzsgfSwgdG9TdHJpbmc6ICgpID0+IHsgc2Vlbj1zZWVuKzEwOyByZXR1cm4gJzMnOyB9IH07IHJldHVybiBbTnVtYmVyLmlzSW50ZWdlcihvKSwgTnVtYmVyLmlzRmluaXRlKG8pLCBOdW1iZXIuaXNOYU4obyksIE51bWJlci5pc1NhZmVJbnRlZ2VyKG8pLCBzZWVuXTsgfQo=", "[false,false,false,false,n:0000000000000000]")]
    [InlineData("number_constant_max_safe_integer", "5ee338db023df55bb62908ba3d42e089cb978168f3252a2a6dfb70afd96dfc39", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5NQVhfU0FGRV9JTlRFR0VSOyB9Cg==", "n:433fffffffffffff")]
    [InlineData("number_constant_min_safe_integer", "f86810d9ed492a327f070da30e4ab27b220dded4ab92b0a95aecb68db2e96011", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5NSU5fU0FGRV9JTlRFR0VSOyB9Cg==", "n:c33fffffffffffff")]
    [InlineData("number_constant_max_value", "4237fd2699a29c31521d20e72813df183300303275a2cc1442ce94ff5b9eb79c", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5NQVhfVkFMVUU7IH0K", "n:7fefffffffffffff")]
    [InlineData("number_constant_min_value", "87d0c0abf551a3d76af249a8d3939ebda9d3611202a388068031f11de1f86a9a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5NSU5fVkFMVUU7IH0K", "n:0000000000000001")]
    [InlineData("number_constant_epsilon", "53e5beafed9e5ea0111819d0cef1fb77ec026d3229c1937f87bdfda913b6e941", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5FUFNJTE9OOyB9Cg==", "n:3cb0000000000000")]
    [InlineData("number_constant_positive_infinity", "775d33db0ccfec727c1c2d7d8bb742b60c1e1da93e677974972133a965a2c88a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5QT1NJVElWRV9JTkZJTklUWTsgfQo=", "n:7ff0000000000000")]
    [InlineData("number_constant_negative_infinity", "882ea9e8e62e4695cc6991bb3dc2fee96035c2685aad1d786d55c918e7c4d580", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5ORUdBVElWRV9JTkZJTklUWTsgfQo=", "n:fff0000000000000")]
    [InlineData("number_parseint_prefix", "c0e384b4386457368c445546e9ad65f19fe0c1438f908cd0b3b63e3e71c29a6a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIFtOdW1iZXIucGFyc2VJbnQoKSwgTnVtYmVyLnBhcnNlSW50KCcgXHVGRUZGLTAnKSwgTnVtYmVyLnBhcnNlSW50KCcxMjN4eXonLCAxMCksIE51bWJlci5wYXJzZUludCgnMHgyYScpLCBOdW1iZXIucGFyc2VJbnQoJzB4MmEnLCAxMCksIE51bWJlci5wYXJzZUludCgnMTAxJywgJzB4MTAwMDAwMDAyJyksIE51bWJlci5wYXJzZUludCgnMTAxJywgLTQyOTQ5NjcyOTQuMCksIE51bWJlci5wYXJzZUludCgnMTIzJywnMicpLCBOdW1iZXIucGFyc2VJbnQoJzEwMScsMi45KSwgTnVtYmVyLnBhcnNlSW50KDFlMjEsMTYpLCBOdW1iZXIucGFyc2VJbnQoN24pXTsgfQo=", "[NaN,n:8000000000000000,n:405ec00000000000,n:4045000000000000,n:0000000000000000,n:4014000000000000,n:4014000000000000,n:3ff0000000000000,n:4014000000000000,n:403e000000000000,n:401c000000000000]")]
    [InlineData("number_parsefloat_prefix", "b09bdf275a97882faa34ee6fbe9fa45f2ab9a0256a06b583f182b0e971d3a841", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIFtOdW1iZXIucGFyc2VGbG9hdCgpLCBOdW1iZXIucGFyc2VGbG9hdCgnIFx1RkVGRi0wJyksIE51bWJlci5wYXJzZUZsb2F0KCcxMi41dGFpbCcpLCBOdW1iZXIucGFyc2VGbG9hdCgnMS4yNWUtMnRhaWwnKSwgTnVtYmVyLnBhcnNlRmxvYXQoJzQuNWUrdGFpbCcpLCBOdW1iZXIucGFyc2VGbG9hdCgnSW5maW5pdHl0YWlsJyksIE51bWJlci5wYXJzZUZsb2F0KCctSW5maW5pdHknKSwgTnVtYmVyLnBhcnNlRmxvYXQoJzB4MTAnKSwgTnVtYmVyLnBhcnNlRmxvYXQoLTAuMCksIE51bWJlci5wYXJzZUZsb2F0KDE1bildOyB9Cg==", "[NaN,n:8000000000000000,n:4029000000000000,n:3f8999999999999a,n:4012000000000000,n:7ff0000000000000,n:fff0000000000000,n:0000000000000000,n:0000000000000000,n:402e000000000000]")]
    [InlineData("number_parseint_bigint_radix", "435858c2316be1752fafcea8d7ede68088eb747931d70a6705c5ad51e88f0bfe", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgcmV0dXJuIE51bWJlci5wYXJzZUludCgnJywgMm4pOyB9IGNhdGNoIChlKSB7IHJldHVybiAoZSBhcyBhbnkpLm5hbWU7IH0gfQo=", "s:0054007900700065004500720072006F0072")]
    [InlineData("number_array", "9c87144826f30fcd1aa3e84714071132df30f4e3c830c107a6486132a710a6fd", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcihbNDJdKTsgfQo=", "n:4045000000000000")]
    [InlineData("number_empty_array", "33f152036e8e7564f75f6a9784b81e4d571b019bd33a75972963d250cdaf966e", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcihbXSk7IH0K", "n:0000000000000000")]
    [InlineData("number_nullable_array", "77daf02383f5365492e88cb0ee809c85f48c2a3773c76e434301c6b39d6db947", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcihbbnVsbF0pOyB9Cg==", "n:0000000000000000")]
    [InlineData("number_nested_array", "714ccdd263da0f23ef53cdaefc21e136d861a1ea6bd36af557d3c59033ef6881", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcihbWy00XV0pOyB9Cg==", "n:c010000000000000")]
    [InlineData("number_multiple_array", "9c9dc61f86a7955577c6a3f7025cce00d02c7881cd39ade291154ebf9a242772", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcihbMSwyXSk7IH0K", "NaN")]
    [InlineData("number_bytes", "d9c2ffc81e5a4e108d1612bcd7bb06d972347828be61179f6f7fe2e128b043dc", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcihuZXcgVWludDhBcnJheShbMjddKSk7IH0K", "n:403b000000000000")]
    [InlineData("number_date", "c28d5a73f56792de9886bbb150d1318cd3d71b0a050091389d9a943e348626a3", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcihuZXcgRGF0ZSgxMjUwKSk7IH0K", "n:4093880000000000")]
    [InlineData("number_plain_object", "fd6313afcf40d1a44d02d2b0604bc935b347cd2eb0579cd323bbe33ec08f2341", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcih7fSk7IH0K", "NaN")]
    [InlineData("number_regex", "ed11adf5fc0f687cca9fa60b8b41885bafc85e32dfc4f48f7da7b6dca9073eab", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcigvNDIvKTsgfQo=", "NaN")]
    [InlineData("number_alias_array", "01620f92b24b6618d65c4a72e0450d51428ced0bbeff3420f8af5f7dbf7fa05d", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY29uc3QgY29udmVydCA9IE51bWJlcjsgcmV0dXJuIGNvbnZlcnQoWzQyXSk7IH0K", "n:4045000000000000")]
    [InlineData("number_class_valueof", "7aca3710bb34124111c77a4e4c4aa4dc920e7c8f20d2d1303f4ce8bcf8467731", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgU2FtcGxlIHsgdmFsdWVPZigpIHsgcmV0dXJuIC0yMDsgfSB9IHJldHVybiBOdW1iZXIobmV3IFNhbXBsZSgpKTsgfQo=", "n:c034000000000000")]
    [InlineData("number_valueof_once", "f6dd5cc24acca7c9b181d0a2c389ccebcd03189adb9c2e9610da6d773ab8dfcb", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgY29uc3Qgbz17IHZhbHVlT2Y6ICgpID0+IHtzZWVuPXNlZW4rMTsgcmV0dXJuIDE2O30sIHRvU3RyaW5nOiAoKSA9PiB7c2Vlbj1zZWVuKzEwOyByZXR1cm4gJzE5Jzt9IH07IGNvbnN0IHJlc3VsdD1OdW1iZXIobyk7IHJldHVybiBbcmVzdWx0LHNlZW5dOyB9Cg==", "[n:4030000000000000,n:3ff0000000000000]")]
    [InlineData("number_valueof_fallback", "f29bcc350aa6733d3f2fb94740bfcbd9a9fd0f48e097721db2211a3d852da21d", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgY29uc3Qgbz17IHZhbHVlT2Y6ICgpID0+IHtzZWVuPXNlZW4qMTArMTsgcmV0dXJuIHt9O30sIHRvU3RyaW5nOiAoKSA9PiB7c2Vlbj1zZWVuKjEwKzI7IHJldHVybiAnMTUnO30gfTsgY29uc3QgcmVzdWx0PU51bWJlcihvKTsgcmV0dXJuIFtyZXN1bHQsc2Vlbl07IH0K", "[n:402e000000000000,n:4028000000000000]")]
    [InlineData("number_valueof_noncallable", "acc74baa1b0070b9ba364e95bd769ca284d6ff76b1063c3dd128fba71cd54cc5", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcih7dmFsdWVPZjogOCwgdG9TdHJpbmc6ICgpID0+ICcyNSd9KTsgfQo=", "n:4039000000000000")]
    [InlineData("number_valueof_bigint", "f64da853408b1192cf1e8bdbd48e969dfeb75fd6095b5a70bf890f053d4a2b80", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlcih7dmFsdWVPZjogKCkgPT4gOTAwNzE5OTI1NDc0MDk5NW59KTsgfQo=", "n:4340000000000002")]
    [InlineData("number_valueof_throw", "73d5b0163c16dc9e2548f91fc49fef7be85a67f19cef69a9ef2bf29edbe39daf", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgTnVtYmVyKHt2YWx1ZU9mOiAoKSA9PiB7IHRocm93IDIzOyB9fSk7IH0gY2F0Y2ggKGUpIHsgcmV0dXJuIGU7IH0gcmV0dXJuICdyZXR1cm5lZCc7IH0K", "n:4037000000000000")]
    [InlineData("number_hooks_typeerror", "f2e2ee66e97d8b6ebdf05d42632f7c3bdf57e92a12514bdcd699aca516c3c744", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgTnVtYmVyKHt2YWx1ZU9mOiAoKSA9PiAoe30pLCB0b1N0cmluZzogKCkgPT4gKHt9KX0pOyB9IGNhdGNoIChlKSB7IHJldHVybiAoZSBhcyBhbnkpLm5hbWU7IH0gcmV0dXJuICdyZXR1cm5lZCc7IH0K", "s:0054007900700065004500720072006F0072")]
    [InlineData("number_owned_hook_receiver", "21f0b787170478bf5d8022d2347be7ee0511f07b9153aab60b17292350c249d9", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsKICAgIGNvbnN0IHZhbHVlOiBhbnkgPSB7IGNvdW50OiAwLCBzdGFtcDogMTQgfTsKICAgIHZhbHVlLnZhbHVlT2YgPSBmdW5jdGlvbiAoKTogbnVtYmVyIHsgKHRoaXMgYXMgYW55KS5jb3VudCArPSAxOyByZXR1cm4gKHRoaXMgYXMgYW55KS5zdGFtcDsgfTsKICAgIHJldHVybiBOdW1iZXIodmFsdWUpICsgdmFsdWUuY291bnQ7Cn0K", "n:402e000000000000")]
    [InlineData("number_alias_class", "f306bdbf7a1ac251df410dac678d275025bd3b9fbd0f6685a3276cb81fc7b15f", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgU2FtcGxlIHsgdmFsdWVPZigpIHsgcmV0dXJuIDI5OyB9IH0gY29uc3QgY29udmVydCA9IE51bWJlcjsgcmV0dXJuIGNvbnZlcnQobmV3IFNhbXBsZSgpKTsgfQo=", "n:403d000000000000")]
    [InlineData("number_argument_order", "09e1b4b31ad76763f7513f520b89b23464602e98d662b1c555166506408846fa", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgZnVuY3Rpb24gZXh0cmEoKTphbnkge3NlZW49c2VlbioxMCsxO3JldHVybiAwO30gY29uc3Qgbz17dmFsdWVPZjooKT0+e3NlZW49c2VlbioxMCsyO3JldHVybiAnMzInO319OyBjb25zdCByZXN1bHQ9TnVtYmVyKG8sZXh0cmEoKSk7cmV0dXJuIFtyZXN1bHQsc2Vlbl07IH0K", "[n:4040000000000000,n:4028000000000000]")]
    [InlineData("parseint_array", "390350c4a71d01eec4c074c9a7446dad5b5c0ababc440740fb8ab08dc9933e19", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5wYXJzZUludChbJzEycHgnLCdpZ25vcmVkJ10pOyB9Cg==", "n:4028000000000000")]
    [InlineData("parseint_bytes", "0333f1c3ed699a01d0c6dd75a9d6978a521cd78ae8560dcbabefea45be5879fc", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5wYXJzZUludChuZXcgVWludDhBcnJheShbMTIsMzRdKSk7IH0K", "n:4028000000000000")]
    [InlineData("parseint_radix_array", "e733519b7e82720644635ada511a4bf81c11dbe65a44d98aa532e070dc168a24", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5wYXJzZUludCgnMTAxJywgWzJdKTsgfQo=", "n:4014000000000000")]
    [InlineData("parseint_class_tostring", "ad1bc8be6b16e3742cd9a35c8709b8328ecc5b96fc97c98a2fc5c6a14bd8ef4a", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgU2FtcGxlIHsgdG9TdHJpbmcoKSB7IHJldHVybiAnMTI5c3VmZml4JzsgfSB9IHJldHVybiBOdW1iZXIucGFyc2VJbnQobmV3IFNhbXBsZSgpKTsgfQo=", "n:4060200000000000")]
    [InlineData("parseint_radix_class_valueof", "338bfacf6b8ef764c26660d28a00689330ab24d1793da20b3d34a20c30d17883", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgUmFkaXggeyB2YWx1ZU9mKCkgeyByZXR1cm4gMjsgfSB9IHJldHVybiBOdW1iZXIucGFyc2VJbnQoJzEwMScsIG5ldyBSYWRpeCgpKTsgfQo=", "n:4014000000000000")]
    [InlineData("parseint_hook_order", "d1413b51d1953099ceacdc34c5e3641ce93849ecba28100352cacbd387d49ad8", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgY29uc3QgdGV4dD17dmFsdWVPZjooKT0+e3NlZW49c2VlbioxMCs4O3JldHVybiAnMDAwJzt9LHRvU3RyaW5nOigpPT57c2Vlbj1zZWVuKjEwKzE7cmV0dXJuICcxMDFyZXN0Jzt9fTtjb25zdCByYWRpeD17dG9TdHJpbmc6KCk9PntzZWVuPXNlZW4qMTArOTtyZXR1cm4gMTA7fSx2YWx1ZU9mOigpPT57c2Vlbj1zZWVuKjEwKzI7cmV0dXJuIDI7fX07Y29uc3QgcmVzdWx0PU51bWJlci5wYXJzZUludCh0ZXh0LHJhZGl4KTtyZXR1cm4gW3Jlc3VsdCxzZWVuXTsgfQo=", "[n:4014000000000000,n:4028000000000000]")]
    [InlineData("parseint_text_fallback", "d959251537d09c921c090785120e0e0a891fa2e1bf4f2e06e9d48a8a102cfa46", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgY29uc3Qgbz17dG9TdHJpbmc6KCk9PntzZWVuPXNlZW4qMTArMTtyZXR1cm4ge307fSx2YWx1ZU9mOigpPT57c2Vlbj1zZWVuKjEwKzI7cmV0dXJuICcxN3B4Jzt9fTtjb25zdCByZXN1bHQ9TnVtYmVyLnBhcnNlSW50KG8pO3JldHVybiBbcmVzdWx0LHNlZW5dOyB9Cg==", "[n:4031000000000000,n:4028000000000000]")]
    [InlineData("parseint_text_throw_shortcircuit", "c8d5b8f65c0889b4e5d2a7c6adedbe372419048fc1a783bce55b8a9bec06cf52", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgY29uc3Qgbz17dG9TdHJpbmc6KCk9Pnt0aHJvdyAyNTt9fTtjb25zdCByPXt2YWx1ZU9mOigpPT57c2Vlbj1zZWVuKzE7cmV0dXJuIDI7fX07dHJ5IHsgTnVtYmVyLnBhcnNlSW50KG8scik7IH0gY2F0Y2goZSkgeyByZXR1cm4gW2Usc2Vlbl07IH0gcmV0dXJuICdyZXR1cm5lZCc7IH0K", "[n:4039000000000000,n:0000000000000000]")]
    [InlineData("parseint_radix_throw_after_text", "d7242964f47eae5ca956beadbdacd576e8d34ce25970469be088b5d2747c0dc9", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgY29uc3Qgbz17dG9TdHJpbmc6KCk9PntzZWVuPXNlZW4rMTtyZXR1cm4gJzEwMSc7fX07Y29uc3Qgcj17dmFsdWVPZjooKT0+e3Rocm93IDE5O319O3RyeSB7IE51bWJlci5wYXJzZUludChvLHIpOyB9IGNhdGNoKGUpIHsgcmV0dXJuIFtlLHNlZW5dOyB9IHJldHVybiAncmV0dXJuZWQnOyB9Cg==", "[n:4033000000000000,n:3ff0000000000000]")]
    [InlineData("parseint_radix_hook_bigint", "99c05be63fddf41fb860891cb5c17bc0696c3e7e8857848e23bf49d5cb668445", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgTnVtYmVyLnBhcnNlSW50KCcxMDEnLHt2YWx1ZU9mOigpPT4ybn0pOyB9IGNhdGNoKGUpIHsgcmV0dXJuIChlIGFzIGFueSkubmFtZTsgfSByZXR1cm4gJ3JldHVybmVkJzsgfQo=", "s:0054007900700065004500720072006F0072")]
    [InlineData("parseint_radix_fallback", "e23989aef9cbd3c963fc797f8677eac23a4ff95fbfe1dbefa191d5554ffaea6c", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgY29uc3Qgcj17dmFsdWVPZjooKT0+e3NlZW49c2VlbioxMCsxO3JldHVybiB7fTt9LHRvU3RyaW5nOigpPT57c2Vlbj1zZWVuKjEwKzI7cmV0dXJuICcyJzt9fTtjb25zdCByZXN1bHQ9TnVtYmVyLnBhcnNlSW50KCcxMDEnLHIpO3JldHVybiBbcmVzdWx0LHNlZW5dOyB9Cg==", "[n:4014000000000000,n:4028000000000000]")]
    [InlineData("parsefloat_array", "2271cc8d9fad16be0890aea37a8623aa6456d7140e48438604d589da6160b176", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5wYXJzZUZsb2F0KFsnNC41bXMnLCd1bnVzZWQnXSk7IH0K", "n:4012000000000000")]
    [InlineData("parsefloat_bytes", "b4078b20cb603c9dee8689d319281d03a4da77bfdda0291d9b8654c692dad47d", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5wYXJzZUZsb2F0KG5ldyBVaW50OEFycmF5KFsxMiwzNF0pKTsgfQo=", "n:4028000000000000")]
    [InlineData("parsefloat_class_tostring", "2ef3a8732973d95b2ae8fa0dac867e0a3bfb84be32f0770a0adcd2efd5f1f25b", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgU2FtcGxlIHsgdG9TdHJpbmcoKSB7IHJldHVybiAnMy41dGFpbCc7IH0gfSByZXR1cm4gTnVtYmVyLnBhcnNlRmxvYXQobmV3IFNhbXBsZSgpKTsgfQo=", "n:400c000000000000")]
    [InlineData("parsefloat_text_fallback", "3b9a6cc2413c131e7de464339d301f689258fcd3acb2552e5ab0a8ebad9aeb1c", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgY29uc3Qgbz17dG9TdHJpbmc6KCk9PntzZWVuPXNlZW4qMTArMTtyZXR1cm4ge307fSx2YWx1ZU9mOigpPT57c2Vlbj1zZWVuKjEwKzI7cmV0dXJuICc2LjVtcyc7fX07Y29uc3QgcmVzdWx0PU51bWJlci5wYXJzZUZsb2F0KG8pO3JldHVybiBbcmVzdWx0LHNlZW5dOyB9Cg==", "[n:401a000000000000,n:4028000000000000]")]
    [InlineData("parsefloat_text_string_hint", "7dbb08a7753b27c286b275ca3b28310567cb614091f157fa90254cef09142b81", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgbGV0IHNlZW49MDsgY29uc3Qgbz17dG9TdHJpbmc6KCk9PntzZWVuPXNlZW4qMTArMTtyZXR1cm4gJzYuNW1zJzt9LHZhbHVlT2Y6KCk9PntzZWVuPXNlZW4qMTArMjtyZXR1cm4gJzcnO319O2NvbnN0IHJlc3VsdD1OdW1iZXIucGFyc2VGbG9hdChvKTtyZXR1cm4gW3Jlc3VsdCxzZWVuXTsgfQo=", "[n:401a000000000000,n:3ff0000000000000]")]
    [InlineData("parsefloat_text_throw", "e35e9c903d4d1ad591820499819a65d540610419d18fed3197c98df7de59c0dd", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgTnVtYmVyLnBhcnNlRmxvYXQoe3RvU3RyaW5nOigpPT57dGhyb3cgMzc7fX0pOyB9IGNhdGNoKGUpIHsgcmV0dXJuIGU7IH0gcmV0dXJuICdyZXR1cm5lZCc7IH0K", "n:4042800000000000")]
    [InlineData("parsefloat_hooks_typeerror", "4e658581e5d93dd6b1ac7c0687f24157506450248f2bb0fc8a33289cd2f4bc6e", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgdHJ5IHsgTnVtYmVyLnBhcnNlRmxvYXQoe3RvU3RyaW5nOigpPT4oe30pLHZhbHVlT2Y6KCk9Pih7fSl9KTsgfSBjYXRjaChlKSB7IHJldHVybiAoZSBhcyBhbnkpLm5hbWU7IH0gcmV0dXJuICdyZXR1cm5lZCc7IH0K", "s:0054007900700065004500720072006F0072")]
    [InlineData("parsefloat_tostring_noncallable", "5982fef2f1f68695f46d01903d9a36d75ebd17c1f1345c213d3654c06f6a4cc7", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIE51bWJlci5wYXJzZUZsb2F0KHt0b1N0cmluZzogNywgdmFsdWVPZjogKCkgPT4gJzI1LjVweCd9KTsgfQo=", "n:4039800000000000")]
    [InlineData("global_parser_controls", "1140625504dbfaf3fc54e43b6a85b2ab76b2891352836e82c598270503016fbf", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgcmV0dXJuIFtwYXJzZUludCgnMzFzJywxMCkscGFyc2VJbnQoJzB4MmEnKSxwYXJzZUZsb2F0KCcxMi41cycpXTsgfQo=", "[n:403f000000000000,n:4045000000000000,n:4029000000000000]")]
    public async Task RunExact(string id,string hash,string base64,string expected)
    {
        var source=Convert.FromBase64String(base64);
        Assert.Equal(hash,Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant());
        var dir=Path.Combine(Path.GetTempPath(),"ts342-durable-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string actual;
        try
        {
            var path=Path.Combine(dir,id+".ts");
            File.WriteAllBytes(path,source);
            await using var r=await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
            actual=Display(r.Invoke("main"));
        }
        finally {Directory.Delete(dir,true);}
        Assert.Equal(expected,actual);
    }

static string Number(double n) => double.IsNaN(n) ? "NaN" : $"n:{BitConverter.DoubleToInt64Bits(n):x16}";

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
