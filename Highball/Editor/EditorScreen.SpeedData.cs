using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static Highball.World.TrackNetwork;
using static RailWerkz.UI.Style;

using Piece = (Highball.World.TrackSegment Segment, bool Forward, double From, double Start, double End);

namespace Highball.Editor;

/// Speeds by class and direction on a run (its Inspector's rows): a passenger and a freight limit for the run, both ways or only A to
/// B or B to A, kept as a speed range over the run (World.LineData; the run's own limit is the fastest any train goes, a range brings a
/// class or a way down from it). And speed signs made from the speeds: along every stretch of a line's track, a sign where the limit a
/// train's held to changes, for each way, on its right, facing it; made again from the data each time (the line's made ones taken
/// away first).
public sealed partial class EditorScreen
{
    private readonly ImInputString _runPassenger = new(8, ""u8), _runFreight = new(8, ""u8);
    private LineWay _runWay = LineWay.Both;

    /// The ranges over a run: those whose ends are both on it (as the run's rows set them).
    private List<SpeedRange> RangesOn(List<TrackSegment> run) =>
        [.. Lines.Ranges.Where(r => run.Any(s => s.Part.DistanceTo(r.From) < LineData.OnTrack) && run.Any(s => s.Part.DistanceTo(r.To) < LineData.OnTrack))];

    private void RunSpeedRows(List<TrackSegment> selected, float width)
    {
        var (run, a, b) = RunOf(selected[0]);
        var c = CultureInfo.InvariantCulture;
        Heading("Speeds by class");
        var on = RangesOn(run);
        if (on.Count > 0)
            Rows("##runranges", [.. on.Select(r => ($"{(r.Way == LineWay.Both ? "Both ways" : (Near(r.From, (a.X, a.Z)) < Near(r.To, (a.X, a.Z))) == (r.Way == LineWay.Forward) ? "A to B" : "B to A")}",
                $"Passenger {(r.Passenger is { } p ? Units.Speed(p / Units.MphPerMetrePerSecond) : "-")}, freight {(r.Freight is { } f ? Units.Speed(f / Units.MphPerMetrePerSecond) : "-")}"))], width);
        var half = (width - S(8f)) * 0.5f;
        ImGui.SetNextItemWidth(half);
        ImGui.InputText($"##runpassenger", _runPassenger, ImGuiInputTextFlags.CharsDecimal, null, IntPtr.Zero);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(half);
        ImGui.InputText($"##runfreight", _runFreight, ImGuiInputTextFlags.CharsDecimal, null, IntPtr.Zero);
        ImGui.TextColored(TextDim.Float4, $"Passenger, freight ({SpeedUnit})");
        var third = new float2((width - S(16f)) / 3f, 0f);
        foreach (var (way, label) in (ReadOnlySpan<(LineWay, string)>)[(LineWay.Both, "Both ways"), (LineWay.Forward, "A to B"), (LineWay.Backward, "B to A")])
        {
            if (way != LineWay.Both)
                ImGui.SameLine();
            if (Segment($"{label}##runway", _runWay == way, third, Accent))
                _runWay = way;
        }

        var (passenger, freight) = (UserSpeed(_runPassenger.ToString()), UserSpeed(_runFreight.ToString()));
        ImGui.BeginDisabled(passenger is null && freight is null);
        if (ImGui.Button("Set for this run##runrange", new float2(half, 0f)))
        {
            var line = run[0].Name ?? "";
            var way = _runWay;
            // (A range set here replaces the run's own range for the same way.)
            ChangeLines(d =>
            {
                d.Ranges.RemoveAll(r => on.Any(o => o.Id == r.Id) && r.Way == way);
                d.Ranges.Add(new SpeedRange(d.NextId++, line, (a.X, a.Z), (b.X, b.Z), passenger, freight, way, "run"));
            });
        }

        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(on.Count == 0);
        if (ImGui.Button("Clear for this run##runrangeclear", new float2(half, 0f)))
            ChangeLines(d => d.Ranges.RemoveAll(r => on.Any(o => o.Id == r.Id)));
        ImGui.EndDisabled();
    }

    private static double Near((double X, double Z) a, (double X, double Z) b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z);

    private static string SpeedSignKey(string line) => "Speed|" + line;

    /// The speed signs for a line made again from its speeds (its loaded track).
    private void MakeSpeedSigns(string line)
    {
        if (_world.Terrain is not { } terrain)
            return;
        var height = HeightAt(terrain.Source);
        var made = 0;
        ChangeTrackAndLines(d =>
        {
            RemoveMadeSigns(d, SpeedSignKey(line));
            var ids = LineData.Of(d.AutoSigns, SpeedSignKey(line));
            var seen = new HashSet<TrackSegment>();
            foreach (var start in _world.Track.Segments.Values.Where(s => string.Equals(s.Name, line, StringComparison.OrdinalIgnoreCase) && s.TrackType is not ("Yard" or "Industry")).ToList())
            {
                if (seen.Contains(start))
                    continue;
                // (The stretch through it, straight on both ways while it's the line's: from its far end back, then on.)
                List<(TrackSegment Segment, TrackPart Part)> Way(bool forward) =>
                    [.. Walk(start, forward ? 1.0 : 0.0, forward).Skip(1).TakeWhile(w => string.Equals(w.Segment.Name, line, StringComparison.OrdinalIgnoreCase) && !seen.Contains(w.Segment) && w.Segment != start)];
                var back = Way(false);
                var on = Way(true);
                var path = back.AsEnumerable().Reverse().Select(w => (Segment: w.Segment, Part: w.Part.Reversed()))
                    .Append((Segment: start, Part: start.Part)).Concat(on).ToList();
                seen.UnionWith(path.Select(w => w.Segment));
                var pieces = new List<Piece>();
                var along = 0.0;
                foreach (var (segment, part) in path)
                {
                    var forward = Near(part.From, segment.Part.From) < Near(part.From, segment.Part.To);
                    pieces.Add((segment, forward, 0.0, along, along + part.Length));
                    along += part.Length;
                }

                // (Each way: the limit along it, a sign where it changes, as a train going that way meets it.)
                foreach (var ahead in (ReadOnlySpan<bool>)[true, false])
                {
                    List<Piece> ordered = ahead ? pieces : [.. pieces.AsEnumerable().Reverse().Select(p => (p.Segment, !p.Forward, 0.0, along - p.End, along - p.Start))];
                    double? Limit(double at, bool passenger)
                    {
                        var piece = ordered.FirstOrDefault(p => p.Start <= at && at < p.End);
                        var lowest = piece.Segment?.SpeedLimit;
                        foreach (var (s, e, mph) in d.RangesAlong(ordered, passenger))
                            if (s <= at && at < e && (lowest is not { } l || mph < l))
                                lowest = mph;
                        return lowest;
                    }

                    var breaks = ordered.Select(p => p.Start).Concat(d.RangesAlong(ordered, true).Concat(d.RangesAlong(ordered, false)).SelectMany(r => (double[])[r.Start, r.End]))
                        .Where(x => x >= 0.0 && x < along - 1.0).Distinct().Order().ToList();
                    (double?, double?) last = (null, null);
                    foreach (var at in breaks)
                    {
                        var now = (Limit(at + 0.5, true), Limit(at + 0.5, false));
                        if (now == last || now is (null, null))
                        {
                            last = now;
                            continue;
                        }

                        last = now;
                        // (Where it is, the way the train goes there, and the sign on its right facing it.)
                        var piece = ordered.First(p => p.Start <= at + 0.5 && at + 0.5 < p.End);
                        var t = Math.Clamp((at - piece.Start) / Math.Max(piece.End - piece.Start, 1e-9), 0.0, 1.0);
                        var share = piece.Forward ? t : 1.0 - t;
                        var dir = piece.Segment.Part.DirectionAt(share);
                        (double X, double Z) way = piece.Forward ? dir : (-dir.X, -dir.Z);
                        var (x, z) = Beside(piece.Segment.Part.At(share), way, false, _signTrackOffset);
                        var heading = FacingBy(ObjectKind.Sign, SignMeshes.SpeedSign, BearingOf((-way.X, -way.Z)), way, false);
                        string Shown(double? mph) => mph is { } v ? v.ToString("0", CultureInfo.InvariantCulture) : "";
                        var text = now.Item1 == now.Item2 ? Shown(now.Item1) : $"{Shown(now.Item1)}\n{Shown(now.Item2)}";
                        var sign = _world.Track.PlaceObject(new RouteObject
                        {
                            Kind = ObjectKind.Sign, Model = SignMeshes.SpeedSign, X = x, Y = height(x, z), Z = z, Heading = heading, Offset = _signTrackOffset, Text = text,
                        });
                        ids.Add(sign.Id);
                        made++;
                    }
                }
            }
        });
        Say($"{made} speed signs made on {line}");
    }
}
