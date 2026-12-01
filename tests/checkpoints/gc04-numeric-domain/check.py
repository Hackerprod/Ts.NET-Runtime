"""Assert exact case identities/multiplicity/outcomes. Assembly hashes are audited outside this helper."""
import sys
from collections import Counter

def tsv(path):
    with open(path, encoding="utf-8") as f:
        return [line.rstrip("\n").split("\t") for line in f if line.strip()]
mode, log = sys.argv[1:]
rows = tsv(log)
api = [r for r in rows if r[0] == "PUBLIC_API"]
expected_api = "false" if mode in ("stock", "absent") else "true"
assert api == [["PUBLIC_API", expected_api]], api
if mode == "absent":
    assert not any(r[0] == "CASE" for r in rows)
    expected_assemblies = None
else:
    actual = [tuple(r[1:]) for r in rows if r[0] == "CASE"]
    if mode in ("stock", "candidate"):
        col = 1 if mode == "stock" else 2
        spec = tsv("compiler.expected.tsv")
        actual_by_name = {name: value for file, name, value in actual if file == "compiler.ts"}
        expected = [("compiler.ts", r[0], actual_by_name[r[0]] if r[col] == "observe" else r[col]) for r in spec]
        assert all(r[2] in ("true", "false") for r in expected)
    else:
        expected = [tuple(r) for r in tsv("node.expected.tsv") if r[0] == mode]
        assert expected
    assert Counter(actual) == Counter(expected), (Counter(actual)-Counter(expected), Counter(expected)-Counter(actual))
    expected_assemblies = 7
assembly = [r for r in rows if r[0] == "ASSEMBLY"]
assert all(len(r) == 4 and r[3] for r in assembly), assembly
if expected_assemblies is not None:
    assert {r[1] for r in assembly} == {
        "TypeSharp.Hosting", "TypeSharp.IR", "TypeSharp.Interop", "TypeSharp.Semantics",
        "TypeSharp.Syntax", "TypeSharp.VM", "TypeSharp.Runtime"
    } and len(assembly) == expected_assemblies, assembly
