using System.Text;
using System.Xml.Linq;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Inspector's Stored data: the selected thing as its tile file holds it (its XML element, or a run's segments', a node's, a
/// junction's, a signal's, an object's), read only. Read from the file when the selection or the track changes, and again each
/// second while it's open (the editor writes its files in the background), never each frame; what can't be found or read shows nothing.
public sealed partial class EditorScreen
{
    /// What the stored text was read for (the selection and the track's version), and the text.
    private (Selection For, int Version, DateTime At, string Text)? _stored;
    private ImInputString? _storedBuffer;

    /// How many of a run's segments are shown.
    private const int StoredSegmentsShown = 50;

    /// The Stored data section at the Inspector's bottom, closed till opened.
    private void StoredData(float width)
    {
        if (Selected.Kind is not (SelKind.Node or SelKind.Run or SelKind.Junction or SelKind.Joint or SelKind.Signal or SelKind.Object))
            return;
        ImGui.Spacing();
        if (!_v5 && !(LegacyEditor ? ImGui.CollapsingHeader("Stored data##stored") : Fold("Stored data", width)))
            return;
        if (_stored is not { } stored || stored.For != Selected || stored.Version != _world.Track.Version || (DateTime.Now - stored.At).TotalSeconds > 1.0)
        {
            var text = ReadStored();
            if (_stored?.Text != text || _storedBuffer is null)
                _storedBuffer = new ImInputString(Encoding.UTF8.GetByteCount(text) + 1, Encoding.UTF8.GetBytes(text));
            _stored = stored = (Selected, _world.Track.Version, DateTime.Now, text);
        }
        if (stored.Text.Length == 0)
            return;
        ImGui.PushFont(Mono, S(12f));
        var lines = 1;
        foreach (var ch in stored.Text)
            if (ch == '\n')
                lines++;
        var height = Math.Min(lines, 24) * ImGui.GetTextLineHeight() + S(12f);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Sunken.Float4);
        ImGui.InputTextMultiline("##storedtext", _storedBuffer!, new float2(width, height),
            ImGuiInputTextFlags.ReadOnly);
        ImGui.PopStyleColor();
        ImGui.PopFont();
    }

    /// The selected thing's stored elements, as text; empty if there's none to show.
    private string ReadStored()
    {
        try
        {
            switch (Selected.Kind)
            {
                case SelKind.Node when _selected is { } node:
                    return Elements(TilesOf(node), "Track", "Node", node.Id, 1);
                case SelKind.Joint when SelectedJoint is { } joint:
                    return Elements(TilesOf(joint), "Track", "Node", joint.Id, 1);
                case SelKind.Run when _selectedRun is { Count: > 0 } run:
                {
                    var text = new StringBuilder();
                    foreach (var segment in run.OrderBy(s => s.Id).Take(StoredSegmentsShown))
                        text.Append(Elements([segment.Tile], "Track", "Segment", segment.Id, 1));
                    return text.ToString();
                }
                case SelKind.Junction when _selectedJunction is { } junction:
                    return Elements([junction.Tile], "Junctions", "Junction", junction.Id, 1);
                case SelKind.Signal when _selectedSignal is { } signal:
                    return Elements([signal.Tile], "Signals", "Signal", signal.Id, 1);
                case SelKind.Object when _selectedObject is { } routeObject:
                    return Elements([routeObject.Tile], routeObject.Kind switch { ObjectKind.Bridge => "Bridges", ObjectKind.Tunnel => "Tunnels", _ => "Objects" }, "Object",
                        routeObject.Id, 1);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            RailWerkz.Core.Logging.Log.Warn($"Stored data of {Selected.Name}: {e.Message}");
        }

        return "";
    }

    /// The tiles whose track files list a node: those of its segments.
    private static List<Tile> TilesOf(TrackNode node) => node.Segments.Select(s => s.Tile).Distinct().ToList();

    /// The elements named, of the id, in a folder's files for the tiles (in whichever region's folder has the file), each on its line;
    /// no more than most of them.
    private string Elements(IEnumerable<Tile> tiles, string folder, string element, int id, int most)
    {
        var text = new StringBuilder();
        var found = 0;
        var wanted = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var tile in tiles)
        {
            if (StoredFile(tile, folder) is not { } file)
                continue;
            foreach (var e in XDocument.Load(file).Root!.Descendants(element))
                if ((string?)e.Attribute("Id") == wanted)
                {
                    text.Append(e.ToString(SaveOptions.DisableFormatting)).Append('\n');
                    if (++found >= most)
                        return text.ToString();
                }
        }

        return text.ToString();
    }

    /// A tile's file in a folder of the route, in whichever region's folder it is.
    private static string? StoredFile(Tile tile, string folder)
    {
        var route = TileFiles.RouteFolder;
        var name = TileFiles.NameOf(tile) + ".xml";
        foreach (var region in Directory.EnumerateDirectories(route))
        {
            var file = Path.Combine(region, folder, name);
            if (File.Exists(file))
                return file;
        }

        return null;
    }
}
