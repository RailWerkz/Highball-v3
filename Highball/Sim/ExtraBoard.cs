using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// A place on a route kept to go back to: its name, where the camera was (the route's metres: east, over the sea, north), and which way
/// it looked (degrees).
public sealed record ExtraBoardPlace(string Name, double East, double Height, double North, float Yaw, float Pitch);

/// The Extra Board of a route: the places saved on it, by name, and where the player last was, as a file in the player's data
/// (UserData/ExtraBoard/<the route's folder>.xml). Places are the route's own metres, so they stay put however many more tiles of it
/// are downloaded.
public sealed class ExtraBoard
{
    private static string Folder => Path.Combine(ContentPath.UserData, "ExtraBoard");

    /// The longest a place's name may be.
    public const int LongestName = 60;

    private readonly string _file;

    /// Whether the file's there and couldn't be read: then it's never written over.
    private readonly bool _unreadable;
    private readonly List<ExtraBoardPlace> _places = [];

    /// The places saved, by name.
    public IReadOnlyList<ExtraBoardPlace> Places => _places;

    /// Where the player last was; none, never there.
    public ExtraBoardPlace? Last { get; set; }

    public ExtraBoard(string route)
    {
        _file = Path.Combine(Folder, route + ".xml");
        try
        {
            if (!File.Exists(_file))
                return;
            var root = XDocument.Load(_file).Root!;
            _places.AddRange(root.Elements("Place").Select(Read));
            Last = root.Element("Last") is { } last ? Read(last) : null;
            Sort();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or FormatException or InvalidDataException)
        {
            Log.Warn($"Extra Board: {Path.GetFileName(_file)}: {e.Message}");
            _unreadable = true;
            _places.Clear();
        }
    }

    public ExtraBoardPlace? Find(string name) => _places.Find(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// A name as it's kept: trimmed, LongestName at most.
    public static string Fit(string name) => new string([.. name.Where(c => !char.IsControl(c)).Take(LongestName)]).Trim();

    /// A place added. Why not, if it couldn't be saved.
    public string? Add(ExtraBoardPlace place)
    {
        _places.Add(place);
        Sort();
        return Save();
    }

    /// A place's name changed.
    public string? Rename(ExtraBoardPlace place, string name)
    {
        _places.Remove(place);
        return Add(place with { Name = name });
    }

    /// A place taken off.
    public string? Remove(ExtraBoardPlace place)
    {
        _places.Remove(place);
        return Save();
    }

    private void Sort() => _places.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

    /// Written. Why not, if it couldn't be.
    public string? Save()
    {
        if (_unreadable)
            return $"{_file} couldn't be read, so it isn't written over";
        var root = new XElement("ExtraBoard");
        if (Last is { } last)
            root.Add(Write("Last", last));
        root.Add(_places.Select(p => Write("Place", p)));
        try
        {
            Directory.CreateDirectory(Folder);
            Files.ReplaceText(_file, new XDeclaration("1.0", "utf-8", null) + "\r\n" + root);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Extra Board: {e.Message}");
            return e.Message;
        }
    }

    private static ExtraBoardPlace Read(XElement e)
    {
        var at = ((string?)e.Attribute("Position") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        if (at.Length != 3 || !at.All(double.IsFinite))
            throw new InvalidDataException("a place with no position");
        return new ExtraBoardPlace((string?)e.Attribute("Name") ?? "", at[0], at[1], at[2], (float?)e.Attribute("Yaw") ?? 0f, (float?)e.Attribute("Pitch") ?? 0f);
    }

    private static XElement Write(string kind, ExtraBoardPlace p)
    {
        var c = CultureInfo.InvariantCulture;
        return new XElement(kind, p.Name.Length > 0 ? new XAttribute("Name", p.Name) : null,
            new XAttribute("Position", string.Create(c, $"{p.East:0.000} {p.Height:0.000} {p.North:0.000}")),
            new XAttribute("Yaw", p.Yaw.ToString("0.000", c)), new XAttribute("Pitch", p.Pitch.ToString("0.000", c)));
    }
}
