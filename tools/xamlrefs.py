"""Check the references inside XAML files that WPF resolves only when the view is first created.

A {StaticResource} whose key does not exist (or is defined further down the file than its first use), a trigger whose
TargetName/SourceName names an element that is not in the template, a duplicate x:Key or a duplicate x:Name all compile
fine and then throw a XamlParseException when the window opens. This reads every *.xaml and reports them.

  * StaticResource: the key must be defined earlier in the same file (and not by an element that contains the reference),
    or in App.xaml. {DynamicResource} is looked up late and never throws, so it is only listed when the key is unknown.
  * TargetName / SourceName / x:Name: must exist in the same template (or, outside templates, in the same file).
  * x:Key must be unique inside one resource dictionary; x:Name unique inside one name scope.

usage: python3 tools/xamlrefs.py [REPOSITORY_ROOT]
"""
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path(__file__).resolve().parent.parent
X = "{http://schemas.microsoft.com/winfx/2006/xaml}"
SCOPES = {"ControlTemplate", "DataTemplate", "ItemsPanelTemplate", "HierarchicalDataTemplate"}
REF = re.compile(r"\{\s*(StaticResource|DynamicResource)\s+(?:ResourceKey\s*=\s*)?([^\s}]+)\s*\}")


def local(tag: str) -> str:
    return tag.split("}")[-1]


def collect_keys(root):
    keys = {}
    for node in root.iter():
        k = node.attrib.get(X + "Key")
        if k:
            keys.setdefault(k, 0)
    return set(keys)


def check(path: Path, app_keys: set) -> int:
    root = ET.parse(path).getroot()
    problems = 0

    # document order and ancestry
    order = {}
    parent = {}
    for i, node in enumerate(root.iter()):
        order[node] = i
    for p in root.iter():
        for c in p:
            parent[c] = p

    def ancestors(n):
        while n in parent:
            n = parent[n]
            yield n

    definitions = {}          # key -> list of defining nodes
    for node in root.iter():
        k = node.attrib.get(X + "Key")
        if k:
            definitions.setdefault(k, []).append(node)

    # duplicate keys inside one dictionary
    for key, nodes in definitions.items():
        seen = {}
        for n in nodes:
            owner = parent.get(n)
            if owner in seen:
                print(f"  {path.relative_to(ROOT)}: x:Key '{key}' is defined twice in the same resource dictionary")
                problems += 1
            seen[owner] = n

    # resource references
    for node in root.iter():
        for attr, value in node.attrib.items():
            for m in REF.finditer(value):
                kind, key = m.group(1), m.group(2).strip()
                if key.startswith("{"):          # {x:Static ...}
                    continue
                defs = definitions.get(key, [])
                if kind == "StaticResource":
                    ok = key in app_keys or any(
                        order[d] < order[node] and d not in set(ancestors(node)) and d is not node for d in defs)
                    if not ok:
                        why = "is not defined" if not defs and key not in app_keys else "is defined only after (or around) its use"
                        print(f"  {path.relative_to(ROOT)}: {attr}=\"{value}\" -> StaticResource '{key}' {why}")
                        problems += 1
                elif key not in app_keys and not defs:
                    print(f"  {path.relative_to(ROOT)}: {attr}=\"{value}\" -> DynamicResource '{key}' is not defined anywhere (it would silently do nothing)")
                    problems += 1

    # names: one scope per template, one for the rest of the file
    def names_in(scope_root):
        found, stack = [], [scope_root]
        while stack:
            n = stack.pop()
            for c in n:
                if local(c.tag) in SCOPES:
                    continue
                stack.append(c)
            nm = n.attrib.get(X + "Name") or n.attrib.get("Name")
            if nm:
                found.append(nm)
        return found

    def scopes():
        yield "the window", root
        for n in root.iter():
            if local(n.tag) in SCOPES:
                yield f"template at element #{order[n]}", n

    for label, scope_root in scopes():
        names = names_in(scope_root)
        for nm in set(names):
            if names.count(nm) > 1:
                print(f"  {path.relative_to(ROOT)}: x:Name '{nm}' is used more than once in {label}")
                problems += 1

    # trigger targets must exist in the enclosing template
    for tmpl in (n for n in root.iter() if local(n.tag) in SCOPES):
        names = set(names_in(tmpl))
        for node in tmpl.iter():
            for attr in ("TargetName", "SourceName"):
                t = node.attrib.get(attr)
                if t and t not in names:
                    print(f"  {path.relative_to(ROOT)}: {local(node.tag)} {attr}=\"{t}\" names an element that is not in the template")
                    problems += 1
    return problems


def main() -> int:
    files = sorted(p for p in ROOT.rglob("*.xaml") if "/obj/" not in p.as_posix() and "/bin/" not in p.as_posix())
    app = next((p for p in files if p.name == "App.xaml"), None)
    app_keys = collect_keys(ET.parse(app).getroot()) if app else set()
    total = 0
    for f in files:
        n = check(f, app_keys)
        total += n
        print(f"{f.relative_to(ROOT)}: {n} problem(s)")
    print(f"{total} reference problem(s) in {len(files)} file(s)")
    return 1 if total else 0


if __name__ == "__main__":
    sys.exit(main())
