"""Cross-checks the {Binding ...} paths of each XAML view against the members of its view model.

usage: python3 tools/bindingcheck.py [REPOSITORY_ROOT]

The compiler never looks at a binding path: a misspelt one only shows up at run time, as an empty text or a button that
does nothing. This reads each view model's source (CommunityToolkit conventions included: [ObservableProperty] _name ->
Name, [RelayCommand] void/Task DoIt[Async]() -> DoItCommand) and reports every binding whose first path segment is not a
member. Bindings with RelativeSource, ElementName or Source are skipped (they do not use the view model), and the content
of a DataTemplate is checked against the item class given below.
"""
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path(__file__).resolve().parent.parent

# view -> (view model file, class) and, for DataTemplate content, (item class file, class)
VIEWS = {
    "WinIsland.App/Views/IslandWindow.xaml": (("WinIsland.App/ViewModels/IslandViewModel.cs", "IslandViewModel"), None),
    "WinIsland.App/Views/TopBarWindow.xaml": (("WinIsland.App/ViewModels/TopBarViewModel.cs", "TopBarViewModel"), None),
    "WinIsland.App/Views/SettingsWindow.xaml": (
        ("WinIsland.App/ViewModels/SettingsViewModel.cs", "SettingsViewModel"),
        ("WinIsland.App/ViewModels/SettingsViewModel.cs", "ModuleToggle")),
    "WinIsland.Modules/Clock/ClockView.xaml": (("WinIsland.Modules/Clock/ClockViewModel.cs", "ClockViewModel"), None),
    "WinIsland.Modules/Music/MusicView.xaml": (("WinIsland.Modules/Music/MusicViewModel.cs", "MusicViewModel"), None),
    "WinIsland.Modules/Resources/ResourcesView.xaml": (("WinIsland.Modules/Resources/ResourcesViewModel.cs", "ResourcesViewModel"), None),
    "WinIsland.Modules/Todo/TodoView.xaml": (
        ("WinIsland.Modules/Todo/TodoViewModel.cs", "TodoViewModel"),
        ("WinIsland.Modules/Todo/TodoViewModel.cs", "TodoItemViewModel")),
}


def class_body(source: str, name: str) -> str:
    m = re.search(r"\bclass\s+" + re.escape(name) + r"\b[^{]*\{", source)
    if not m:
        raise SystemExit(f"class {name} not found")
    depth, i = 1, m.end()
    while depth and i < len(source):
        c = source[i]
        if c == "{":
            depth += 1
        elif c == "}":
            depth -= 1
        i += 1
    return source[m.end():i - 1]


TYPE = r"[\w<>\?\[\],\.\s]+?"


def members(path: str, cls: str) -> set:
    body = class_body((ROOT / path).read_text(encoding="utf-8"), cls)
    found = set()

    # [ObservableProperty] (other attributes may follow) private T _name [= ...];
    for m in re.finditer(r"\[ObservableProperty[^\]]*\](?:\s*\[[^\]]*\])*\s*(?:private|public|internal)\s+" + TYPE + r"\s+_?(\w+)\s*(?:=[^;]*)?;", body):
        n = m.group(1)
        found.add(n[0].upper() + n[1:])

    # [RelayCommand] (private|public) (void|Task|Task<T>) Name(...)
    for m in re.finditer(r"\[RelayCommand[^\]]*\]\s*(?:private|public|internal)?\s*(?:async\s+)?(?:void|Task(?:<[^>]+>)?)\s+(\w+)\s*\(", body):
        n = m.group(1)
        if n.endswith("Async"):
            n = n[:-5]
        found.add(n + "Command")

    # ordinary properties
    for m in re.finditer(r"\bpublic\s+(?:static\s+)?" + TYPE + r"\s+(\w+)\s*(?:\{|=>)", body):
        found.add(m.group(1))
    return found


BINDING = re.compile(r"\{Binding\s*([^}]*)\}")


def root_of(spec: str):
    """The first path segment of a binding, or None when the binding does not use the view model."""
    if re.search(r"RelativeSource|ElementName|Source\s*=", spec):
        return None
    first = spec.split(",")[0].strip()
    if not first or "=" in first and not first.lower().startswith("path"):
        # no positional path: look for Path=
        m = re.search(r"Path\s*=\s*([^,\s]+)", spec)
        if not m:
            return "."          # {Binding} or {Binding Converter=...}: the data context itself
        first = m.group(1)
    elif first.lower().startswith("path"):
        first = first.split("=", 1)[1].strip()
    if first.startswith("(") or first == ".":
        return None
    return re.split(r"[\.\[]", first)[0]


def style_keys_used_in_templates(root) -> set:
    """x:Key of every Style that an element inside a DataTemplate refers to (its DataTriggers bind to the item)."""
    keys = set()

    def walk(node, in_template):
        template = in_template or node.tag.split("}")[-1] == "DataTemplate"
        if template:
            for value in node.attrib.values():
                m = re.fullmatch(r"\{(?:StaticResource|DynamicResource)\s+(\w+)\}", value.strip())
                if m:
                    keys.add(m.group(1))
        for child in node:
            walk(child, template)

    walk(root, False)
    return keys


X_KEY = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"


def check(view: str, vm, item) -> int:
    vm_members = members(*vm)
    item_members = members(*item) if item else set()
    tree = ET.parse(ROOT / view)
    template_styles = style_keys_used_in_templates(tree.getroot()) if item else set()
    problems = 0
    checked = 0

    def walk(node, in_template):
        nonlocal problems, checked
        tag = node.tag.split("}")[-1]
        template = in_template or tag == "DataTemplate" or (tag == "Style" and node.attrib.get(X_KEY) in template_styles)
        for attr, value in node.attrib.items():
            for m in BINDING.finditer(value):
                root = root_of(m.group(1))
                if root is None or root == ".":
                    continue
                checked += 1
                pool = item_members if template else vm_members
                if root not in pool:
                    problems += 1
                    where = f"{item[1]}" if template else f"{vm[1]}"
                    print(f"  {view}: {attr}=\"{value}\" -> '{root}' is not a member of {where}")
        for child in node:
            walk(child, template)

    walk(tree.getroot(), False)
    print(f"{view}: {checked} binding(s) checked against {vm[1]}" + (f" / {item[1]}" if item else "") + f", {problems} problem(s)")
    return problems


def main() -> int:
    total = 0
    for view, (vm, item) in VIEWS.items():
        total += check(view, vm, item)
    print(f"{total} binding problem(s)")
    return 1 if total else 0


if __name__ == "__main__":
    sys.exit(main())
