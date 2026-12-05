using System.Numerics;
using System.Text.Json;
using Highball.Sim;

namespace Highball.World;

/// A vehicle model's live displays (<model>.gauges.json beside it: Tools/Vehicles/es44ah.py), each piece of them its own node in the
/// model (Gauge_<n>, beside Body), drawn with the body as its vehicle's readings (CabReadings) have them:
///   a readout's digits: each digit's node a quad on a glyph strip (vehicle_number.glsl: 0 to 9, blank, minus, point), its place (1
///   the ones) picking its glyph from the reading (its decimals the places after the point, its dot's node the point; a minus before
///   it where it's signed and below nought; too big, all nines; NaN, blank); one centred has its figures (and point) moved to the
///   middle of its places, and one fine shows a place after the point below its fine (each a place along its pitch: one place to the
///   next up, in the model's axes; its point's own place where the model has it, dotAt);
///   a piece shown only while its reading's as given (rounded);
///   a piece moved by its reading through its animation's frames (from: the reading at its first; step: the reading a frame; each
///   frame where it is from its first, and how it's turned from it, in the model's axes), between them or (held) at the last passed;
///   left out while its reading's below its hiddenBelow, where it has one (nothing to point at).
public sealed class Gauges
{
    public sealed record Readout(Reading Reading, int Decimals, bool Sign, (string Node, int Place)[] Slots, string? Dot, bool Centre = false,
        Vector3 Pitch = default, float DotAt = 0f, float Fine = 0f);

    public sealed record Shown(string Node, Reading Reading, int Is);

    public sealed record Moving(string Node, Reading Reading, float From, float Step, bool Held, (Vector3 At, Quaternion Turn)[] Keys,
        float HiddenBelow = float.NegativeInfinity);

    public required Readout[] Readouts { get; init; }
    public required Shown[] Shows { get; init; }
    public required Moving[] Moves { get; init; }

    /// Glyphs on a strip (vehicle_number.glsl's GlyphCells): blank, minus, point after the ten digits.
    public const int Blank = 10, Minus = 11, Point = 12;

    /// Whether a node's a gauge's piece (Gauge_<n>).
    public static bool IsGauge(string node) => node.StartsWith("Gauge_", StringComparison.Ordinal);

    /// A model's gauges, if it has any (its .gauges.json beside it; none, or one that won't read, none).
    public static Gauges? Of(string model)
    {
        var path = Path.ChangeExtension(model, ".gauges.json");
        if (!File.Exists(path))
            return null;
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        static Reading ReadingOf(JsonElement e) => Enum.Parse<Reading>(e.GetProperty("reading").GetString()!);
        return new Gauges
        {
            Readouts = [.. root.GetProperty("digits").EnumerateArray().Select(d => new Readout(ReadingOf(d), d.GetProperty("decimals").GetInt32(), d.GetProperty("sign").GetBoolean(),
                [.. d.GetProperty("slots").EnumerateArray().Select(s => (s.GetProperty("node").GetString()!, s.GetProperty("place").GetInt32()))],
                d.GetProperty("dot").ValueKind == JsonValueKind.String ? d.GetProperty("dot").GetString() : null,
                d.TryGetProperty("centre", out var centre) && centre.GetBoolean(),
                d.TryGetProperty("pitch", out var pitch) ? new Vector3([.. pitch.EnumerateArray().Select(v => v.GetSingle())]) : default,
                d.TryGetProperty("dotAt", out var dotAt) ? dotAt.GetSingle() : 0f,
                d.TryGetProperty("fine", out var fine) ? fine.GetSingle() : 0f))],
            Shows = [.. root.GetProperty("shows").EnumerateArray().Select(s => new Shown(s.GetProperty("node").GetString()!, ReadingOf(s), s.GetProperty("is").GetInt32()))],
            Moves = [.. root.GetProperty("moves").EnumerateArray().Select(m => new Moving(m.GetProperty("node").GetString()!, ReadingOf(m), m.GetProperty("from").GetSingle(),
                m.GetProperty("step").GetSingle(), m.GetProperty("held").GetBoolean(),
                [.. m.GetProperty("keys").EnumerateArray().Select(k => k.EnumerateArray().Select(v => v.GetSingle()).ToArray())
                    .Select(k => (new Vector3(k[0], k[1], k[2]), Quaternion.Normalize(new Quaternion(k[3], k[4], k[5], k[6]))))],
                m.TryGetProperty("hiddenBelow", out var below) ? below.GetSingle() : float.NegativeInfinity))],
        };
    }

    /// A reading's value (none: nought).
    public static float ValueOf(float[]? readings, Reading reading) => readings is null ? 0f : readings[(int)reading];

    /// How many places after the point a readout shows at a value (one more below its fine).
    public static int DecimalsAt(Readout readout, float value) =>
        readout.Fine > 0f && MathF.Abs(value) < readout.Fine ? readout.Decimals + 1 : readout.Decimals;

    /// A readout's figures at a value (its decimals' worth after the point, at least a nought before it; too big, all nines), and
    /// whether a minus goes before them.
    private static (string Figures, bool Minus) Figures(Readout readout, float value)
    {
        var decimals = DecimalsAt(readout, value);
        var most = Math.Pow(10.0, readout.Slots.Length) - 1.0;
        var scaled = (long)Math.Min(Math.Round(Math.Abs(value) * Math.Pow(10.0, decimals)), most);
        var figures = scaled.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(decimals + 1, '0');
        return (figures, readout.Sign && value < 0f && scaled > 0);
    }

    /// The glyph a readout's digit at a place shows (1 the ones; 0 its point).
    public static int Glyph(Readout readout, int place, float value)
    {
        if (float.IsNaN(value))
            return Blank;
        if (place == 0)
            return DecimalsAt(readout, value) > 0 ? Point : Blank;
        var (figures, minus) = Figures(readout, value);
        if (place <= figures.Length)
            return figures[^place] - '0';
        return place == figures.Length + 1 && minus ? Minus : Blank;
    }

    /// The room a shown point opens between the figures either side of it (places).
    private const float PointRoom = 0.3f;

    /// How far a readout's digit at a place is moved from where the model has it (0 its point): along its pitch, centred; where it
    /// shows its point (only where it moves its digits: it has a pitch), the figures before it moved up PointRoom and the point in
    /// the middle of the room.
    public static Vector3 Shift(Readout readout, int place, float value)
    {
        if (readout.Pitch == default || float.IsNaN(value))
            return Vector3.Zero;
        var (figures, minus) = Figures(readout, value);
        var decimals = DecimalsAt(readout, value);
        var room = decimals > 0 ? PointRoom : 0f;
        var shown = Math.Min(figures.Length + (minus ? 1 : 0), readout.Slots.Length);
        var centring = readout.Centre ? (readout.Slots.Length - shown - room) / 2f : 0f;
        var places = place == 0 ? decimals + 0.5f + room / 2f - readout.DotAt
            : place > decimals ? room
            : 0f;
        return readout.Pitch * (places + centring);
    }

    /// Where a moving piece is from its first frame, and how it's turned from it, at a reading.
    public static (Vector3 At, Quaternion Turn) Pose(Moving move, float value)
    {
        var last = move.Keys.Length - 1;
        if (last < 0)
            return (Vector3.Zero, Quaternion.Identity);
        var frame = float.IsNaN(value) || move.Step == 0f ? 0f : Math.Clamp((value - move.From) / move.Step, 0f, last);
        if (move.Held)
            return move.Keys[(int)MathF.Floor(frame + 1e-4f)];
        var k = Math.Min((int)frame, Math.Max(last - 1, 0));
        var f = last == 0 ? 0f : frame - k;
        var (a, b) = (move.Keys[k], move.Keys[Math.Min(k + 1, last)]);
        return (Vector3.Lerp(a.At, b.At, f), Quaternion.Slerp(a.Turn, b.Turn, f));
    }
}
