using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// The vehicles and props placed as one thing with options (a semi: its color, what it tows; a dumpster: its color, what's in it), each
/// written once: a vehicle's in its folder (Content/Meshes/Vehicles/<kind>/Vehicle.xml), the props' in Content/Meshes/Props/Props.xml. Read once,
/// the first time any's wanted.
///
///   <Vehicle Id="rw_prop_semi" Name="Semi" Mass="7711" Length="7.347" Hitch="-2.139">
///     <Option Name="Color" Paint="semi">                       (its first choice is what it has unless told)
///       <Choice Name="Red"/>
///       <Choice Name="Blue" Paint="semi_blue"/>                (that painted texture in place of the option's)
///     </Option>
///     <Option Name="Trailer">
///       <Choice Name="None"/>
///       <Choice Name="Box" Tows="rw_prop_trailer" With="Type:Box Legs:Up"/>     (another kind, hitched on behind)
///     </Option>
///     <Was Name="rw_prop_semi_blue" Options="Color:Blue"/>     (what it was placed as when each was a model of its own)
///   </Vehicle>
///
/// A choice can also have a Model of its own, an Ending to the model's name, a kind it Carries (At: where, across, up and along), and
/// numbers in place of the kind's (Mass, Length...). Drawn="Building": the kind's drawn as a building is (its glass seen through, its worn pavement), not as copies of parts. Lies="Ground" with it: each thing in it's laid on what's under it (LooseParts). A kind towed or carried has its own options too, but those With sets. For: the
/// choices of an option before it that it's for. Rails="yes": with it, it stands on track (TrackNetwork.OnRails). Shown: how it's written, where that isn't its name. Was's Along: how far ahead of where
/// the old model stood it goes (metres), where that stood about another middle.
public static class ModelKinds
{
    /// An option's choice, and an option, as written.
    public sealed record Choice(string Name, string Shown, string? Model, string Ending, string? Paint, string? Tows, string? Carries, string With, float3 At,
        IReadOnlyDictionary<string, double> Numbers)
    {
        /// Whether it stands on track with this.
        public bool Rails { get; init; }
    }

    public sealed record Option(string Name, string Shown, string? Paint, string? For, string[] ForChoices, Choice[] Choices);

    /// A kind: its id, its name, its group, its model (its id's, where it says none), its options, its numbers, and whether it's a trailer.
    public sealed record Kind(string Id, string Name, PlacedGroup Group, bool Trailer, string Model, Option[] Options, IReadOnlyDictionary<string, double> Numbers)
    {
        /// Whether it's drawn as a building is (BuildingMeshes' own), not as copies of its parts (PlacedParts).
        public bool AsBuilding { get; init; }

        /// Whether each thing in it's laid on what's under it (LooseParts).
        public bool OnGround { get; init; }
    }

    /// A model it's made of: its name, its painted textures swapped for others (by name, no .png), and where it goes (metres: across, up, along).
    public sealed record Part(string Model, IReadOnlyDictionary<string, string> Paints, float3 At);

    /// A kind with its options chosen: its parts, its own numbers (not what it tows or carries), and the options it has as it is now, each
    /// with the choice made. What it tows is a whole of its own too (Towed), about its own middle; Own its parts but those.
    public sealed record Whole(Kind Kind, IReadOnlyList<Part> Parts, IReadOnlyDictionary<string, double> Numbers, IReadOnlyList<(Option Option, Choice Choice)> Chosen)
    {
        public IReadOnlyList<Part> Own { get; init; } = Parts;
        public Whole? Towed { get; init; }

        /// Whether it stands on track as it is now (a hi-rail truck, its rail wheels down).
        public bool Rails => Chosen.Any(c => c.Choice.Rails);

        /// Its options as they're saved: those that aren't their first choice.
        public string Options => string.Join(' ', Chosen.Where(c => c.Choice != c.Option.Choices[0]).Select(c => $"{c.Option.Name}:{c.Choice.Name}"));
    }

    private sealed record Old(string Id, string Options, double Along);

    private sealed record Listed(Dictionary<string, Kind> Kinds, Dictionary<string, Old> Was, HashSet<string> Parts);

    private static readonly Lazy<Listed> All = new(Load);

    private static readonly ConcurrentDictionary<string, Whole?> Wholes = new(StringComparer.OrdinalIgnoreCase);

    /// The most kinds one can be on another, one towed or carried by the next.
    private const int Deepest = 4;

    /// A kind by its id; none where there's none.
    public static Kind? Find(string id) => All.Value.Kinds.GetValueOrDefault(id);

    /// Whether a model's name is one a kind was placed as before (Was).
    public static bool IsOld(string model) => All.Value.Was.ContainsKey(model);

    /// What a name is placed as now: an old model's, its kind with its options; any other, as it is.
    private static string Renamed(string name) => All.Value.Was.TryGetValue(name, out var was) ? $"{was.Id} {was.Options}".Trim() : name;

    /// A vehicle by its old model's name, or two with a + between (it, and the trailer it pulls), as it's now; none where it can't pull that.
    public static string? FromOld(string names)
    {
        var pair = names.Split('+');
        var vehicle = Renamed(pair[0]);
        if (pair.Length == 1)
            return vehicle;
        if (Of(vehicle) is not { } whole || Of(Renamed(pair[1])) is not { } trailer)
            return null;
        // (The choice of its own that tows that trailer, as it is.)
        foreach (var option in whole.Kind.Options)
            foreach (var choice in option.Choices.Where(c => trailer.Kind.Id.Equals(c.Tows, StringComparison.OrdinalIgnoreCase)))
            {
                var set = Read(choice.With);
                var its = trailer.Chosen.Where(c => !set.ContainsKey(c.Option.Name) && c.Choice != c.Option.Choices[0]).Select(c => $" {c.Option.Name}:{c.Choice.Name}");
                var hitched = $"{vehicle} {option.Name}:{choice.Name}{string.Concat(its)}";
                if (set.All(s => trailer.Chosen.Any(c => c.Option.Name.Equals(s.Key, StringComparison.OrdinalIgnoreCase) && c.Choice.Name.Equals(s.Value, StringComparison.OrdinalIgnoreCase))))
                    return hitched;
            }

        return null;
    }

    /// The old models' names (Was), each with the kind it's now and its options.
    public static IEnumerable<(string Name, string Id, string Options)> OldNames => All.Value.Was.Select(w => (w.Key, w.Value.Id, w.Value.Options));

    /// Whether a model's only a part of a kind: not one there was to place by itself.
    public static bool OnlyPart(string model) => All.Value.Parts.Contains(model);

    /// What's placed, by its model and its options as RouteObject.Whole has them ("rw_prop_semi Color:Blue"); none where it isn't one of
    /// these. A choice there isn't is the option's first.
    public static Whole? Of(string whole) => Wholes.GetOrAdd(whole, static whole =>
    {
        var at = whole.IndexOf(' ');
        if (Find(at < 0 ? whole : whole[..at]) is not { } kind)
            return null;
        var chosen = Read(at < 0 ? "" : whole[(at + 1)..]);
        var made = Make(kind, chosen, 0);
        foreach (var (name, choice) in chosen)
            if (!made.Chosen.Any(c => c.Option.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && c.Choice.Name.Equals(choice, StringComparison.OrdinalIgnoreCase)))
                Log.Warn($"Models to place: {kind.Id} has no {name}:{choice} as it is ({whole})");
        return made;
    });

    /// Its options (RouteObject.Options) with one of them changed: those it no longer has left out, but one the game doesn't know kept.
    public static string With(RouteObject placed, string option, string choice)
    {
        var chosen = Read(placed.Options);
        chosen[option] = choice;
        if (Of($"{placed.Model} {string.Join(' ', chosen.Select(c => $"{c.Key}:{c.Value}"))}") is not { } now)
            return placed.Options;
        var known = All.Value.Kinds.Values.SelectMany(k => k.Options).ToLookup(o => o.Name, StringComparer.OrdinalIgnoreCase);
        var unknown = chosen.Where(c => !known[c.Key].Any(o => o.Choices.Any(k => k.Name.Equals(c.Value, StringComparison.OrdinalIgnoreCase)))).Select(c => $"{c.Key}:{c.Value}");
        return string.Join(' ', unknown.Prepend(now.Options)).Trim();
    }

    /// The kinds there are of a group.
    public static IEnumerable<Kind> In(PlacedGroup group) => All.Value.Kinds.Values.Where(k => k.Group == group);

    /// The parts a placed object's drawn from: a kind's with its options, or, a vehicle with none, its model; none for any other, which is
    /// drawn with the buildings, as a kind that says so is.
    public static IReadOnlyList<Part>? PartsOf(RouteObject placed) => placed.Kind != ObjectKind.Structure || Find(placed.Model) is { AsBuilding: true } ? null : Of(placed.Whole)?.Parts
        ?? (PlacedFiles.Find(placed.Model) is not null && PlacedFiles.GroupOf(placed.Model) == PlacedGroup.Vehicles
            ? Alone.GetOrAdd(placed.Model, static model => [new Part(model, new Dictionary<string, string>(), default)]) : null);

    private static readonly ConcurrentDictionary<string, Part[]> Alone = new(StringComparer.OrdinalIgnoreCase);

    /// An object as it's placed now: one of an old model's name as the kind it's become, where it stood.
    public static RouteObject Now(RouteObject placed)
    {
        if (placed.Kind != ObjectKind.Structure || !All.Value.Was.TryGetValue(placed.Model, out var was))
            return placed;
        var way = TrackNetwork.WayOf(placed.Heading);
        return placed with { Model = was.Id, Options = $"{was.Options} {placed.Options}".Trim(), X = placed.X + way.X * was.Along, Z = placed.Z + way.Z * was.Along };
    }

    /// Options as they're saved ("Color:Blue Trailer:Box"), each's choice by its name.
    private static Dictionary<string, string> Read(string options)
    {
        var chosen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var one in options.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (one.IndexOf(':') is > 0 and var colon)
                chosen[one[..colon]] = one[(colon + 1)..];
        return chosen;
    }

    private static Whole Make(Kind kind, Dictionary<string, string> chosen, int depth)
    {
        var (model, ending) = (kind.Model, "");
        var paints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var numbers = new Dictionary<string, double>(kind.Numbers);
        var made = new List<(Option Option, Choice Choice)>();
        var its = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var others = new List<(Choice By, Whole Other)>();
        foreach (var option in kind.Options)
        {
            if (option.For is { } on && !(its.TryGetValue(on, out var has) && option.ForChoices.Contains(has, StringComparer.OrdinalIgnoreCase)))
                continue;
            var choice = chosen.TryGetValue(option.Name, out var name) && Array.Find(option.Choices, c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } picked
                ? picked : option.Choices[0];
            its[option.Name] = choice.Name;
            made.Add((option, choice));
            model = choice.Model ?? model;
            ending += choice.Ending;
            if (option.Paint is { } from && choice.Paint is { } to)
                paints[from] = to;
            foreach (var (key, value) in choice.Numbers)
                numbers[key] = value;
            if ((choice.Tows ?? choice.Carries) is not { } other)
                continue;
            if (Find(other) is not { } joined || depth >= Deepest)
            {
                // (A model with no options of its own.)
                others.Add((choice, new Whole(kind, [new Part(other, new Dictionary<string, string>(), default)], new Dictionary<string, double>(), [])));
                continue;
            }

            var set = Read(choice.With);
            var with = new Dictionary<string, string>(chosen, StringComparer.OrdinalIgnoreCase);
            // (Its own options are what this one's are only where this one hasn't one of that name.)
            foreach (var own in kind.Options)
                with.Remove(own.Name);
            foreach (var (key, value) in set)
                with[key] = value;
            var whole = Make(joined, with, depth + 1);
            others.Add((choice, whole));
            made.AddRange(whole.Chosen.Where(c => !set.ContainsKey(c.Option.Name)));
        }

        var parts = new List<Part> { new(model + ending, paints, default) };
        Whole? towed = null;
        List<Part> itsOwn = [];
        foreach (var (by, other) in others.OrderBy(o => o.By.Tows is not null))
        {
            if (by.Tows is not null)
                (towed, itsOwn) = (other, [.. parts]);
            // (Towed: its kingpin on this one's fifth wheel.)
            var at = by.Tows is null ? by.At : new float3(0f, 0f, (float)(numbers.GetValueOrDefault("Hitch") - other.Numbers.GetValueOrDefault("Hitch")));
            parts.AddRange(other.Parts.Select(p => p with { At = p.At + at }));
        }

        return new Whole(kind, parts, numbers, made) { Own = towed is null ? parts : itsOwn, Towed = towed };
    }

    private static Listed Load()
    {
        var listed = new Listed(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
        var (vehicles, props) = (ContentPath.Get("Meshes/Vehicles"), ContentPath.Get("Meshes/Props/Props.xml"));
        var files = new List<(string File, PlacedGroup Group)>();
        if (Directory.Exists(vehicles))
            files.AddRange(Directory.EnumerateFiles(vehicles, "Vehicle.xml", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).Select(f => (f, PlacedGroup.Vehicles)));
        if (File.Exists(props))
            files.Add((props, PlacedGroup.Props));
        foreach (var (file, group) in files)
            try
            {
                foreach (var e in XElement.Load(file).Elements())
                {
                    var kind = KindOf(e, group);
                    if (kind.Id.Length == 0 || kind.Options.Any(o => o.Choices.Length == 0) || !listed.Kinds.TryAdd(kind.Id, kind))
                    {
                        Log.Warn($"Models to place: {file}: {kind.Id}: no id, an option with no choices, or there's one of that id");
                        continue;
                    }

                    foreach (var was in e.Elements("Was"))
                        listed.Was[(string?)was.Attribute("Name") ?? ""] = new Old(kind.Id, (string?)was.Attribute("Options") ?? "", Number(was, "Along") ?? 0.0);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                Log.Warn($"Models to place: {file}: {e.Message}");
            }

        // (Every model's name its own options can make: only parts, but those there were to place.)
        foreach (var kind in listed.Kinds.Values)
        {
            var models = kind.Options.SelectMany(o => o.Choices).Select(c => c.Model).OfType<string>().Append(kind.Model).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var option in kind.Options)
                foreach (var name in models.ToList())
                    models.UnionWith(option.Choices.Select(c => name + c.Ending));
            listed.Parts.UnionWith(models.Where(m => !listed.Kinds.ContainsKey(m) && !listed.Was.ContainsKey(m)));
        }

        return listed;
    }

    private static Kind KindOf(XElement e, PlacedGroup group)
    {
        var id = Text(e, "Id") ?? "";
        return new Kind(id, Text(e, "Name") ?? id, group, e.Name.LocalName == "Trailer", Text(e, "Model") ?? id, [.. e.Elements("Option").Select(OptionOf)], NumbersOf(e)) { AsBuilding = Text(e, "Drawn") == "Building", OnGround = Text(e, "Lies") == "Ground" };
    }

    private static Option OptionOf(XElement e)
    {
        var name = Text(e, "Name") ?? "";
        var on = Text(e, "For")?.Split(':');
        return new Option(name, Text(e, "Shown") ?? name, Text(e, "Paint"), on?[0], on is { Length: > 1 } ? on[1].Split(',', StringSplitOptions.TrimEntries) : [],
            [.. e.Elements("Choice").Select(ChoiceOf)]);
    }

    private static Choice ChoiceOf(XElement e)
    {
        var name = Text(e, "Name") ?? "";
        var at = (Text(e, "At") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(v => float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0f).ToArray();
        return new Choice(name, Text(e, "Shown") ?? name, Text(e, "Model"), Text(e, "Ending") ?? "", Text(e, "Paint"), Text(e, "Tows"), Text(e, "Carries"), Text(e, "With") ?? "",
            at is [var x, var y, var z] ? new float3(x, y, z) : default, NumbersOf(e)) { Rails = Text(e, "Rails") == "yes" };
    }

    private static readonly string[] NumberNames = ["Mass", "Length", "Width", "Height", "Hitch", "FrontAxle", "Axle"];

    private static Dictionary<string, double> NumbersOf(XElement e) =>
        NumberNames.Select(n => (Name: n, Value: Number(e, n))).Where(n => n.Value is not null).ToDictionary(n => n.Name, n => n.Value!.Value);

    private static string? Text(XElement e, string name) => ((string?)e.Attribute(name))?.Trim();

    private static double? Number(XElement e, string name) =>
        double.TryParse((string?)e.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
}
