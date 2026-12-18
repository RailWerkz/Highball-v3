using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The System Summary's WARRANTS page: a track warrant issued (to a train, from a location to a location on its line, on a track,
/// to proceed or work between, joint with another train), and the warrants out.
public sealed partial class DispatchBoard
{
    /// The warrant being written: its train, its limits (locations' ids), its track (its number; empty, the main's own), what it's
    /// for, and the train it's joint with (-1: none).
    private int _warrantTrain = -1, _warrantFrom = -1, _warrantTo = -1, _warrantJoint = -1;
    private string _warrantTrack = "";
    private WarrantWork _warrantWork;

    /// The main's track numbers at the limits chosen, as last found (for those limits).
    private (int From, int To, List<string> Tracks)? _warrantTracks;

    private static string TrainName(Train train) => train.Symbol.Length > 0 ? train.Symbol : $"TRAIN {train.Id}";

    private static string TrackName(string track) => track.Length == 0 ? "MAIN" : char.IsDigit(track[0]) ? $"MAIN {track}" : track.ToUpperInvariant();

    private static string PlaceName(LineLocation l) => l.Code.Length > 0 ? $"{l.Name.ToUpperInvariant()} ({l.Code})" : l.Name.ToUpperInvariant();

    private void WarrantRows(Simulation simulation, Func<Command, string?> send)
    {
        var trains = simulation.Trains;
        var places = simulation.Railway.Lines.Locations.Where(l => l.Kind != LocationKind.Beyond).OrderBy(l => l.Line).ThenBy(l => l.Name).ToList();
        var from = places.Find(l => l.Id == _warrantFrom);
        var to = places.Find(l => l.Id == _warrantTo);
        if (to is not null && (from is null || !string.Equals(from.Line, to.Line, StringComparison.OrdinalIgnoreCase)))
            (to, _warrantTo) = (null, -1);

        void Combo(string label, string id, string shown, float width, Action items)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.Text(label);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(width);
            if (ImGui.BeginCombo(id, shown))
            {
                items();
                ImGui.EndCombo();
            }

            ImGui.SameLine(0f, S(12f));
        }

        Combo("TRAIN", "##warranttrain", trains.FirstOrDefault(t => t.Id == _warrantTrain) is { } train ? TrainName(train) : "", S(130f), () =>
        {
            foreach (var t in trains)
                if (ImGui.Selectable($"{TrainName(t)}##warranttrain{t.Id}", t.Id == _warrantTrain))
                    _warrantTrain = t.Id;
        });
        Combo("FROM", "##warrantfrom", from is null ? "" : PlaceName(from), S(170f), () =>
        {
            foreach (var l in places)
                if (ImGui.Selectable($"{PlaceName(l)}##warrantfrom{l.Id}", l.Id == _warrantFrom))
                    _warrantFrom = l.Id;
        });
        Combo("TO", "##warrantto", to is null ? "" : PlaceName(to), S(170f), () =>
        {
            foreach (var l in places)
                if (from is not null && string.Equals(l.Line, from.Line, StringComparison.OrdinalIgnoreCase)
                    && ImGui.Selectable($"{PlaceName(l)}##warrantto{l.Id}", l.Id == _warrantTo))
                    _warrantTo = l.Id;
        });

        // (The main's tracks at the limits: a number to pick where there's more than one.)
        var tracks = new List<string>();
        if (from is not null && to is not null)
        {
            if (_warrantTracks is not { } known || known.From != from.Id || known.To != to.Id)
                _warrantTracks = known = (from.Id, to.Id, TrackSpans.Tracks(simulation.Railway.Network, [from.At, to.At], from.Line));
            tracks = known.Tracks;
            if (!tracks.Contains(_warrantTrack))
                _warrantTrack = tracks.FirstOrDefault() ?? "";
        }

        Combo("TRACK", "##warranttrack", from is not null && to is not null ? TrackName(_warrantTrack) : "", S(90f), () =>
        {
            foreach (var t in tracks)
                if (ImGui.Selectable($"{TrackName(t)}##warranttrack{t}", t == _warrantTrack))
                    _warrantTrack = t;
        });
        var work = _warrantWork == WarrantWork.WorkBetween;
        if (ImGui.Checkbox("WORK BETWEEN##warrantwork", ref work))
            _warrantWork = work ? WarrantWork.WorkBetween : WarrantWork.Proceed;
        ImGui.SameLine(0f, S(12f));
        Combo("JOINT WITH", "##warrantjoint", trains.FirstOrDefault(t => t.Id == _warrantJoint) is { } joint ? TrainName(joint) : "NONE", S(130f), () =>
        {
            if (ImGui.Selectable("NONE##warrantjoint", _warrantJoint < 0))
                _warrantJoint = -1;
            foreach (var t in trains)
                if (t.Id != _warrantTrain && ImGui.Selectable($"{TrainName(t)}##warrantjoint{t.Id}", t.Id == _warrantJoint))
                    _warrantJoint = t.Id;
        });
        ImGui.BeginDisabled(from is null || to is null || !trains.Any(t => t.Id == _warrantTrain));
        if (ImGui.Button("ISSUE##warrantissue"))
            Send(send, new WarrantCommand(_warrantTrain, _warrantFrom, _warrantTo, _warrantTrack, _warrantWork,
                trains.Any(t => t.Id == _warrantJoint && t.Id != _warrantTrain) ? _warrantJoint : -1), "Warrant");
        ImGui.EndDisabled();

        if (!BeginRows("##warrants", ("NUMBER", 0f), ("ISSUED TO", 1f), ("LIMITS", 2f), ("TRACK", 0f), ("INSTRUCTIONS", 1f), ("ISSUED", 0f)))
            return;
        string Of(int id) => trains.FirstOrDefault(t => t.Id == id) is { } t ? TrainName(t) : $"TRAIN {id}";
        foreach (var w in simulation.Signals.Warrants.Values.OrderBy(w => w.Id))
        {
            ImGui.TableNextRow();
            Cell(w.Id.ToString(C));
            Cell(Of(w.Train));
            Cell(w.From == w.To ? w.FromName : $"{w.FromName} TO {w.ToName}");
            Cell(TrackName(w.Track));
            Cell((w.Work == WarrantWork.WorkBetween ? "WORK BETWEEN" : "PROCEED") + (w.Joint >= 0 ? $", JOINT WITH {Of(w.Joint)}" : ""));
            Cell(w.Issued);
        }

        ImGui.EndTable();
    }
}
