using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.Logging;

namespace Highball.Screens.Xaml;

/// A cab screen's layout, read from its XAML (a NewMotors pack's screen: a WPF UserControl of canvases, shapes, text and images) once
/// and kept: its elements as a tree (Element), each attribute a literal or a binding to a screen value (Value), each element's Tag (the
/// pack's own little language: Tag) and transforms read ahead. XamlDrawer draws it.
public sealed class XamlLayout
{
    /// Its outermost element (the UserControl's), and the folder its images are in (the root's Tag dir=, beside the file; else the
    /// file's own folder).
    public Element Root { get; }
    public string Images { get; }

    /// Its outermost Tag's own words (dial=, every=, ...).
    public IReadOnlyDictionary<string, string> Settings { get; }

    private static readonly Dictionary<string, XamlLayout?> Read = new(StringComparer.OrdinalIgnoreCase);

    private XamlLayout(Element root, string images, IReadOnlyDictionary<string, string> settings) =>
        (Root, Images, Settings) = (root, images, settings);

    /// A layout by its file, read the first time it's asked for; none where it isn't there or doesn't read (said in the log once).
    public static XamlLayout? Load(string path)
    {
        if (Read.TryGetValue(path, out var known))
            return known;
        XamlLayout? layout = null;
        try
        {
            var root = Element.Of(XElement.Load(path));
            var settings = new Dictionary<string, string>();
            foreach (var e in root.SelfAndBelow())
                if (e.Tag is { } tag)
                    foreach (var key in new[] { "dir", "dial", "every" })
                        if (tag.Words.TryGetValue(key, out var v))
                            settings.TryAdd(key, v);
            var images = Path.Combine(Path.GetDirectoryName(path)!, settings.TryGetValue("dir", out var dir) ? dir : "");
            layout = new XamlLayout(root, images, settings);
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            Log.Warn($"{path}: {e.Message}");
        }

        Read[path] = layout;
        return layout;
    }
}

/// A screen value an attribute's bound to ({Binding Name, StringFormat=..., FallbackValue=...}; Name empty: the item it's drawn for).
public sealed record Binding(string Name, string? Format, string? Fallback);

/// An attribute: as written, or bound.
public readonly record struct Value(string? Literal, Binding? Bound)
{
    public static Value Of(string text)
    {
        var t = text.Trim();
        if (!t.StartsWith("{Binding", StringComparison.Ordinal) || !t.EndsWith('}'))
            return new Value(text, null);
        // ({Binding X, StringFormat={}{0:0.0}, FallbackValue=0.0}: its parts split at the commas outside braces.)
        var inner = t["{Binding".Length..^1];
        var parts = new List<string>();
        var (depth, start) = (0, 0);
        for (var k = 0; k < inner.Length; k++)
        {
            depth += inner[k] == '{' ? 1 : inner[k] == '}' ? -1 : 0;
            if (inner[k] == ',' && depth == 0)
            {
                parts.Add(inner[start..k]);
                start = k + 1;
            }
        }

        parts.Add(inner[start..]);
        var (name, format, fallback) = ("", (string?)null, (string?)null);
        foreach (var raw in parts.Select(p => p.Trim()).Where(p => p.Length > 0))
            if (raw.StartsWith("StringFormat=", StringComparison.Ordinal))
            {
                var f = raw["StringFormat=".Length..];
                format = f.StartsWith("{}", StringComparison.Ordinal) ? f[2..] : f;
            }
            else if (raw.StartsWith("FallbackValue=", StringComparison.Ordinal))
                fallback = raw["FallbackValue=".Length..];
            else if (raw.StartsWith("Path=", StringComparison.Ordinal))
                name = raw[5..];
            else if (!raw.Contains('='))
                name = raw;
        return new Value(null, new Binding(name, format, fallback));
    }
}

/// A transform of an element's (its RenderTransform, a TransformGroup's in order): scale, turn (degrees) or move.
public sealed record Transform(char Kind, Value A, Value B);

/// A Tag condition: shown while (when) or unless (not) the value's one of the patterns (* anything after; empty, empty).
public sealed record Condition(string Name, bool When, string[] Patterns)
{
    public bool Holds(string? value)
    {
        var v = value ?? "";
        var any = Patterns.Any(p => p.EndsWith('*') ? v.StartsWith(p[..^1], StringComparison.Ordinal) : v == p);
        return When ? any : !any;
    }
}

/// An element's Tag, the pack's own words for its loader (key=value;...): when/not conditions, img=, text=, num=, speedo=, ...
public sealed class Tag
{
    public IReadOnlyDictionary<string, string> Words { get; }
    public IReadOnlyList<Condition> Conditions { get; }

    private Tag(Dictionary<string, string> words, List<Condition> conditions) => (Words, Conditions) = (words, conditions);

    public static Tag? Of(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.Contains('='))
            return null;
        var words = new Dictionary<string, string>();
        var conditions = new List<Condition>();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0)
                continue;
            var (key, value) = (part[..eq].Trim(), part[(eq + 1)..]);
            if (key is "when" or "not")
            {
                var colon = value.IndexOf(':');
                if (colon > 0)
                    conditions.Add(new Condition(value[..colon], key == "when", value[(colon + 1)..].Split('|')));
            }
            else
                words[key] = value;
        }

        return new Tag(words, conditions);
    }

    public string? this[string key] => Words.TryGetValue(key, out var v) ? v : null;

    public float Number(string key, float otherwise) =>
        Words.TryGetValue(key, out var v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : otherwise;
}

/// One element of a layout: its kind (Canvas, TextBlock, ...), its attributes, its children, its transforms, its Tag; an
/// ItemsControl's template for each of its items.
public sealed class Element
{
    public string Kind { get; private init; } = "";
    public string? Name { get; private init; }
    public Dictionary<string, Value> Attributes { get; } = new(StringComparer.Ordinal);
    public List<Element> Children { get; } = [];
    public List<Transform> Transforms { get; } = [];
    public Tag? Tag { get; private init; }
    public Element? ItemTemplate { get; private set; }

    public Value? this[string attribute] => Attributes.TryGetValue(attribute, out var v) ? v : null;

    public IEnumerable<Element> SelfAndBelow()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var e in c.SelfAndBelow())
                yield return e;
    }

    public static Element Of(XElement x)
    {
        var e = new Element
        {
            Kind = x.Name.LocalName,
            Name = (string?)x.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name"),
            Tag = Tag.Of((string?)x.Attribute("Tag")),
        };
        foreach (var a in x.Attributes())
            if (!a.IsNamespaceDeclaration && a.Name.LocalName is not ("Tag" or "Name" or "Class"))
                e.Attributes[a.Name.LocalName] = Value.Of(a.Value);
        foreach (var c in x.Elements())
        {
            var local = c.Name.LocalName;
            if (local.EndsWith(".RenderTransform", StringComparison.Ordinal) || local.EndsWith(".LayoutTransform", StringComparison.Ordinal))
                ReadTransforms(c, e.Transforms);
            else if (local == "ItemsControl.ItemTemplate")
                e.ItemTemplate = c.Descendants().FirstOrDefault(d => d.Name.LocalName == "DataTemplate")?.Elements().Select(Of).FirstOrDefault();
            else if (!local.Contains('.'))
                e.Children.Add(Of(c));
        }

        return e;
    }

    private static void ReadTransforms(XElement holder, List<Transform> into)
    {
        foreach (var t in holder.Elements())
            switch (t.Name.LocalName)
            {
                case "TransformGroup":
                    ReadTransforms(t, into);
                    break;
                case "ScaleTransform":
                    into.Add(new Transform('s', Value.Of((string?)t.Attribute("ScaleX") ?? "1"), Value.Of((string?)t.Attribute("ScaleY") ?? "1")));
                    break;
                case "RotateTransform":
                    into.Add(new Transform('r', Value.Of((string?)t.Attribute("Angle") ?? "0"), new Value("0", null)));
                    break;
                case "TranslateTransform":
                    into.Add(new Transform('t', Value.Of((string?)t.Attribute("X") ?? "0"), Value.Of((string?)t.Attribute("Y") ?? "0")));
                    break;
            }
    }
}
