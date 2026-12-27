using System.Numerics;
using System.Xml.Linq;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// A road vehicle as traffic drives it: its model (the one that's placed: PlacedFiles), how heavy (kg) and how long, wide and tall it is
/// (metres). A truck with a trailer is its tractor's (its mass, its model about its own middle), with its trailer (RoadTrailer), the
/// rig's length, width and height, and its tractor's own length, fifth wheel and front axle (metres along it from its middle).
/// Each kind's folder has the facts of its models, in its Vehicle.xml (Content/Meshes/Vehicles/<kind>/Vehicle.xml), each entry's for all
/// the models it names (a comma between); a model with none can be placed, but not driven:
/// <Vehicles>
///   <Vehicle Models="rw_prop_semi, rw_prop_semi_blue" Mass="7711" Length="7.347" Width="2.59" Height="3.95" Hitch="-2.139" FrontAxle="2.287"/>
///   <Trailer Models="rw_prop_box_trailer_road" Mass="20412" Length="16.154" Width="2.59" Height="4.11" Hitch="7.163" Axle="-4.407"/>
/// </Vehicles>
public sealed record RoadVehicleDef(string Id, string Model, double Mass, double Length, double Width, double Height, RoadTrailer? Trailer = null,
    double TractorLength = 0.0, double Hitch = 0.0, double FrontAxle = 0.0)
{
    /// How long its own body is: a semi's tractor's; anything else's, the whole of it.
    public double BodyLength => Trailer is null ? Length : TractorLength;

    /// The vehicles made in code (RoadVehicleModels).
    public static IReadOnlyList<RoadVehicleDef> Made => MadeOnce.Value;

    private static readonly Lazy<List<RoadVehicleDef>> MadeOnce = new(RoadVehicleModels.All);

    /// Those in Content, by their models' names: the vehicles, and the trailers (with how wide and tall each is).
    private static readonly Lazy<(Dictionary<string, RoadVehicleDef> Vehicles, Dictionary<string, (RoadTrailer Trailer, double Width, double Height)> Trailers)> Content = new(LoadContent);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, RoadVehicleDef?> Known = new(StringComparer.OrdinalIgnoreCase);

    /// A vehicle by its id: its model's name, with its trailer's after a + if it pulls one; or one made in code's (Made/<kind>/<paint>).
    /// None where there's no such vehicle.
    public static RoadVehicleDef? Find(string id) => Known.GetOrAdd(id, static id =>
    {
        if (id.StartsWith("Made/", StringComparison.OrdinalIgnoreCase))
            return Made.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        var names = id.Split('+');
        if (!Content.Value.Vehicles.TryGetValue(names[0], out var vehicle))
            return null;
        if (names.Length == 1)
            return vehicle;
        // (The rig's length: its kingpin on its fifth wheel.)
        return Content.Value.Trailers.TryGetValue(names[1], out var pulled)
            ? vehicle with
            {
                Id = id, Trailer = pulled.Trailer, TractorLength = vehicle.Length, Length = vehicle.Length * 0.5 - vehicle.Hitch + pulled.Trailer.Hitch + pulled.Trailer.Length * 0.5,
                Width = Math.Max(vehicle.Width, pulled.Width), Height = Math.Max(vehicle.Height, pulled.Height),
            }
            : null;
    });

    private static (Dictionary<string, RoadVehicleDef>, Dictionary<string, (RoadTrailer, double, double)>) LoadContent()
    {
        var vehicles = new Dictionary<string, RoadVehicleDef>(StringComparer.OrdinalIgnoreCase);
        var trailers = new Dictionary<string, (RoadTrailer, double, double)>(StringComparer.OrdinalIgnoreCase);
        var folder = ContentPath.Get("Meshes/Vehicles");
        if (!Directory.Exists(folder))
            return (vehicles, trailers);
        foreach (var file in Directory.EnumerateFiles(folder, "Vehicle.xml", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var entry in XElement.Load(file).Elements())
                {
                    double Signed(string name) => AiTraffic.NumberOf(entry, name) ?? 0.0;
                    double Number(string name, double usual) => AiTraffic.NumberOf(entry, name) is > 0.0 and var v ? v : usual;
                    foreach (var name in ((string?)entry.Attribute("Models") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (PlacedFiles.Find(name) is not { } model)
                            Log.Warn($"Road vehicles: {file}: there's no model named {name}");
                        else if (entry.Name.LocalName == "Trailer")
                            trailers[name] = (new RoadTrailer(model, Number("Mass", 20000.0), Number("Length", 15.0), Signed("Hitch"), Signed("Axle")), Number("Width", 2.59), Number("Height", 4.1));
                        else
                            vehicles[name] = new RoadVehicleDef(name, model, Number("Mass", 1600.0), Number("Length", 4.8), Number("Width", 1.9), Number("Height", 1.5),
                                Hitch: Signed("Hitch"), FrontAxle: Signed("FrontAxle"));
                    }
                }
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException)
            {
                Log.Warn($"Road vehicles: {file}: {e.Message}");
            }
        }

        return (vehicles, trailers);
    }
}

/// A semi's trailer (RoadVehicleDef.Trailer): its model (about its own middle), how heavy (kg) and long (metres) it is, and where its
/// kingpin (on the tractor's fifth wheel) and its axles' middle are (metres along it from its middle).
public sealed record RoadTrailer(string Model, double Mass, double Length, double Hitch, double Axle);

/// A road vehicle as it's drawn: which it is, its kind's id and model, where it is (the route's metres, its model's origin on the road)
/// and how it's turned; and a semi's trailer, where it is and how it's turned.
public readonly record struct RoadVehiclePose(int Id, string Vehicle, (double X, double Y, double Z) At, Quaternion Turn,
    ((double X, double Y, double Z) At, Quaternion Turn)? Trailer = null);

/// The first slice of road traffic: vehicles driving over the grade crossings near trains (only those: nothing elsewhere on the map),
/// each spawned out along its crossing's road, driving to it, stopping short while its warning's lit (Crossings) and going on once it's
/// gone out, and leaving down the road beyond. Now and then one runs the lights or stalls on the tracks. A train that hits one throws
/// it (tumbling, bouncing and sliding to a stop), loses the momentum it gives it, jolts its cab (Struck), and a heavy one can put the
/// leading car off the rails (Gentle wrecks: very rarely). Which vehicles, how many and how fast is the route's (AiTraffic). Only with
/// Road traffic on and vehicles to drive. The
/// host's: their poses go to joined players in its snapshot (Shown).
public sealed class RoadTraffic
{
    private sealed class Vehicle
    {
        public int Id;
        public required RoadVehicleDef Def;
        public required RouteObject Crossing;
        public int Way;              // +1 coming from the +road end, -1 the other
        public double Along, Speed;  // metres from the crossing's middle along its road (+ its +road side), metres a second
        public bool Runs;            // runs the lights
        public double StallFor;      // stalls on the tracks this long (seconds; 0 never)
        public bool Thrown;
        public double ThrownFor;

        /// Its body (a semi's tractor), and a semi's trailer: each where it is and how it's moving once thrown.
        public Part Body = new();
        public Part? Trailer;
    }

    /// A vehicle's part: where its model's origin is (the route's metres) and how it's turned; thrown, how it's moving and spinning.
    private sealed class Part
    {
        public (double X, double Y, double Z) At;
        public Vector3 Velocity, Spin;
        public Quaternion Turn = Quaternion.Identity;

        /// Whether, thrown, it trips and rolls over as it slides along the ground (else it just slides).
        public bool Rolls;

        /// How fast it's tipping over onto the side it's settling on (radians a second).
        public float Tipping;
    }

    /// How likely a thrown part is to trip and roll; how hard the ground drags it (a share of its weight: a car on its side or roof
    /// on grass and ballast), how fast its spin dies on the ground and how quickly one rolling takes up the roll its sliding gives it
    /// (each a second), and how much of the roll it'd have without slipping it gets (the rest lost to the ground at every turn); how
    /// near the ground it's touching it (metres), how much of its fall it bounces back, and, settling onto a side once it's all but
    /// stopped, the nudge that starts it off its edge (a share of gravity's pull).
    private const double RollChance = 0.35;
    private const float TipNudge = 0.15f;
    private const float GroundDrag = 0.9f, GroundSpinLoss = 4f, RollTakeUp = 2f, RollShare = 0.5f, Touching = 0.15f, Bounce = 0.2f;

    /// How hard they brake (metres a second, a second), where they stop short of the crossing's middle (metres), and how far out
    /// they're spawned and leave beyond its road's end (metres).
    /// How far right of the road's middle they drive (metres).
    private const double Lane = 1.8;

    /// How far square off a track's middle a stopped vehicle's front stays at least (metres: a metre behind where the gates stand).
    private const double StopClear = Crossings.MastFromRail + 1.0;

    private const double Braking = 4.5, StopShort = 9.0, OutBeyond = 40.0;

    /// How often a vehicle fouls a crossing (runs it, or stalls on it): Realistic, Gentle.
    private const double Fouls = 1.0 / 120.0, GentleFouls = 1.0 / 600.0;

    /// How long a thrown vehicle lies before it's taken away (seconds), and how often the crossings near trains are looked for.
    private const double LiesFor = 300.0, LookEvery = 1.0;

    /// The most thrown vehicles lying about at once.
    private const int MostThrown = 12;

    /// How heavy a vehicle must be (kg), and how fast the train (metres a second), for it to be able to put the leading car off the
    /// rails; the chance it does (Realistic, Gentle).
    private const double DerailsMass = 10000.0, DerailsSpeed = 8.0, DerailChance = 0.6, GentleDerailChance = 0.05;

    private readonly List<Vehicle> _vehicles = [];
    private readonly Dictionary<(int Crossing, int Way), double> _next = [];
    private readonly Dictionary<int, RouteObject> _near = [];

    /// Each near crossing's road as it's laid (Crossings.Lay: its surface's heights, where its tracks are), laid once it's near; none
    /// where there's no track at it.
    private readonly Dictionary<int, CrossingLayout?> _layouts = [];
    private readonly Random _random = new(11);
    private int _nextId = 1;
    private Railway? _railway;

    /// The route's traffic, and the route's folder it was read from.
    private AiTraffic? _mix;
    private string? _mixFrom;
    private double _clock, _look;

    /// The ground's height at a place (route metres; not finite where it's not known).
    public Func<double, double, double>? Ground { get; set; }

    /// Every road vehicle as it's to be drawn: worked out each step on the host, taken from its snapshot by joined players.
    public List<RoadVehiclePose> Shown { get; } = [];

    /// A train hit a road vehicle (its car that did, and the vehicle's mass, kg): for its cab's jolt.
    public event Action<Train, int, double>? Struck;

    /// On by a step (seconds).
    public void Step(double seconds, Railway railway, IReadOnlyList<Train> trains, CrossingCircuits crossings)
    {
        var settings = RailWerkz.Core.Settings.Settings.Current;
        if (settings.RoadTraffic && _mixFrom != railway.Network.RouteFolder)
            (_mix, _mixFrom) = (AiTraffic.Load(railway.Network.RouteFolder), railway.Network.RouteFolder);
        if (!settings.RoadTraffic || _mix is not { Vehicles.Count: > 0 } mix)
        {
            if (_vehicles.Count > 0)
            {
                _vehicles.Clear();
                Shown.Clear();
            }

            return;
        }

        _railway = railway;
        _clock += seconds;
        _look += seconds;
        if (_look >= LookEvery)
        {
            _look = 0.0;
            Look(railway, trains, mix);
        }

        for (var k = 0; k < _vehicles.Count; k++)
        {
            var vehicle = _vehicles[k];
            if (vehicle.Thrown)
                Tumble(vehicle, seconds);
            else
                Drive(vehicle, seconds, crossings, trains, Tuning.Gentle, mix.Speed);
        }

        // (Those gone taken away, the rest kept in order; then no more than MostThrown lying about at once: the longest lying taken
        // away first.)
        var (kept, thrown) = (0, 0);
        for (var k = 0; k < _vehicles.Count; k++)
        {
            var v = _vehicles[k];
            if (v.Thrown ? v.ThrownFor > LiesFor : v.Way * v.Along < -(v.Crossing.Approach + OutBeyond) || !_near.ContainsKey(v.Crossing.Id))
                continue;
            _vehicles[kept++] = v;
            if (v.Thrown)
                thrown++;
        }

        _vehicles.RemoveRange(kept, _vehicles.Count - kept);
        for (; thrown > MostThrown; thrown--)
        {
            var longest = -1;
            for (var k = 0; k < _vehicles.Count; k++)
                if (_vehicles[k].Thrown && (longest < 0 || _vehicles[k].ThrownFor > _vehicles[longest].ThrownFor))
                    longest = k;
            _vehicles.RemoveAt(longest);
        }

        Shown.Clear();
        foreach (var v in _vehicles)
            Shown.Add(new RoadVehiclePose(v.Id, v.Def.Id, v.Body.At, v.Body.Turn, v.Trailer is { } trailer ? (trailer.At, trailer.Turn) : null));
    }

    /// The crossings near trains (with a road each side of the tracks), and a vehicle spawned out along each one's road each way when
    /// it's due.
    private void Look(Railway railway, IReadOnlyList<Train> trains, AiTraffic mix)
    {
        _near.Clear();
        foreach (var tile in trains.SelectMany(t => t.Path.Legs).Select(l => l.Segment.Tile).Distinct())
            foreach (var o in railway.Network.ObjectsAround(tile))
                if (o.Kind == ObjectKind.Crossing && !o.Island)
                    _near[o.Id] = o;
        foreach (var id in _layouts.Keys.Where(id => !_near.ContainsKey(id)).ToList())
            _layouts.Remove(id);
        foreach (var crossing in _near.Values)
            if (!_layouts.ContainsKey(crossing.Id))
                _layouts[crossing.Id] = Crossings.Lay(crossing, railway.Network.SegmentsNear, railway.ProfileOf, (x, z) =>
                    Ground?.Invoke(x, z) is { } g && double.IsFinite(g) ? g : crossing.Y);
        var fouls = Tuning.Gentle ? GentleFouls : Fouls;
        foreach (var crossing in _near.Values)
            foreach (var way in (ReadOnlySpan<int>)[1, -1])
            {
                if (!_next.TryGetValue((crossing.Id, way), out var due))
                    _next[(crossing.Id, way)] = due = _clock + mix.LeastGap * _random.NextDouble();
                if (_clock < due || _vehicles.Any(v => v.Crossing.Id == crossing.Id && v.Way == way && !v.Thrown && v.Way * v.Along > StopAt(v)))
                    continue;
                _next[(crossing.Id, way)] = _clock + mix.LeastGap + (mix.MostGap - mix.LeastGap) * _random.NextDouble();
                var def = mix.Pick(_random);
                var foul = _random.NextDouble() < fouls;
                var vehicle = new Vehicle
                {
                    Id = _nextId++, Def = def, Crossing = crossing, Way = way, Along = way * (crossing.Approach + OutBeyond), Speed = mix.Speed,
                    Runs = foul && _random.Next(2) == 0, Trailer = def.Trailer is null ? null : new Part(),
                };
                if (foul && !vehicle.Runs)
                    vehicle.StallFor = 45.0 + 75.0 * _random.NextDouble();
                Place(vehicle);
                _vehicles.Add(vehicle);
            }
    }

    /// The way along a crossing's road (+ its +road side: the way its heading points, clockwise from north).
    private static (double X, double Z) RoadWay(RouteObject crossing)
    {
        var heading = crossing.Heading * Math.PI / 180.0;
        return (Math.Sin(heading), -Math.Cos(heading));
    }

    /// The crossing's road's layout, if it's been laid.
    private CrossingLayout? LayoutOf(Vehicle v) => _layouts.TryGetValue(v.Crossing.Id, out var layout) ? layout : null;

    /// How far along its road short of the crossing's middle a vehicle's middle stops (metres, the way it's going), however long it
    /// is: its front a metre behind its gate's arm, where it has gates; and in any case with both corners of its front at least
    /// StopClear square off every track (along a road crossing at a slant, that's further back, and further at the corner nearer the
    /// track: a slant track's crossed sooner at one side of its lane than the other).
    private double StopAt(Vehicle v)
    {
        var half = v.Def.Length * 0.5;
        if (LayoutOf(v) is not { } layout)
            return StopShort + Math.Max(half - 2.4, 0.0);

        // (Its lane, to the right of the way it's going (as Place puts it), across the road: its two edges, the road's left.)
        var (dx, dz) = RoadWay(v.Crossing);
        var side = Math.Sign(v.Way * dz * layout.Left.X - v.Way * dx * layout.Left.Z);
        var (inner, outer) = (side * (Lane - v.Def.Width * 0.5), side * (Lane + v.Def.Width * 0.5));
        var need = double.MinValue;
        foreach (var track in layout.Tracks)
        {
            var clear = StopClear / Crossings.Sine(layout.Way, track.Way);
            need = Math.Max(need, Math.Max(v.Way * layout.TrackAt(track, inner), v.Way * layout.TrackAt(track, outer)) + clear);
        }

        // (Its arm: the gate for traffic coming back, the road's -way, for a vehicle out on its + side.)
        if (v.Crossing.MastGate)
            need = Math.Max(need, v.Way * layout.DeviceAt(Crossings.DeviceOf(v.Way > 0, false)).S + 1.0);
        return need + half;
    }

    /// Whether any of a vehicle's on or near the tracks (over its crossing's panels, or within a couple of metres of them).
    private bool OverTracks(Vehicle v)
    {
        var (from, to) = LayoutOf(v) is { } layout ? (layout.PlateauOuterFrom, layout.PlateauOuterTo) : (-StopShort, StopShort);
        var half = v.Def.Length * 0.5;
        return v.Along - half < to + 2.0 && v.Along + half > from - 2.0;
    }

    /// The road's surface under a place (the route's metres) so far along it and to its left: the crossing's own, its ramps up to the
    /// rails and the panels, where it's laid; out past that, the ground's (the crossing's height where that's not known).
    private double RoadAt(Vehicle v, double s, (double X, double Z) at)
    {
        if (LayoutOf(v) is { } layout && s > layout.From && s < layout.To)
        {
            var left = (at.X - layout.At.X) * layout.Left.X + (at.Z - layout.At.Z) * layout.Left.Z;
            return layout.SurfaceAt(s, Math.Clamp(left, -layout.HalfWidth, layout.HalfWidth));
        }

        var ground = Ground?.Invoke(at.X, at.Z) ?? double.NaN;
        return double.IsFinite(ground) ? ground : v.Crossing.Y;
    }

    /// A driving vehicle put where it's got to on its road, facing the way it's going, its wheels on the road: pitched to it from its
    /// front wheels to its back, and rolled to it from side to side, so it rides up its ramps and over the rails rather than through
    /// them.
    private void Place(Vehicle v)
    {
        var (dx, dz) = RoadWay(v.Crossing);
        // (In the right-hand lane: Lane to the right of the way it's going.)
        var (hx, hz) = (-v.Way * dx, -v.Way * dz);
        (double X, double Z) At(double along, double right) =>
            (v.Crossing.X + dx * along - hz * (Lane + right), v.Crossing.Z + dz * along + hx * (Lane + right));
        if (v.Def.Trailer is { } rig && v.Trailer is { } trailerPart)
        {
            PlaceRig(v, rig, trailerPart, At, (hx, hz));
            return;
        }

        var (x, z) = At(v.Along, 0.0);
        var axle = v.Def.Length * 0.4;
        var (frontAlong, backAlong) = (v.Along - v.Way * axle, v.Along + v.Way * axle);
        var (front, back) = (RoadAt(v, frontAlong, At(frontAlong, 0.0)), RoadAt(v, backAlong, At(backAlong, 0.0)));
        var track = v.Def.Width * 0.4;
        var (right, left) = (RoadAt(v, v.Along, At(v.Along, track)), RoadAt(v, v.Along, At(v.Along, -track)));
        v.Body.At = (x, 0.5 * (front + back), z);
        var forward = Vector3.Normalize(new Vector3((float)(hx * axle * 2.0), (float)(front - back), (float)(hz * axle * 2.0)));
        v.Body.Turn = TrainPoses.Basis(forward, (float)Math.Atan2(right - left, track * 2.0));
    }

    /// How high a semi's fifth wheel and its trailer's kingpin on it stand over the road (metres).
    private const double HitchHeight = 1.2;

    /// A semi put where it's got to on its road: its tractor on its front and drive axles, its trailer hanging from the tractor's
    /// fifth wheel and resting on its own axles, so over a crossing's hump the two bend at the hitch. (at: a place so far along the
    /// road and right of the lane's middle; heading: the way it's going, flat.)
    private void PlaceRig(Vehicle v, RoadTrailer rig, Part trailer, Func<double, double, (double X, double Z)> at, (double X, double Z) heading)
    {
        var def = v.Def;
        // (Places along the rig, metres ahead of its middle: its tractor's middle, its front axle and fifth wheel, its trailer's middle
        // and axles.)
        var tractorMiddle = def.Length * 0.5 - def.TractorLength * 0.5;
        var trailerMiddle = -def.Length * 0.5 + rig.Length * 0.5;
        Vector3 Road(double ahead, double right = 0.0)
        {
            var along = v.Along - v.Way * ahead;
            var p = at(along, right);
            return new Vector3((float)(p.X - v.Crossing.X), (float)RoadAt(v, along, p), (float)(p.Z - v.Crossing.Z));
        }

        // (Its tractor: along the line from where its drive axles meet the road to where its front axle does, rolled to the road.)
        var (front, drive) = (Road(tractorMiddle + def.FrontAxle), Road(tractorMiddle + def.Hitch));
        var forward = front - drive;
        forward = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : new Vector3((float)heading.X, 0f, (float)heading.Z);
        var track = (float)(def.Width * 0.4);
        var roll = MathF.Atan2(Road(tractorMiddle, track).Y - Road(tractorMiddle, -track).Y, track * 2f);
        var turn = TrainPoses.Basis(forward, roll);
        var origin = drive - Vector3.Transform(new Vector3(0f, 0f, (float)def.Hitch), turn);
        v.Body.At = (v.Crossing.X + origin.X, origin.Y, v.Crossing.Z + origin.Z);
        v.Body.Turn = turn;

        // (Its trailer: turned so the line from its axles on the road to its kingpin runs to the fifth wheel.)
        var hitch = origin + Vector3.Transform(new Vector3(0f, (float)HitchHeight, (float)def.Hitch), turn);
        var axles = Road(trailerMiddle + rig.Axle);
        var reach = hitch - axles;
        var flat = MathF.Sqrt(reach.X * reach.X + reach.Z * reach.Z);
        var way = flat > 1e-4f ? new Vector3(reach.X / flat, 0f, reach.Z / flat) : new Vector3((float)heading.X, 0f, (float)heading.Z);
        var pitch = MathF.Atan2(reach.Y, flat) - MathF.Atan2((float)HitchHeight, (float)(rig.Hitch - rig.Axle));
        var trailerTurn = TrainPoses.Basis(Vector3.Normalize(way * MathF.Cos(pitch) + Vector3.UnitY * MathF.Sin(pitch)));
        var trailerOrigin = axles - Vector3.Transform(new Vector3(0f, 0f, (float)rig.Axle), trailerTurn);
        trailer.At = (v.Crossing.X + trailerOrigin.X, trailerOrigin.Y, v.Crossing.Z + trailerOrigin.Z);
        trailer.Turn = trailerTurn;
    }

    /// A vehicle driven on by a step: stopping short of its crossing while its warning's lit (unless it runs it, or can't stop in time),
    /// stalling on the tracks if it's to; and hit by a train on them.
    private void Drive(Vehicle v, double seconds, CrossingCircuits crossings, IReadOnlyList<Train> trains, bool gentle, double cruise)
    {
        var toGo = v.Way * v.Along;
        var lit = crossings.Warnings.TryGetValue(v.Crossing.Id, out var warning) && warning.Lit;
        var target = cruise;
        if (v.StallFor > 0.0 && toGo <= 0.5 && toGo > -2.0)
        {
            target = 0.0;
            v.StallFor -= seconds;
            v.Speed = 0.0;
        }
        else if (lit && !v.Runs && toGo > StopAt(v))
        {
            var room = toGo - StopAt(v);
            var needed = v.Speed * v.Speed / (2.0 * Math.Max(room, 0.05));
            if (needed <= Braking * 1.6)
                target = needed >= Braking * 0.5 || room < 1.0 ? 0.0 : cruise;
        }

        var change = target < v.Speed ? -Braking * 1.6 : 2.5;
        v.Speed = Math.Clamp(v.Speed + change * seconds, Math.Min(target, v.Speed), Math.Max(target, v.Speed));
        if (target == 0.0 && v.Speed < 0.2)
            v.Speed = 0.0;
        v.Along -= v.Way * v.Speed * seconds;
        Place(v);
        if (OverTracks(v))
            Hit(v, trains, gentle);
    }

    /// The thrown vehicles lying within so far of any of these places (the route's metres) taken away (a wreck cleared, and what it
    /// threw about with it).
    public void ClearNear(IReadOnlyList<(double X, double Z)> places, double reach)
    {
        bool Near(Part p) => places.Any(at => (p.At.X - at.X) * (p.At.X - at.X) + (p.At.Z - at.Z) * (p.At.Z - at.Z) < reach * reach);
        if (_vehicles.RemoveAll(v => v.Thrown && (Near(v.Body) || v.Trailer is { } t && Near(t))) == 0)
            return;
        Shown.RemoveAll(p => _vehicles.All(v => v.Id != p.Id));
    }

    /// A vehicle on the tracks hit by a train moving through it: the part of it hit (a semi's tractor or its trailer) thrown off the
    /// front of the car that hit it, the rest of it dragged after more gently (a semi's two torn apart, each tumbling on its own), the
    /// train slowed by what it's given it, its cab jolted, and a heavy one maybe putting the car off the rails.
    private void Hit(Vehicle v, IReadOnlyList<Train> trains, bool gentle)
    {
        if (v.Trailer is { } trailer && v.Def.Trailer is { } rig)
            (_parts[0], _parts[1], _partCount) = ((v.Body, v.Def.BodyLength, v.Def.Mass), (trailer, rig.Length, rig.Mass), 2);
        else
            (_parts[0], _partCount) = ((v.Body, v.Def.Length, v.Def.Mass), 1);
        var parts = _parts.AsSpan(0, _partCount);
        foreach (var train in trains)
        {
            if (!CanHit(train, parts))
                continue;
            for (var i = 0; i < train.Cars.Count; i++)
            {
                var speed = train.Velocity[i];
                if (Math.Abs(speed) < 1.0)
                    continue;
                var car = train.Cars[i];
                var (leg, along) = train.Path.At(train.CentreOf(i));
                var (at, way) = _railway!.Place(leg, along);
                var flat = Math.Max(Math.Sqrt(way.X * way.X + way.Z * way.Z), 1e-6);
                var (ax, az) = (way.X / flat, way.Z / flat);
                for (var k = 0; k < parts.Length; k++)
                {
                    var (part, length, mass) = parts[k];
                    var (rx, rz) = (part.At.X - at.X, part.At.Z - at.Z);
                    if (rx * rx + rz * rz > (car.Def.Length + length) * (car.Def.Length + length))
                        continue;
                    var lengthwise = rx * ax + rz * az;
                    var sideways = Math.Abs(rx * -az + rz * ax);
                    if (Math.Abs(lengthwise) > car.Def.Length * 0.5 + v.Def.Width * 0.5 || sideways > 1.6 + length * 0.5 || Math.Abs(part.At.Y - at.Y) > 3.0)
                        continue;

                    // (Which way the train's going here: towards its front, from a metre ahead.)
                    var (aheadLeg, aheadAlong) = train.Path.At(Math.Max(train.CentreOf(i) - 1.0, 0.0));
                    var ahead = _railway!.Place(aheadLeg, aheadAlong).At;
                    var toFront = new Vector3((float)(ahead.X - at.X), 0f, (float)(ahead.Z - at.Z));
                    toFront = toFront.LengthSquared() > 1e-6f ? Vector3.Normalize(toFront) : new Vector3((float)ax, 0f, (float)az);
                    var going = toFront * (float)speed;
                    var side = (float)(rx * -az + rz * ax) >= 0f ? 1f : -1f;
                    var thrown = going * 0.75f + new Vector3((float)-az, 0f, (float)ax) * side * (1f + (float)Math.Abs(speed) * 0.08f)
                        + Vector3.UnitY * (1f + (float)Math.Abs(speed) * 0.08f);
                    // (Its spin: one that rolls turned over the way it's pushed (its top going with it, about the line across the push),
                    // with a little tumble in it; else a tumble any way.)
                    var over = Vector3.Cross(Vector3.UnitY, thrown with { Y = 0f });
                    over = over.LengthSquared() > 1e-6f ? Vector3.Normalize(over) : Vector3.UnitX;
                    Vector3 Spin(float amount, bool rolls) =>
                        (rolls ? over * amount : Vector3.Zero)
                        + new Vector3((float)_random.NextDouble() - 0.5f, (float)_random.NextDouble() - 0.5f, (float)_random.NextDouble() - 0.5f) * amount * (rolls ? 0.4f : 1f);
                    v.Thrown = true;
                    part.Rolls = _random.NextDouble() < RollChance;
                    (part.Velocity, part.Spin) = (thrown, Spin(1.2f + (float)Math.Abs(speed) * 0.1f, part.Rolls));
                    // (The rest of it, torn off its hitch: given a share of that, and turning more slowly.)
                    var given = mass;
                    for (var other = 0; other < parts.Length; other++)
                        if (other != k)
                        {
                            parts[other].Item1.Rolls = _random.NextDouble() < RollChance;
                            (parts[other].Item1.Velocity, parts[other].Item1.Spin) = (thrown * 0.35f, Spin(0.6f + (float)Math.Abs(speed) * 0.05f, parts[other].Item1.Rolls));
                            given += parts[other].Item3 * 0.35;
                        }

                    // (The train gives what it hit about its own speed and a fifth again, losing that much momentum.)
                    train.Strike(i, given * Math.Abs(speed) * 1.2 * Math.Sign(speed));
                    if (mass >= DerailsMass && Math.Abs(speed) >= DerailsSpeed && _random.NextDouble() < (gentle ? GentleDerailChance : DerailChance))
                        car.Derailed = Derailment.Collision;
                    Struck?.Invoke(train, i, given);
                    return;
                }
            }
        }
    }

    /// A vehicle's parts (its body, and a semi's trailer: each with its length and mass), filled in for each Hit.
    private readonly (Part Part, double Length, double Mass)[] _parts = new (Part, double, double)[2];
    private int _partCount;

    /// Whether any of a train's moving cars could be near enough any of these parts to hit it, from one place on its track (its
    /// cars' middles' midpoint) rather than every car's: none of its cars is further along its track from there than half the train
    /// (and further along the track is never nearer across the ground), allowed a quarter over and some metres besides, so it never
    /// leaves out one that's near.
    private bool CanHit(Train train, ReadOnlySpan<(Part Part, double Length, double Mass)> parts)
    {
        var (longest, moving) = (0.0, false);
        for (var i = 0; i < train.Cars.Count; i++)
        {
            longest = Math.Max(longest, train.Cars[i].Def.Length);
            if (Math.Abs(train.Velocity[i]) >= 1.0)
                moving = true;
        }

        if (!moving)
            return false;
        var (front, back) = (train.CentreOf(0), train.CentreOf(train.Cars.Count - 1));
        var (leg, along) = train.Path.At((front + back) * 0.5);
        var at = _railway!.Place(leg, along).At;
        foreach (var (part, length, _) in parts)
        {
            var reach = (back - front) * 0.5 * 1.25 + 20.0 + longest + length;
            var (rx, rz) = (part.At.X - at.X, part.At.Z - at.Z);
            if (rx * rx + rz * rz <= reach * reach)
                return true;
        }

        return false;
    }

    /// A thrown vehicle on by a step: each of its parts falling, tumbling, bouncing off the ground and sliding to a stop.
    private void Tumble(Vehicle v, double seconds)
    {
        v.ThrownFor += seconds;
        Tumble(v, v.Body, (float)seconds, v.Def.BodyLength);
        if (v.Trailer is { } trailer && v.Def.Trailer is { } rig)
            Tumble(v, trailer, (float)seconds, rig.Length);
    }

    /// A part on by a step (this long: metres); its box (as wide and tall as its vehicle) kept out of the ground by its lowest corner,
    /// so on its side or its roof it lies on that, not sunk into it.
    private void Tumble(Vehicle v, Part p, float dt, double length)
    {
        p.Velocity.Y -= 9.81f * dt;
        p.At = (p.At.X + p.Velocity.X * dt, p.At.Y + p.Velocity.Y * dt, p.At.Z + p.Velocity.Z * dt);
        var spin = p.Spin.Length();
        if (spin > 1e-4f)
            p.Turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(p.Spin / spin, spin * dt) * p.Turn);
        // (Where the ground isn't known, the crossing's level: it never falls through.)
        var ground = Ground?.Invoke(p.At.X, p.At.Z) ?? double.NaN;
        if (!double.IsFinite(ground))
            ground = v.Crossing.Y;
        var lowest = float.MaxValue;
        var (half, height, ends) = ((float)v.Def.Width * 0.5f, (float)v.Def.Height, (float)length * 0.5f);
        for (var c = 0; c < 8; c++)
            lowest = MathF.Min(lowest, Vector3.Transform(new Vector3((c & 1) == 0 ? -half : half, (c & 2) == 0 ? 0f : height, (c & 4) == 0 ? -ends : ends), p.Turn).Y);
        // (On the ground, or as good as: a corner swung down into it lifts it out, but that lift isn't speed, and the ground drags it
        // while it's that near, so a box turning over doesn't hop along it frictionless between its corners.)
        var gap = (float)(p.At.Y + lowest - ground);
        if (gap >= Touching)
            return;
        if (gap < 0f)
            p.At = (p.At.X, p.At.Y - gap, p.At.Z);
        if (p.Velocity.Y < 0f)
            p.Velocity.Y = -p.Velocity.Y * Bounce;
        var flat = new Vector3(p.Velocity.X, 0f, p.Velocity.Z);
        var going = flat.Length();
        // (One that rolls: the ground catching it as it slides turns it over, though slipping, more slowly than it would roll.)
        if (p.Rolls && going > 2f)
            p.Spin += (Vector3.Cross(Vector3.UnitY, flat) * (RollShare / (float)(v.Def.Width * 0.5)) - p.Spin) * MathF.Min(RollTakeUp * dt, 1f);
        else
            p.Spin *= MathF.Max(1f - GroundSpinLoss * dt, 0f);
        if (going > 1e-3f)
            p.Velocity -= flat / going * MathF.Min(going, GroundDrag * 9.81f * dt);

        // (All but stopped: it falls onto whichever it's nearest lying on, its wheels, its roof or a side, not left balanced on an edge:
        // tipping over its edge as a toppling box does, slowly at first and faster and faster as its weight comes out past the edge
        // (gravity's pull on it over its size, by how far its middle's out past the edge: none balanced on it, 45° from lying flat),
        // landing with a knock.)
        if (going >= 1f || p.Spin.LengthSquared() >= 1f)
        {
            p.Tipping = 0f;
            return;
        }

        var upward = Vector3.Transform(Vector3.UnitY, Quaternion.Conjugate(p.Turn));
        var face = Math.Abs(upward.X) > Math.Abs(upward.Y) ? new Vector3(MathF.Sign(upward.X), 0f, 0f) : new Vector3(0f, MathF.Sign(upward.Y), 0f);
        var faceUp = Vector3.Transform(face, p.Turn);
        var axis = Vector3.Cross(faceUp, Vector3.UnitY);
        var sine = axis.Length();
        var angle = MathF.Atan2(sine, Vector3.Dot(faceUp, Vector3.UnitY));
        p.Spin *= MathF.Max(1f - GroundSpinLoss * dt, 0f);
        if (sine < 1e-4f || angle < 0.003f && MathF.Abs(p.Tipping) < 0.05f)
        {
            p.Tipping = 0f;
            return;
        }

        var size = MathF.Max((float)v.Def.Height, (float)v.Def.Width) * 0.5f;
        p.Tipping += 9.81f / size * (TipNudge + MathF.Sin(MathF.Max(MathF.PI * 0.25f - angle, 0f))) * dt;
        var turn = p.Tipping * dt;
        if (turn >= angle)
            (turn, p.Tipping) = (angle, 0f);
        p.Turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis / sine, turn) * p.Turn);
    }
}
