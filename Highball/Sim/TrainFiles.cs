using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// A train saved: a consist and where it stands on its route, to be put back there: whether its engines are running; the track it
/// covers, and how far along the last of that its front is; and what that place is called (its subdivision, its milepost, the way it
/// faces: empty where the route doesn't say); and how far down its picture it is (0 to 1).
public sealed record SavedTrain(string Route, string Name, DateTime Saved, SavedConsist Consist, bool Hot, double Along, Standing At, string Subdivision, string Milepost, string Facing, double Down);

/// The trains saved for a route (UserData/Trains/<the route's folder>/<name>.xml, each with its picture beside it, <name>.png): listed,
/// read, written and deleted (to the Recycle Bin).
public static class TrainFiles
{
    private static string FolderOf(string route) => Path.Combine(ContentPath.UserData, "Trains", Path.GetFileName(route.TrimEnd('/', '\\')));

    /// A train's picture's file (there or not).
    public static string PictureOf(string route, string name) => Path.Combine(FolderOf(route), ConsistFiles.Fit(name) + ".png");

    /// The trains saved for a route, newest first; one that can't be read is left out.
    public static List<SavedTrain> All(string route)
    {
        var folder = FolderOf(route);
        if (!Directory.Exists(folder))
            return [];
        return [.. Directory.EnumerateFiles(folder, "*.xml").Select(file => Read(route, file)).OfType<SavedTrain>().OrderByDescending(t => t.Saved)];
    }

    private static SavedTrain? Read(string route, string file)
    {
        try
        {
            var root = XDocument.Load(file).Root ?? throw new InvalidDataException("empty");
            var at = root.Element("Location") ?? throw new InvalidDataException("no location");
            var legs = at.Elements("Leg").Select(l => new WorldLeg((int)l.Attribute("Segment")!, (int)l.Attribute("TileI")!, (int)l.Attribute("TileJ")!, (bool)l.Attribute("Forward")!)).ToArray();
            if (legs.Length == 0)
                throw new InvalidDataException("no track");
            double Of(string name) => (double)at.Attribute(name)!;
            string Words(string name) => (string?)at.Attribute(name) ?? "";
            var (named, saved) = (Path.GetFileNameWithoutExtension(file), File.GetLastWriteTime(file));
            return new SavedTrain(route, named, saved, new SavedConsist(named, saved, (string?)root.Attribute("Symbol") ?? "", ConsistFiles.CarsOf(root)), (bool?)root.Attribute("Hot") ?? false,
                Of("Front"), new Standing(legs, Of("Rear"), Of("X"), Of("Z"), Of("WayX"), Of("WayZ")), Words("Subdivision"), Words("Milepost"), Words("Facing"),
                (double?)root.Attribute("Down") ?? 0.5);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or InvalidDataException or FormatException or ArgumentNullException or OverflowException)
        {
            Log.Warn($"Trains: {Path.GetFileName(file)}: {e.Message}");
            return null;
        }
    }

    /// A train on the track taken down as it stands, to be written (Write).
    public static XDocument Take(Railway railway, Train train, bool hot, string subdivision, string milepost)
    {
        static string N(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        var path = train.Path;
        var (at, way) = railway.Place(path.FrontLeg, path.Front);
        var facing = Math.Abs(way.X) >= Math.Abs(way.Z) ? way.X >= 0.0 ? "East" : "West" : way.Z >= 0.0 ? "South" : "North";
        return new XDocument(new XElement("Train", new XAttribute("Symbol", train.Symbol), new XAttribute("Hot", hot), train.Cars.Select(ConsistFiles.Car),
            new XElement("Location", new XAttribute("Rear", N(path.Rear)), new XAttribute("Front", N(path.Front)), new XAttribute("X", N(at.X)), new XAttribute("Z", N(at.Z)),
                new XAttribute("WayX", N(way.X)), new XAttribute("WayZ", N(way.Z)), new XAttribute("Subdivision", subdivision), new XAttribute("Milepost", milepost), new XAttribute("Facing", facing),
                path.Legs.Select(l => new XElement("Leg", new XAttribute("Segment", l.Segment.Id), new XAttribute("TileI", l.Segment.Tile.I), new XAttribute("TileJ", l.Segment.Tile.J),
                    new XAttribute("Forward", l.Forward))))));
    }

    /// How far down its picture a train taken down is (0 to 1).
    public static void Framed(XDocument train, double down) => train.Root!.SetAttributeValue("Down", down.ToString("0.###", CultureInfo.InvariantCulture));

    /// A train taken down written under a name (in place of one of that name), with its picture (a PNG), if there's one. Why not, if it
    /// couldn't be.
    public static string? Write(string route, string name, XDocument train, byte[]? picture)
    {
        name = ConsistFiles.Fit(name);
        if (name.Length == 0)
            return "Give it a name";
        try
        {
            var folder = FolderOf(route);
            Directory.CreateDirectory(folder);
            Files.Replace(Path.Combine(folder, name + ".xml"), stream => train.Save(stream));
            if (picture is not null)
                Files.Replace(PictureOf(route, name), stream => stream.Write(picture));
            else
                File.Delete(PictureOf(route, name));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    /// A saved train taken away, and its picture (to the Recycle Bin).
    public static void Delete(string route, string name)
    {
        foreach (var file in new[] { Path.Combine(FolderOf(route), ConsistFiles.Fit(name) + ".xml"), PictureOf(route, name) })
            if (File.Exists(file))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}
