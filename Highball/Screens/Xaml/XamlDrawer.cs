using System.Globalization;
using System.Numerics;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Highball.App;
using RailWerkz.UI;
using RailWerkz.Vulkan;

namespace Highball.Screens.Xaml;

/// Draws a screen's layout (XamlLayout) on a draw list (a LiveScreen's), its bound attributes and Tag words read from the screen's values
/// (by name: a binding's, a Tag's; "@<Name>" a named element's text, as the pack's loader fills them): WPF's canvases, borders, stack
/// panels and view boxes laid out as WPF lays them, its shapes, text and images drawn, each under its transforms. Text's rasterized at
/// the size it's drawn. Its images are kept once loaded (Dispose lets them go).
public sealed unsafe class XamlDrawer : IDisposable
{
    /// A screen value by its name (none: the binding's fallback, or nothing).
    public delegate string? Values(string name);

    private readonly Dictionary<string, Rgba> _inks = new();
    private readonly Dictionary<string, (Texture2D Texture, ImTextureRef Ref, float2 Size)?> _images = new(StringComparer.OrdinalIgnoreCase);

    private static readonly CultureInfo C = CultureInfo.InvariantCulture;
    private static readonly float4? NoClip = new float4(-1e9f, -1e9f, 1e9f, 1e9f);

    /// A face's ImGui font, its pixel height (ImGui's size) to an em (WPF's font size), and its lines' spacing to an em.
    private sealed record Face(ImFontPtr Font, float PerEm, float Line);

    private static readonly Dictionary<string, Face> Faces = [];

    /// What a drawing's inside of: the layout, its values, the item an ItemsControl's drawing it for, and what text inherits.
    private readonly record struct Scope(XamlLayout Layout, Values Get, string? Item, string Family, string Weight, Rgba Ink, float Size);

    /// Draws a layout over the whole of a screen size big.
    public void Draw(ImDrawListPtr d, XamlLayout layout, Values values, float2 size)
    {
        var scope = new Scope(layout, values, null, "Arial", "Normal", Rgba.Black, 12f);
        Element(d, layout.Root, Matrix3x2.Identity, new Vector2(size.X, size.Y), scope, Vector2.Zero);
    }

    // ---- values -----------------------------------------------------------------------------------------------------------------

    private static string Str(Value? value, Scope s, string otherwise = "")
    {
        if (value is not { } v)
            return otherwise;
        if (v.Bound is not { } b)
            return v.Literal ?? otherwise;
        var got = b.Name.Length == 0 ? s.Item : s.Get(b.Name);
        if (got is null)
            return b.Fallback ?? otherwise;
        if (b.Format is { } format && double.TryParse(got, NumberStyles.Float, C, out var number))
            try
            {
                return string.Format(C, format.Contains('{') ? format : "{0:" + format + "}", number);
            }
            catch (FormatException)
            {
            }

        return got;
    }

    private static float Num(Value? value, Scope s, float otherwise = float.NaN) =>
        float.TryParse(Str(value, s), NumberStyles.Float, C, out var f) ? f : otherwise;

    private static float Num(Element e, string attribute, Scope s, float otherwise = float.NaN) => Num(e[attribute], s, otherwise);

    /// Four numbers (left, top, right, bottom) as WPF gives a margin: one for all, two (sides, ends), or four.
    private static Vector4 Thickness(Element e, string attribute, Scope s)
    {
        var parts = Str(e[attribute], s).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => float.TryParse(p, NumberStyles.Float, C, out var f) ? f : 0f).ToArray();
        return parts switch
        {
            [var a] => new Vector4(a),
            [var a, var b] => new Vector4(a, b, a, b),
            [var a, var b, var c, var d] => new Vector4(a, b, c, d),
            _ => Vector4.Zero,
        };
    }

    private static readonly Dictionary<string, uint> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["White"] = 0xFFFFFFFF, ["Black"] = 0xFF000000, ["Red"] = 0xFFFF0000, ["Yellow"] = 0xFFFFFF00, ["Lime"] = 0xFF00FF00,
        ["Green"] = 0xFF008000, ["Gray"] = 0xFF808080, ["Grey"] = 0xFF808080, ["Cyan"] = 0xFF00FFFF, ["Orange"] = 0xFFFFA500,
        ["Blue"] = 0xFF0000FF, ["LimeGreen"] = 0xFF32CD32, ["DarkGray"] = 0xFFA9A9A9, ["Silver"] = 0xFFC0C0C0, ["Magenta"] = 0xFFFF00FF,
        ["Transparent"] = 0x00FFFFFF,
    };

    /// A brush's colour (#AARRGGBB, #RRGGBB or a WPF colour's name); none, none.
    private static Rgba? Brush(Value? value, Scope s)
    {
        var text = Str(value, s).Trim();
        uint argb;
        if (text.StartsWith('#') && uint.TryParse(text[1..], NumberStyles.HexNumber, C, out var hex))
            argb = text.Length == 7 ? 0xFF000000 | hex : hex;
        else if (!Named.TryGetValue(text, out argb))
            return null;
        if (argb >> 24 == 0)
            return null;
        return new Rgba(((argb >> 16) & 0xFF) / 255f, ((argb >> 8) & 0xFF) / 255f, (argb & 0xFF) / 255f, (argb >> 24) / 255f);
    }

    /// Whether an element's shown: its Visibility Visible (or unsaid), its Tag's conditions all holding.
    private static bool Shown(Element e, Scope s)
    {
        if (e["Visibility"] is { } v && Str(v, s, "Visible") != "Visible")
            return false;
        return e.Tag is null || e.Tag.Conditions.All(c => c.Holds(s.Get(c.Name)));
    }

    // ---- layout -----------------------------------------------------------------------------------------------------------------

    /// An element drawn at a place in its parent (where its parent's laid it), under the parent's transform, given so much room.
    private void Element(ImDrawListPtr d, Element e, Matrix3x2 parent, Vector2 room, Scope s, Vector2 at)
    {
        if (!Shown(e, s))
            return;
        s = Inherit(e, s);
        var (w, h) = (Num(e, "Width", s), Num(e, "Height", s));
        var size = new Vector2(float.IsNaN(w) ? room.X : w, float.IsNaN(h) ? room.Y : h);
        var m = Local(e, s, size) * Matrix3x2.CreateTranslation(at) * parent;

        switch (e.Kind)
        {
            case "UserControl" or "Grid":
                foreach (var c in e.Children)
                    Element(d, c, m, size, s, Vector2.Zero);
                break;
            case "Viewbox":
                if (e.Children is [var only])
                {
                    var natural = Natural(only, s);
                    if (natural.X > 0f && natural.Y > 0f)
                        Element(d, only, Matrix3x2.CreateScale(size / natural) * m, natural, s, Vector2.Zero);
                }

                break;
            case "Canvas":
                if (Brush(e["Background"], s) is { } back && !float.IsNaN(w) && !float.IsNaN(h))
                    Fill(d, m, Box(0f, 0f, w, h), back);
                var clip = Str(e["ClipToBounds"], s) == "True" && !float.IsNaN(w) && !float.IsNaN(h);
                if (clip)
                {
                    var (lo, hi) = Bounds(m, Box(0f, 0f, w, h));
                    d.PushClipRect(new float2(lo.X, lo.Y), new float2(hi.X, hi.Y), true);
                }

                if (e.Tag?["num"] is { } num)
                    Glyphs(d, m, e, s, num, size);
                foreach (var c in e.Children)
                    Element(d, c, m, size, s, Place(c, s));
                if (clip)
                    d.PopClipRect();
                break;
            case "Border":
                Border(d, e, m, s, size);
                break;
            case "StackPanel":
                Stack(d, e, m, s, size);
                break;
            case "TextBlock":
                TextBlock(d, e, m, s, size, w);
                break;
            case "Rectangle" or "Ellipse":
                Shape(d, e, m, s, size);
                break;
            case "Line":
                if (Brush(e["Stroke"], s) is { } ink)
                    Stroke(d, m, [new Vector2(Num(e, "X1", s, 0f), Num(e, "Y1", s, 0f)), new Vector2(Num(e, "X2", s, 0f), Num(e, "Y2", s, 0f))],
                        ink, Num(e, "StrokeThickness", s, 1f), false);
                break;
            case "Path":
                PathShape(d, e, m, s);
                break;
            case "Image":
                Image(d, e, m, s, size);
                break;
            case "ItemsControl":
                if (e.ItemTemplate is { } template && e.Name is { } name && s.Get(name) is { } items)
                    foreach (var item in items.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        Element(d, template, m, size, s with { Item = item }, Vector2.Zero);
                break;
        }
    }

    /// What an element's text takes from it for itself and what's inside it.
    private static Scope Inherit(Element e, Scope s)
    {
        if (e["FontFamily"] is { } family)
            s = s with { Family = Str(family, s, s.Family) };
        if (e["FontWeight"] is { } weight)
            s = s with { Weight = Str(weight, s, s.Weight) };
        if (e["FontSize"] is { } size)
            s = s with { Size = Num(size, s, s.Size) };
        if (Brush(e["Foreground"], s) is { } ink)
            s = s with { Ink = ink };
        return s;
    }

    /// Where a canvas's child goes: its Canvas.Left and Canvas.Top, and its margin's start.
    private static Vector2 Place(Element c, Scope s)
    {
        var margin = Thickness(c, "Margin", s);
        return new Vector2(Num(c, "Canvas.Left", s, 0f) + margin.X, Num(c, "Canvas.Top", s, 0f) + margin.Y);
    }

    /// An element's own transform (its RenderTransform about its RenderTransformOrigin).
    private static Matrix3x2 Local(Element e, Scope s, Vector2 size)
    {
        if (e.Transforms.Count == 0)
            return Matrix3x2.Identity;
        var origin = Vector2.Zero;
        if (Str(e["RenderTransformOrigin"], s) is { Length: > 0 } o && o.Split(',') is [var ox, var oy])
            origin = new Vector2(float.Parse(ox, C), float.Parse(oy, C)) * size;
        var m = Matrix3x2.CreateTranslation(-origin);
        foreach (var t in e.Transforms)
            m *= t.Kind switch
            {
                's' => Matrix3x2.CreateScale(Num(t.A, s, 1f), Num(t.B, s, 1f)),
                'r' => Matrix3x2.CreateRotation(Num(t.A, s, 0f) * MathF.PI / 180f),
                _ => Matrix3x2.CreateTranslation(Num(t.A, s, 0f), Num(t.B, s, 0f)),
            };
        return m * Matrix3x2.CreateTranslation(origin);
    }

    /// An element's own size, as WPF would measure it, its margin in it: its Width and Height, a path's extent from nought, text's
    /// (wrapped, where it wraps, to the width it's given).
    private Vector2 Natural(Element e, Scope s, float across = float.NaN)
    {
        s = Inherit(e, s);
        var margin = Thickness(e, "Margin", s);
        var extra = new Vector2(margin.X + margin.Z, margin.Y + margin.W);
        var (w, h) = (Num(e, "Width", s), Num(e, "Height", s));
        if (!float.IsNaN(w) && !float.IsNaN(h))
            return new Vector2(w, h) + extra;
        Vector2 own;
        switch (e.Kind)
        {
            case "Path":
                own = PathData.Parse(Str(e["Data"], s)).SelectMany(f => f.Points).Aggregate(Vector2.Zero, Vector2.Max);
                break;
            case "TextBlock":
                var face = FaceOf(s);
                var text = TextOf(e, s);
                var padding = Thickness(e, "Padding", s);
                var room = across - margin.X - margin.Z - padding.X - padding.Z;
                var lines = Str(e["TextWrapping"], s) == "Wrap" && room > 0f ? Wrap(face, s.Size, text, room) : [text];
                own = new Vector2(lines.Max(l => TextWidth(face, s.Size, l)) + padding.X + padding.Z, lines.Count * s.Size * face.Line + padding.Y + padding.W);
                break;
            case "StackPanel":
                own = e.Children.Where(c => Shown(c, s)).Select(c => Natural(c, s)).Aggregate(Vector2.Zero, (a, b) => new Vector2(a.X + b.X, MathF.Max(a.Y, b.Y)));
                break;
            default:
                own = Vector2.Zero;
                break;
        }

        return new Vector2(float.IsNaN(w) ? own.X : w, float.IsNaN(h) ? own.Y : h) + extra;
    }

    /// A border: its background and edge, its child laid inside it (its margin and alignments).
    private void Border(ImDrawListPtr d, Element e, Matrix3x2 m, Scope s, Vector2 size)
    {
        var edge = Thickness(e, "BorderThickness", s).X;
        Element? child = e.Children is [var only] && Shown(only, s) ? only : null;
        if (float.IsNaN(Num(e, "Height", s)) && child is not null)
            size.Y = Natural(child, s).Y + 2f * edge;
        if (Brush(e["Background"], s) is { } back)
            Fill(d, m, Box(0f, 0f, size.X, size.Y), back);
        if (edge > 0f && Brush(e["BorderBrush"], s) is { } ink)
            Stroke(d, m, Box(edge / 2f, edge / 2f, size.X - edge / 2f, size.Y - edge / 2f), ink, edge, true);
        if (child is null)
            return;
        var inner = size - new Vector2(2f * edge);
        Aligned(d, child, m * Matrix3x2.Identity, s, new Vector2(edge), inner);
    }

    /// A child in a box (where it starts, how big): sized and placed by its alignments (stretched, unless it says otherwise) and margin.
    private void Aligned(ImDrawListPtr d, Element child, Matrix3x2 m, Scope s, Vector2 start, Vector2 box)
    {
        var cs = Inherit(child, s);
        var margin = Thickness(child, "Margin", cs);
        var natural = Natural(child, s, box.X);
        var (ha, va) = (Str(child["HorizontalAlignment"], cs, "Stretch"), Str(child["VerticalAlignment"], cs, "Stretch"));
        var room = new Vector2(box.X - margin.X - margin.Z, box.Y - margin.Y - margin.W);
        var (w, h) = (ha == "Stretch" ? room.X : natural.X - margin.X - margin.Z, va == "Stretch" ? room.Y : natural.Y - margin.Y - margin.W);
        var x = ha switch { "Center" => (room.X - w) / 2f, "Right" => room.X - w, _ => 0f };
        var y = va switch { "Center" => (room.Y - h) / 2f, "Bottom" => room.Y - h, _ => 0f };
        Element(d, child, m, new Vector2(w, h), s, start + new Vector2(margin.X + x, margin.Y + y));
    }

    /// A stack panel's children one after another across it (its own alignment within the room it's given).
    private void Stack(ImDrawListPtr d, Element e, Matrix3x2 m, Scope s, Vector2 size)
    {
        var shown = e.Children.Where(c => Shown(c, s)).ToList();
        var naturals = shown.Select(c => Natural(c, s)).ToList();
        var total = naturals.Sum(n => n.X);
        var x = Str(e["HorizontalAlignment"], s, "Left") switch { "Right" => size.X - total, "Center" => (size.X - total) / 2f, _ => 0f };
        for (var k = 0; k < shown.Count; k++)
        {
            Aligned(d, shown[k], m, s, new Vector2(x, 0f), new Vector2(naturals[k].X, size.Y));
            x += naturals[k].X;
        }
    }

    // ---- shapes -----------------------------------------------------------------------------------------------------------------

    private static Vector2[] Box(float x0, float y0, float x1, float y1) => [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];

    /// A rounded box's outline (each corner a quarter of an ellipse rx by ry).
    private static Vector2[] Rounded(float x0, float y0, float x1, float y1, float rx, float ry)
    {
        (rx, ry) = (MathF.Min(rx, (x1 - x0) / 2f), MathF.Min(ry, (y1 - y0) / 2f));
        if (rx <= 0f || ry <= 0f)
            return Box(x0, y0, x1, y1);
        var points = new List<Vector2>();
        foreach (var (cx, cy, from) in new[] { (x1 - rx, y0 + ry, -90f), (x1 - rx, y1 - ry, 0f), (x0 + rx, y1 - ry, 90f), (x0 + rx, y0 + ry, 180f) })
            for (var k = 0; k <= 6; k++)
            {
                var a = (from + 15f * k) * MathF.PI / 180f;
                points.Add(new Vector2(cx + rx * MathF.Cos(a), cy + ry * MathF.Sin(a)));
            }

        return [.. points];
    }

    private static Vector2[] Oval(float x0, float y0, float x1, float y1)
    {
        var (c, r) = (new Vector2(x0 + x1, y0 + y1) / 2f, new Vector2(x1 - x0, y1 - y0) / 2f);
        return Enumerable.Range(0, 40).Select(k => c + r * new Vector2(MathF.Cos(k * MathF.Tau / 40f), MathF.Sin(k * MathF.Tau / 40f))).ToArray();
    }

    private static float2[] Out(Matrix3x2 m, IEnumerable<Vector2> points) =>
        points.Select(p => Vector2.Transform(p, m)).Select(p => new float2(p.X, p.Y)).ToArray();

    /// How much a transform enlarges, on the whole (for line widths and text's size).
    private static float Scale(Matrix3x2 m) => MathF.Sqrt(MathF.Abs(m.GetDeterminant()));

    private static (Vector2 Lo, Vector2 Hi) Bounds(Matrix3x2 m, Vector2[] points)
    {
        var moved = points.Select(p => Vector2.Transform(p, m)).ToArray();
        return (moved.Aggregate(Vector2.Min), moved.Aggregate(Vector2.Max));
    }

    private static void Fill(ImDrawListPtr d, Matrix3x2 m, Vector2[] outline, Rgba colour, bool convex = true)
    {
        var points = Out(m, outline);
        if (convex)
            d.AddConvexPolyFilled(points, colour);
        else
            d.AddConcavePolyFilled(points, colour);
    }

    private static void Stroke(ImDrawListPtr d, Matrix3x2 m, Vector2[] line, Rgba colour, float width, bool closed) =>
        d.AddPolyline(Out(m, line), colour, closed ? ImDrawFlags.Closed : ImDrawFlags.None, width * Scale(m));

    /// A rectangle or ellipse: its fill, then its edge (inside its size, as WPF strokes a shape that fills its box).
    private static void Shape(ImDrawListPtr d, Element e, Matrix3x2 m, Scope s, Vector2 size)
    {
        var (rx, ry) = (Num(e, "RadiusX", s, 0f), Num(e, "RadiusY", s, 0f));
        Vector2[] Outline(float inset) => e.Kind == "Ellipse"
            ? Oval(inset, inset, size.X - inset, size.Y - inset)
            : Rounded(inset, inset, size.X - inset, size.Y - inset, MathF.Max(rx - inset, 0f), MathF.Max(ry - inset, 0f));
        if (size.X <= 0f || size.Y <= 0f)
            return;
        if (Brush(e["Fill"], s) is { } fill)
            Fill(d, m, Outline(0f), fill);
        var width = Num(e, "StrokeThickness", s, 1f);
        if (Brush(e["Stroke"], s) is { } ink && width > 0f)
            Stroke(d, m, Outline(width / 2f), ink, width, true);
    }

    private static void PathShape(ImDrawListPtr d, Element e, Matrix3x2 m, Scope s)
    {
        var figures = PathData.Parse(Str(e["Data"], s));
        var fill = Brush(e["Fill"], s);
        var ink = Brush(e["Stroke"], s);
        var width = Num(e, "StrokeThickness", s, 1f);
        foreach (var f in figures)
        {
            if (fill is { } colour && f.Points.Length >= 3)
                Fill(d, m, f.Points, colour, false);
            if (ink is { } line && width > 0f && f.Points.Length >= 2)
                Stroke(d, m, f.Points, line, width, f.Closed);
        }
    }

    // ---- images -----------------------------------------------------------------------------------------------------------------

    /// An image of the layout's (its folder's), loaded the first time it's drawn; none where it isn't there.
    private (Texture2D Texture, ImTextureRef Ref, float2 Size)? Picture(XamlLayout layout, string file) => Picture(Path.Combine(layout.Images, file));

    private (Texture2D Texture, ImTextureRef Ref, float2 Size)? Picture(string path)
    {
        if (_images.TryGetValue(path, out var known))
            return known;
        (Texture2D, ImTextureRef, float2)? made = null;
        if (File.Exists(path))
        {
            var texture = Texture2D.LoadFile(path, false, true);
            made = (texture, Game.Instance.AddTexture(texture), new float2(texture.Width, texture.Height));
        }

        _images[path] = made;
        return made;
    }

    /// An image file over the whole of a screen size big (a face under a layout); nothing where it isn't there.
    public void Picture(ImDrawListPtr d, string path, float2 size)
    {
        if (Picture(path) is { } picture)
            Quad(d, Matrix3x2.Identity, picture.Ref, 0f, 0f, size.X, size.Y);
    }

    private static void Quad(ImDrawListPtr d, Matrix3x2 m, ImTextureRef image, float x0, float y0, float x1, float y1)
    {
        var p = Out(m, Box(x0, y0, x1, y1));
        d.AddImageQuad(image, p[0], p[1], p[2], p[3], new float2(0f, 0f), new float2(1f, 0f), new float2(1f, 1f), new float2(0f, 1f), Rgba.White);
    }

    /// An Image: its Tag's img= stretched over it; a speedometer's needle (speedo=) turned to the speed (zero: its angle at nought,
    /// dpm: degrees a mile an hour, about pivot, a share of its size).
    private void Image(ImDrawListPtr d, Element e, Matrix3x2 m, Scope s, Vector2 size)
    {
        if (e.Tag?["img"] is not { } file || Picture(s.Layout, file) is not { } picture)
            return;
        if (e.Tag["speedo"] is not null)
        {
            var speed = float.TryParse(s.Get("nm.Speed"), NumberStyles.Float, C, out var mph) ? mph : 0f;
            var pivot = size * e.Tag.Number("pivot", 0.5f);
            var angle = (e.Tag.Number("zero", 0f) + e.Tag.Number("dpm", 0f) * speed) * MathF.PI / 180f;
            m = Matrix3x2.CreateRotation(angle, pivot) * m;
        }

        Quad(d, m, picture.Ref, 0f, 0f, size.X, size.Y);
    }

    /// A number drawn where the layout has digit images (num=: the value; set=: g_<set>_<0-9|dot|minus>.png, whose colour it's drawn in;
    /// colorprop= and cset=Colour:Set, the set while that value's that colour; gh=: the digits' height, in h=, the box's): in bold
    /// Arial, its digits gh high, in the middle of its box (the images themselves are small and soft).
    private void Glyphs(ImDrawListPtr d, Matrix3x2 m, Element e, Scope s, string name, Vector2 size)
    {
        var tag = e.Tag!;
        var set = tag["set"] ?? "W";
        if (tag["colorprop"] is { } prop && tag["cset"]?.Split(':') is [var colour, var other] && s.Get(prop) == colour)
            set = other;
        var text = s.Get(name) ?? "";
        if (text.Length == 0)
            return;
        var (box, high) = (tag.Number("h", size.Y), tag.Number("gh", size.Y));
        var face = FaceOf(s with { Family = "Arial", Weight = "Bold" });
        var em = high / DigitHeight;
        var width = TextWidth(face, em, text);
        // (The line's top: its digits' tops (an em's ascent less their height, below its top) gh under the box's middle's half of gh.)
        var top = (box - high) / 2f - (Ascent - DigitHeight) * em;
        Text(d, m, face, em, InkOf(s.Layout, set), new Vector2((size.X - width) / 2f, top), text);
    }

    /// Arial's digits' height and its ascent, over its em (ImGui places a line by the top of its whole height).
    private const float DigitHeight = 0.716f, Ascent = 0.905f;

    /// A digit set's colour: its 8's image's opaque pixels' mean (white where it isn't there).
    private Rgba InkOf(XamlLayout layout, string set)
    {
        var path = Path.Combine(layout.Images, $"g_{set}_8.png");
        if (_inks.TryGetValue(path, out var known))
            return known;
        var ink = Rgba.White;
        if (File.Exists(path))
        {
            var image = World.ModelTextures.Decode(path);
            double r = 0, g = 0, b = 0, n = 0;
            for (var k = 0; k < image.Rgba.Length; k += 4)
                if (image.Rgba[k + 3] > 200)
                    (r, g, b, n) = (r + image.Rgba[k], g + image.Rgba[k + 1], b + image.Rgba[k + 2], n + 1);
            if (n > 0)
                ink = new Rgba((float)(r / n / 255), (float)(g / n / 255), (float)(b / n / 255), 1f);
        }

        _inks[path] = ink;
        return ink;
    }

    // ---- text -------------------------------------------------------------------------------------------------------------------

    /// A text block's words: a named one's as the loader fills it ("@<Name>"), its Tag's text= (round=: to a whole number), its Text,
    /// or its runs'.
    private static string TextOf(Element e, Scope s)
    {
        if (e.Name is { } name && s.Get("@" + name) is { } filled)
            return filled;
        if (e.Tag?["text"] is { } bound)
        {
            var value = s.Get(bound) ?? "";
            if (e.Tag["round"] is not null && double.TryParse(value, NumberStyles.Float, C, out var number))
                return Math.Abs(Math.Round(number)).ToString("0", C);
            return value;
        }

        return e["Text"] is { } text ? Str(text, s) : string.Concat(e.Children.Where(c => c.Kind == "Run").Select(r => Str(r["Text"], s)));
    }

    private static Face FaceOf(Scope s)
    {
        var bold = s.Weight is "Bold" or "Black" or "ExtraBold" or "Heavy";
        var semi = s.Weight is "SemiBold" or "DemiBold" or "Medium";
        var (font, file) = s.Family.StartsWith("Segoe", StringComparison.OrdinalIgnoreCase)
            ? bold ? (Style.SystemBold, "segoeuib.ttf") : semi ? (Style.SystemSemibold, "seguisb.ttf") : (Style.SystemPlain, "segoeui.ttf")
            : bold || semi ? (Style.Screen, "arialbd.ttf") : (Style.ScreenPlain, "arial.ttf");
        if (!Faces.TryGetValue(file, out var face))
            Faces[file] = face = new Face(font, Metrics(file).PerEm, Metrics(file).Line);
        return face;
    }

    /// A Windows font's pixel height to an em (its ascent and descent over its em: ImGui sizes a font by its whole height, WPF by its em)
    /// and its lines' spacing to an em; as Arial's where it can't be read.
    private static (float PerEm, float Line) Metrics(string file)
    {
        try
        {
            var b = File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file));
            int U16(int at) => (b[at] << 8) | b[at + 1];
            short S16(int at) => (short)U16(at);
            int Table(string tag)
            {
                for (var k = 0; k < U16(4); k++)
                {
                    var at = 12 + 16 * k;
                    if (System.Text.Encoding.ASCII.GetString(b, at, 4) == tag)
                        return (b[at + 8] << 24) | (b[at + 9] << 16) | (b[at + 10] << 8) | b[at + 11];
                }

                throw new InvalidDataException(tag);
            }

            var (head, hhea) = (Table("head"), Table("hhea"));
            float em = U16(head + 18), ascent = S16(hhea + 4), descent = S16(hhea + 6), gap = S16(hhea + 8);
            return ((ascent - descent) / em, (ascent - descent + gap) / em);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or IndexOutOfRangeException or UnauthorizedAccessException)
        {
            return (1.117f, 1.149f);
        }
    }

    private static float TextWidth(Face face, float size, string text) =>
        text.Length == 0 ? 0f : face.Font.CalcTextSizeA(size * face.PerEm, float.MaxValue, 0f, text, default).X;

    /// A text block: its background, then its lines (wrapped to its width where it wraps), each placed by its alignment.
    private void TextBlock(ImDrawListPtr d, Element e, Matrix3x2 m, Scope s, Vector2 size, float width)
    {
        var text = TextOf(e, s);
        var padding = Thickness(e, "Padding", s);
        if (s.Family.StartsWith("Quartz", StringComparison.OrdinalIgnoreCase))
        {
            Segments(d, m, text, s, size);
            return;
        }

        var face = FaceOf(s);
        var room = float.IsNaN(width) && size.X <= 0f ? float.NaN : size.X - padding.X - padding.Z;
        var lines = Str(e["TextWrapping"], s) == "Wrap" && !float.IsNaN(room) ? Wrap(face, s.Size, text, room) : [text];
        var line = s.Size * face.Line;
        if (Brush(e["Background"], s) is { } back)
        {
            var w = float.IsNaN(room) ? lines.Max(l => TextWidth(face, s.Size, l)) + padding.X + padding.Z : size.X;
            Fill(d, m, Box(0f, 0f, w, lines.Count * line + padding.Y + padding.W), back);
        }

        var align = Str(e["TextAlignment"], s, "Left");
        for (var k = 0; k < lines.Count; k++)
        {
            var x = padding.X;
            if (!float.IsNaN(room) && align != "Left")
            {
                var spare = room - TextWidth(face, s.Size, lines[k]);
                x += align == "Center" ? spare / 2f : spare;
            }

            Text(d, m, face, s.Size, s.Ink, new Vector2(x, padding.Y + k * line), lines[k]);
        }
    }

    private static List<string> Wrap(Face face, float size, string text, float room)
    {
        var lines = new List<string>();
        var current = "";
        foreach (var word in text.Split(' '))
        {
            var tried = current.Length == 0 ? word : current + " " + word;
            if (current.Length > 0 && TextWidth(face, size, tried) > room)
            {
                lines.Add(current);
                current = word;
            }
            else
                current = tried;
        }

        lines.Add(current);
        return lines;
    }

    /// A line of text, its top-left at a place, drawn at the size it ends up and laid under the transform (its vertices moved).
    private static void Text(ImDrawListPtr d, Matrix3x2 m, Face face, float size, Rgba colour, Vector2 at, string text)
    {
        if (text.Length == 0)
            return;
        var k = MathF.Max(Scale(m), 0.01f);
        var first = d.VtxBuffer.Count;
        d.AddText(face.Font, size * face.PerEm * k, new float2(at.X * k, at.Y * k), colour, text, 0f, NoClip);
        var vertices = (ImDrawVert*)d.VtxBuffer.Data;
        var back = Matrix3x2.CreateScale(1f / k) * m;
        for (var i = first; i < d.VtxBuffer.Count; i++)
        {
            var p = Vector2.Transform(new Vector2(vertices[i].pos.X, vertices[i].pos.Y), back);
            vertices[i].pos = new float2(p.X, p.Y);
        }
    }

    /// The LED speedometer's figures (its Quartz MS face, which Windows hasn't): seven segments each, lit ones only, right to the box's
    /// right and in its middle.
    private static void Segments(ImDrawListPtr d, Matrix3x2 m, string text, Scope s, Vector2 box)
    {
        var size = s.Size;
        var (h, w, t, pitch) = (size * 0.72f, size * 0.46f, size * 0.085f, size * 0.78f);
        var y = (box.Y - h) / 2f;
        var x = box.X;
        // (Each digit's segments: a b c d e f g, as seven-segment displays name them.)
        string[] lit = ["abcdef", "bc", "abdeg", "abcdg", "bcfg", "acdfg", "acdefg", "abc", "abcdefg", "abcdfg"];
        for (var k = text.Length - 1; k >= 0; k--)
        {
            var c = text[k];
            if (c == '.')
            {
                x -= size * 0.22f;
                Fill(d, m, Box(x, y + h - t, x + t * 1.2f, y + h + t * 0.2f), s.Ink);
                continue;
            }

            x -= pitch;
            var segments = c == '-' ? "g" : char.IsDigit(c) ? lit[c - '0'] : "";
            var (l, r, top, mid, bottom) = (x + (pitch - w) / 2f, x + (pitch + w) / 2f, y, y + h / 2f, y + h);
            foreach (var seg in segments)
                Fill(d, m, seg switch
                {
                    'a' => Box(l + t, top, r - t, top + t),
                    'b' => Box(r - t, top + t * 0.6f, r, mid - t * 0.4f),
                    'c' => Box(r - t, mid + t * 0.4f, r, bottom - t * 0.6f),
                    'd' => Box(l + t, bottom - t, r - t, bottom),
                    'e' => Box(l, mid + t * 0.4f, l + t, bottom - t * 0.6f),
                    'f' => Box(l, top + t * 0.6f, l + t, mid - t * 0.4f),
                    _ => Box(l + t, mid - t / 2f, r - t, mid + t / 2f),
                }, s.Ink);
        }
    }

    public void Dispose()
    {
        foreach (var image in _images.Values)
            if (image is var (texture, reference, _))
            {
                Game.Instance.RemoveTexture(reference);
                Gpu.Defer(texture.Dispose);
            }

        _images.Clear();
    }
}

/// A path's geometry (WPF's mini-language: M, L, H, V, A, Z, absolute or relative) as figures of points, its arcs in short steps.
public static class PathData
{
    public sealed record Figure(Vector2[] Points, bool Closed);

    private static readonly Dictionary<string, List<Figure>> Parsed = [];

    public static List<Figure> Parse(string data)
    {
        if (Parsed.TryGetValue(data, out var known))
            return known;
        var figures = new List<Figure>();
        var points = new List<Vector2>();
        var tokens = Tokens(data).ToList();
        var (k, command, at, start) = (0, 'M', Vector2.Zero, Vector2.Zero);

        float Next() => float.Parse(tokens[k++], CultureInfo.InvariantCulture);
        bool HasNumber() => k < tokens.Count && !char.IsLetter(tokens[k][0]);
        void Close(bool closed)
        {
            if (points.Count > 0)
                figures.Add(new Figure([.. points], closed));
            points.Clear();
        }

        while (k < tokens.Count)
        {
            if (char.IsLetter(tokens[k][0]))
                command = tokens[k++][0];
            var relative = char.IsLower(command);
            var origin = relative ? at : Vector2.Zero;
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    Close(false);
                    at = origin + new Vector2(Next(), Next());
                    start = at;
                    points.Add(at);
                    command = relative ? 'l' : 'L';
                    break;
                case 'L':
                    at = origin + new Vector2(Next(), Next());
                    points.Add(at);
                    break;
                case 'H':
                    at = new Vector2((relative ? at.X : 0f) + Next(), at.Y);
                    points.Add(at);
                    break;
                case 'V':
                    at = new Vector2(at.X, (relative ? at.Y : 0f) + Next());
                    points.Add(at);
                    break;
                case 'A':
                    var (rx, ry, turn, large, sweep) = (Next(), Next(), Next(), Next() != 0f, Next() != 0f);
                    var end = origin + new Vector2(Next(), Next());
                    points.AddRange(Arc(at, end, rx, ry, turn, large, sweep));
                    at = end;
                    break;
                case 'Z':
                    at = start;
                    Close(true);
                    break;
                default:
                    k++;
                    break;
            }

            if (char.ToUpperInvariant(command) == 'Z' && HasNumber())
                command = 'L';
        }

        Close(false);
        Parsed[data] = figures;
        return figures;
    }

    private static IEnumerable<string> Tokens(string data)
    {
        var current = new System.Text.StringBuilder();
        foreach (var c in data)
        {
            if (char.IsLetter(c) && c is not ('e' or 'E'))
            {
                if (current.Length > 0)
                    yield return current.ToString();
                current.Clear();
                yield return c.ToString();
            }
            else if (c is ',' or ' ' || (c == '-' && current.Length > 0 && current[^1] is not ('e' or 'E')))
            {
                if (current.Length > 0)
                    yield return current.ToString();
                current.Clear();
                if (c == '-')
                    current.Append(c);
            }
            else
                current.Append(c);
        }

        if (current.Length > 0)
            yield return current.ToString();
    }

    /// An elliptical arc from one point to another (SVG's: its radii, turned so many degrees, the large or small way round, clockwise
    /// or not) as points along it, the first left out.
    private static IEnumerable<Vector2> Arc(Vector2 from, Vector2 to, float rx, float ry, float turn, bool large, bool sweep)
    {
        if (rx == 0f || ry == 0f || from == to)
        {
            yield return to;
            yield break;
        }

        var phi = turn * MathF.PI / 180f;
        var (cos, sin) = (MathF.Cos(phi), MathF.Sin(phi));
        var half = (from - to) / 2f;
        var p = new Vector2(cos * half.X + sin * half.Y, -sin * half.X + cos * half.Y);
        (rx, ry) = (MathF.Abs(rx), MathF.Abs(ry));
        var lambda = p.X * p.X / (rx * rx) + p.Y * p.Y / (ry * ry);
        if (lambda > 1f)
            (rx, ry) = (rx * MathF.Sqrt(lambda), ry * MathF.Sqrt(lambda));
        var num = rx * rx * ry * ry - rx * rx * p.Y * p.Y - ry * ry * p.X * p.X;
        var den = rx * rx * p.Y * p.Y + ry * ry * p.X * p.X;
        var co = MathF.Sqrt(MathF.Max(num / den, 0f)) * (large == sweep ? -1f : 1f);
        var c = new Vector2(co * rx * p.Y / ry, -co * ry * p.X / rx);
        var centre = new Vector2(cos * c.X - sin * c.Y, sin * c.X + cos * c.Y) + (from + to) / 2f;
        float Angle(Vector2 u, Vector2 v) => MathF.Atan2(u.X * v.Y - u.Y * v.X, Vector2.Dot(u, v));
        var a0 = Angle(Vector2.UnitX, new Vector2((p.X - c.X) / rx, (p.Y - c.Y) / ry));
        var da = Angle(new Vector2((p.X - c.X) / rx, (p.Y - c.Y) / ry), new Vector2((-p.X - c.X) / rx, (-p.Y - c.Y) / ry));
        if (!sweep && da > 0f)
            da -= MathF.Tau;
        else if (sweep && da < 0f)
            da += MathF.Tau;
        var steps = Math.Max(4, (int)MathF.Ceiling(MathF.Abs(da) / (MathF.PI / 24f)));
        for (var i = 1; i <= steps; i++)
        {
            var a = a0 + da * i / steps;
            var q = new Vector2(rx * MathF.Cos(a), ry * MathF.Sin(a));
            yield return new Vector2(cos * q.X - sin * q.Y, sin * q.X + cos * q.Y) + centre;
        }
    }
}
