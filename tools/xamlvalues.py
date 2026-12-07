"""Check XAML attribute values that WPF converts at RUNTIME (the XAML compiler does not reject them).

A bad FontWeight, enum name, colour, Thickness or GridLength compiles fine and then throws a
XamlParseException the first time the view is created. This checker knows the valid names for the common
properties and reports every value it cannot accept. It is a lookup table, not a WPF implementation:
unknown properties are skipped, so a clean run means "no known-bad values", not "proved correct".

usage: python3 -I xamlvalues.py FILE.xaml [FILE.xaml ...]
"""
import re
import sys
import xml.etree.ElementTree as ET

FONT_WEIGHTS = {"thin", "extralight", "ultralight", "light", "normal", "regular", "medium", "demibold", "semibold",
                "bold", "extrabold", "ultrabold", "black", "heavy", "extrablack", "ultrablack"}
ENUMS = {
    "FontStyle": {"normal", "italic", "oblique"},
    "FontStretch": {"ultracondensed", "extracondensed", "condensed", "semicondensed", "normal", "medium",
                    "semiexpanded", "expanded", "extraexpanded", "ultraexpanded"},
    "HorizontalAlignment": {"left", "center", "right", "stretch"},
    "HorizontalContentAlignment": {"left", "center", "right", "stretch"},
    "VerticalAlignment": {"top", "center", "bottom", "stretch"},
    "VerticalContentAlignment": {"top", "center", "bottom", "stretch"},
    "Visibility": {"visible", "hidden", "collapsed"},
    "Orientation": {"horizontal", "vertical"},
    "TextTrimming": {"none", "characterellipsis", "wordellipsis"},
    "TextWrapping": {"nowrap", "wrap", "wrapwithoverflow"},
    "TextAlignment": {"left", "right", "center", "justify"},
    "TextDecorations": {"none", "underline", "strikethrough", "baseline", "overline"},
    "ResizeMode": {"noresize", "canminimize", "canresize", "canresizewithgrip"},
    "WindowStyle": {"none", "singleborderwindow", "threedborderwindow", "toolwindow"},
    "WindowStartupLocation": {"manual", "centerscreen", "centerowner"},
    "WindowState": {"normal", "minimized", "maximized"},
    "VerticalScrollBarVisibility": {"disabled", "auto", "hidden", "visible"},
    "HorizontalScrollBarVisibility": {"disabled", "auto", "hidden", "visible"},
    "Stretch": {"none", "fill", "uniform", "uniformtofill"},
    "NumeralAlignment": {"normal", "proportional", "tabular"},
    "BitmapScalingMode": {"unspecified", "lowquality", "highquality", "linear", "fant", "nearestneighbor"},
    "TextFormattingMode": {"ideal", "display"},
    "TextRenderingMode": {"auto", "aliased", "grayscale", "cleartype"},
    "Cursor": {"none", "no", "arrow", "appstarting", "cross", "help", "ibeam", "sizeall", "sizenesw", "sizens",
               "sizenwse", "sizewe", "uparrow", "wait", "hand", "pen", "scrollns", "scrollwe", "scrollall",
               "scrolln", "scrolls", "scrollw", "scrolle", "scrollnw", "scrollne", "scrollsw", "scrollse", "arrowcd"},
    "TextAlignmentX": set(),
}
BRUSH_PROPS = {"Background", "Foreground", "BorderBrush", "Fill", "Stroke", "CaretBrush", "SelectionBrush"}
THICKNESS_PROPS = {"Margin", "Padding", "BorderThickness"}
DOUBLE_PROPS = {"Width", "Height", "MinWidth", "MinHeight", "MaxWidth", "MaxHeight", "FontSize", "Opacity",
                "Left", "Top", "SmallChange", "LargeChange", "Minimum", "Maximum", "StrokeThickness"}
BOOL_PROPS = {"Focusable", "IsHitTestVisible", "IsEnabled", "ShowInTaskbar", "ShowActivated", "Topmost",
              "AllowsTransparency", "UseLayoutRounding", "SnapsToDevicePixels", "ClipToBounds", "IsMoveToPointEnabled",
              "IsChecked", "IsReadOnly"}

NAMED_COLORS = set("""aliceblue antiquewhite aqua aquamarine azure beige bisque black blanchedalmond blue blueviolet
brown burlywood cadetblue chartreuse chocolate coral cornflowerblue cornsilk crimson cyan darkblue darkcyan
darkgoldenrod darkgray darkgreen darkkhaki darkmagenta darkolivegreen darkorange darkorchid darkred darksalmon
darkseagreen darkslateblue darkslategray darkturquoise darkviolet deeppink deepskyblue dimgray dodgerblue firebrick
floralwhite forestgreen fuchsia gainsboro ghostwhite gold goldenrod gray green greenyellow honeydew hotpink indianred
indigo ivory khaki lavender lavenderblush lawngreen lemonchiffon lightblue lightcoral lightcyan lightgoldenrodyellow
lightgray lightgreen lightpink lightsalmon lightseagreen lightskyblue lightslategray lightsteelblue lightyellow lime
limegreen linen magenta maroon mediumaquamarine mediumblue mediumorchid mediumpurple mediumseagreen mediumslateblue
mediumspringgreen mediumturquoise mediumvioletred midnightblue mintcream mistyrose moccasin navajowhite navy oldlace
olive olivedrab orange orangered orchid palegoldenrod palegreen paleturquoise palevioletred papayawhip peachpuff peru
pink plum powderblue purple red rosybrown royalblue saddlebrown salmon sandybrown seagreen seashell sienna silver
skyblue slateblue slategray snow springgreen steelblue tan teal thistle tomato transparent turquoise violet wheat
white whitesmoke yellow yellowgreen""".split())

NUM = r"[-+]?(\d+(\.\d*)?|\.\d+)([eE][-+]?\d+)?"


def local(name):
    return name.rsplit("}", 1)[-1]


def is_extension(value):
    return value.strip().startswith("{")


def check(prop, value):
    """Return an error string, or None when the value is acceptable or the property is not in the table."""
    prop = prop.split(".")[-1]
    v = value.strip()
    if is_extension(v) and not v.startswith("{}"):
        return None                                   # markup extension: resolved elsewhere
    if v.startswith("{}"):
        v = v[2:]
    if prop == "FontWeight":
        if v.lower() in FONT_WEIGHTS or (v.isdigit() and 1 <= int(v) <= 999):
            return None
        return f"'{v}' is not a WPF FontWeight (valid: {', '.join(sorted(FONT_WEIGHTS))} or 1-999)"
    if prop in ENUMS and ENUMS[prop]:
        if v.lower() in ENUMS[prop]:
            return None
        # Cursor / TextDecorations can legitimately be a list; accept comma separated valid names
        parts = [p.strip().lower() for p in v.split(",")]
        if prop == "TextDecorations" and all(p in ENUMS[prop] for p in parts):
            return None
        return f"'{v}' is not valid for {prop} (valid: {', '.join(sorted(ENUMS[prop]))})"
    if prop in BRUSH_PROPS:
        if re.fullmatch(r"#([0-9a-fA-F]{3}|[0-9a-fA-F]{4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})", v) or v.lower() in NAMED_COLORS:
            return None
        if re.fullmatch(r"sc#.*", v):
            return None
        return f"'{v}' is not a colour or brush"
    if prop in THICKNESS_PROPS or prop == "CornerRadius":
        parts = [p for p in re.split(r"[,\s]+", v) if p]
        if len(parts) in ((1, 2, 4) if prop != "CornerRadius" else (1, 4)) and all(re.fullmatch(NUM, p) for p in parts):
            return None
        return f"'{v}' is not a valid {prop}"
    if prop in DOUBLE_PROPS:
        if re.fullmatch(NUM, v) or v.lower() in ("auto", "nan"):
            return None
        return f"'{v}' is not a number"
    if prop in BOOL_PROPS:
        if v.lower() in ("true", "false"):
            return None
        return f"'{v}' is not True/False"
    return None


def grid_length(value):
    v = value.strip()
    if is_extension(v):
        return None
    if v.lower() == "auto" or v == "*" or re.fullmatch(NUM + r"\*?", v):
        return None
    return f"'{v}' is not a GridLength"


def main(paths):
    problems = 0
    for path in paths:
        root = ET.parse(path).getroot()
        for el in root.iter():
            tag = local(el.tag)
            if "." in tag:
                continue                              # property elements such as Grid.RowDefinitions
            attrs = {local(k) if not k.startswith("{http://schemas.microsoft.com/winfx/2006/xaml}") else "x:" + local(k): v
                     for k, v in el.attrib.items()}
            if tag == "Setter":
                prop, value = attrs.get("Property"), attrs.get("Value")
                if prop and value is not None:
                    err = check(prop, value)
                    if err:
                        problems += 1
                        print(f"{path}: Setter {prop}: {err}")
                continue
            if tag in ("ColumnDefinition", "RowDefinition"):
                key = "Width" if tag == "ColumnDefinition" else "Height"
                if key in attrs:
                    err = grid_length(attrs[key])
                    if err:
                        problems += 1
                        print(f"{path}: {tag}.{key}: {err}")
                for k in ("MinWidth", "MaxWidth", "MinHeight", "MaxHeight"):
                    if k in attrs:
                        err = check(k, attrs[k])
                        if err:
                            problems += 1
                            print(f"{path}: {tag}.{k}: {err}")
                continue
            for name, value in attrs.items():
                if name.startswith("x:") or name in ("Property", "Value", "TargetType", "Binding", "TargetName", "SourceName"):
                    continue
                err = check(name, value)
                if err:
                    problems += 1
                    print(f"{path}: <{tag} {name}=...>: {err}")
    print(f"checked {len(paths)} file(s): {problems} value problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
