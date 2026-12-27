using System.Text.Json;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The railway signs' text (SignMeshes): laid out in Overpass Bold from its distance-field font (Content/Fonts/SignFont.png and .json, as
/// Tools/Signage/sign_font.py makes them: black, each glyph's alpha a half on its edge), each glyph a quad a hair off its sign's face, so
/// the models' pipeline (its alpha cut at a half) draws it sharp at any size. Read the first time it's wanted, once; none where it won't read.
public static class SignText
{
    /// Where a line of a sign's text goes on a face of it (the sign's own axes, metres): the middle of its box, the way it's read across
    /// and up, the way its face faces, and how wide and high the box is (its height the capitals'). Which line of the sign's text it is
    /// (from 1), and how it goes there (Place).
    public sealed record Area(int Line, float3 Centre, float3 Right, float3 Up, float3 Normal, float Width, float Height, Place Place);

    /// What a sign's model has at a text quad, as its material's name says: "Text 2" a line of the sign's own text; "Text 1 Stacked" its
    /// letters one under another; "Text 1 Alone" where line 1 goes when it's the only one; "Rule" a line drawn between two lines, where
    /// both are there; "Say Red|STOP" ("Say Red Stacked|STOP") words that never change, in an ink (Inks).
    public sealed record Place(int Line, bool Stacked = false, bool Alone = false, bool Rule = false, string? Words = null, string Ink = "Black");

    /// The place a material's name marks, or null for a material that's no text's.
    public static Place? PlaceOf(string material)
    {
        if (material == "Rule")
            return new Place(2, Rule: true);
        var bar = material.IndexOf('|');
        var marks = (bar < 0 ? material : material[..bar]).Split(' ');
        var stacked = marks.Length == 3 && marks[2] == "Stacked";
        return marks switch
        {
            ["Text", var number, ..] when bar < 0 && int.TryParse(number, out var line) && line >= 1 => new Place(line, stacked, marks.Length == 3 && marks[2] == "Alone"),
            ["Say", var ink, ..] when bar > 0 => new Place(0, stacked, Words: material[(bar + 1)..], Ink: ink),
            _ => null,
        };
    }

    /// How far off its face the text stands (metres).
    private const float Lift = 0.0015f;

    private sealed record Glyph(float Advance, float4? Box, float4 Uv);

    private sealed record Font(float CapHeight, Dictionary<char, Glyph> Glyphs, ModelFile.Look Look);

    private static readonly Lazy<Font?> Loaded = new(Load);

    /// The look the text's drawn with (its font's image), if it read.
    public static ModelFile.Look? Look => Loaded.Value?.Look;

    /// The font's image in the other inks (Content/Fonts/SignFont<ink>.png), each read the first time it's wanted.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<ModelFile.Look?>> Inks = new();

    /// The look text's drawn with in an ink; the plain one's (black) where that ink won't read.
    public static ModelFile.Look? InkOf(string ink) => ink == "Black" ? Look : Inks.GetOrAdd(ink, i => new Lazy<ModelFile.Look?>(() =>
    {
        try
        {
            return new ModelFile.Look($"Sign Text {i}", new float4(1f, 1f, 1f, 1f), File.ReadAllBytes(ContentPath.Get($"Fonts/SignFont{i}.png")), $"SignFont{i}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Sign text: {e.Message}");
            return Look;
        }
    })).Value;

    private static Font? Load()
    {
        try
        {
            var png = File.ReadAllBytes(ContentPath.Get("Fonts/SignFont.png"));
            using var json = JsonDocument.Parse(File.ReadAllBytes(ContentPath.Get("Fonts/SignFont.json")));
            var root = json.RootElement;
            var size = root.GetProperty("size"u8);
            var (width, height) = (size[0].GetSingle(), size[1].GetSingle());
            var glyphs = new Dictionary<char, Glyph>();
            foreach (var g in root.GetProperty("glyphs"u8).EnumerateObject())
            {
                var code = (char)int.Parse(g.Name, System.Globalization.CultureInfo.InvariantCulture);
                var advance = g.Value.GetProperty("advance"u8).GetSingle();
                float4? box = null;
                var uv = default(float4);
                if (g.Value.TryGetProperty("box"u8, out var b) && g.Value.TryGetProperty("pixels"u8, out var p))
                {
                    box = new float4(b[0].GetSingle(), b[1].GetSingle(), b[2].GetSingle(), b[3].GetSingle());
                    uv = new float4(p[0].GetSingle() / width, p[1].GetSingle() / height, p[2].GetSingle() / width, p[3].GetSingle() / height);
                }

                glyphs[code] = new Glyph(advance, box, uv);
            }

            return new Font(root.GetProperty("capHeight"u8).GetSingle(), glyphs, new ModelFile.Look("Sign Text", new float4(1f, 1f, 1f, 1f), png, "SignFont"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            Log.Warn($"Sign text: {e.Message}");
            return null;
        }
    }

    /// A line of text laid in an area: its capitals the area's height, made narrower (all of it) where it'd be wider than the area,
    /// centred both ways; a character the font hasn't, left out. Stacked, its letters go one under another down the area's middle, as big
    /// as its width and height let them all be. None where there's nothing to draw.
    public static ModelFile.Shape? Lay(string text, Area area)
    {
        if (Loaded.Value is not { } font || string.IsNullOrWhiteSpace(text))
            return null;
        var glyphs = text.Trim().Select(c => font.Glyphs.GetValueOrDefault(c)).OfType<Glyph>().ToList();
        var wide = glyphs.Sum(g => g.Advance);
        if (wide <= 0f)
            return null;
        var (positions, normals, uvs, indices) = (new List<float3>(), new List<float3>(), new List<float2>(), new List<uint>());
        // (A glyph's quad: its origin's place on the area from the middle of it, and its size across and up.)
        void Put(Glyph g, float x, float y, float across, float up)
        {
            if (g.Box is not { } box)
                return;
            var first = (uint)positions.Count;
            var origin = area.Centre + area.Right * x + area.Up * y + area.Normal * Lift;
            float3 At(float a, float b) => origin + area.Right * (a * across) + area.Up * (b * up);
            positions.AddRange([At(box.X, box.Y), At(box.Z, box.Y), At(box.Z, box.W), At(box.X, box.W)]);
            normals.AddRange([area.Normal, area.Normal, area.Normal, area.Normal]);
            // (The image's rows run down: its box's top is the glyph's.)
            uvs.AddRange([new float2(g.Uv.X, g.Uv.W), new float2(g.Uv.Z, g.Uv.W), new float2(g.Uv.Z, g.Uv.Y), new float2(g.Uv.X, g.Uv.Y)]);
            indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }

        ModelFile.Shape? Made() => indices.Count == 0 ? null : new ModelFile.Shape([.. positions], [.. normals], [.. uvs], [.. indices]);
        if (area.Place.Stacked)
        {
            // (Each letter's step down: its capital's height and a gap; the capitals no taller than the area's width lets a wide one be.)
            var step = Math.Min(area.Height / glyphs.Count, area.Width / WideLetter * LetterStep);
            var size = step / LetterStep / font.CapHeight;
            for (var k = 0; k < glyphs.Count; k++)
                Put(glyphs[k], -glyphs[k].Advance * size * 0.5f, ((glyphs.Count - 1) * 0.5f - k) * step - step / LetterStep * 0.5f, size, size);
            return Made();
        }

        // (Ems to metres: the capitals' height the area's, unless that makes it too wide.)
        var scale = area.Height / font.CapHeight;
        var squeeze = Math.Min(1f, area.Width / (wide * scale));
        var across = scale * squeeze;
        var pen = -wide * 0.5f;
        foreach (var g in glyphs)
        {
            Put(g, pen * across, -area.Height * 0.5f, across, scale);
            pen += g.Advance;
        }

        return Made();
    }

    /// Stacked letters: how far one's step down is, in capitals' heights, and how much of the area's width a capital's height may be.
    private const float LetterStep = 1.3f, WideLetter = 0.8f;

    /// A rule filling an area (in the text's own look: all of it from the middle of the font's upright bar, solid ink).
    public static ModelFile.Shape? RuleOf(Area area)
    {
        if (Loaded.Value?.Glyphs.GetValueOrDefault('|') is not { Box: not null } solid)
            return null;
        var uv = new float2((solid.Uv.X + solid.Uv.Z) * 0.5f, (solid.Uv.Y + solid.Uv.W) * 0.5f);
        var (x, y, middle) = (area.Right * (area.Width * 0.5f), area.Up * (area.Height * 0.5f), area.Centre + area.Normal * Lift);
        return new ModelFile.Shape([middle - x - y, middle + x - y, middle + x + y, middle - x + y], [area.Normal, area.Normal, area.Normal, area.Normal],
            [uv, uv, uv, uv], [0, 1, 2, 0, 2, 3]);
    }

    /// The areas a sign's text quads mark (a shape of a text's material: each face's quad, told apart by which way it faces).
    public static List<Area> AreasOf(Place place, ModelFile.Shape shape)
    {
        var areas = new List<Area>();
        var faces = new List<(float3 Normal, List<float3> Corners)>();
        for (var k = 0; k < shape.Positions.Length; k++)
        {
            var n = shape.Normals[k];
            var face = faces.FindIndex(f => Dot(f.Normal, n) > 0.99f);
            if (face < 0)
                faces.Add((n, [shape.Positions[k]]));
            else
                faces[face].Corners.Add(shape.Positions[k]);
        }

        foreach (var (normal, corners) in faces)
        {
            // (Read across: up's cross the way it faces, up as near the sign's up as the face lets it be.)
            var up = Normalize(new float3(0f, 1f, 0f) - normal * normal.Y);
            var right = Cross(up, normal);
            var centre = corners.Aggregate(new float3(0f, 0f, 0f), (a, b) => a + b) * (1f / corners.Count);
            var xs = corners.Select(c => Dot(c - centre, right)).ToList();
            var ys = corners.Select(c => Dot(c - centre, up)).ToList();
            var middle = centre + right * ((xs.Max() + xs.Min()) * 0.5f) + up * ((ys.Max() + ys.Min()) * 0.5f);
            areas.Add(new Area(place.Line, middle, right, up, normal, xs.Max() - xs.Min(), ys.Max() - ys.Min(), place));
        }

        return areas;
    }

    private static float Dot(float3 a, float3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static float3 Cross(float3 a, float3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static float3 Normalize(float3 v)
    {
        var length = MathF.Sqrt(Dot(v, v));
        return length > 1e-6f ? v * (1f / length) : new float3(0f, 0f, 1f);
    }
}
