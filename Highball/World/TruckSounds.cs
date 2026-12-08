using System.Runtime.CompilerServices;
using Highball.Sim;
using RailWerkz.Core.Audio;

namespace Highball.World;

/// The wheels on the rails (the Trucks bank: Tools/Audio/project trucks.js), heard from the camera at every truck within Reach, as Run8
/// plays them (its AxleRoll, AxleClank and AxleSqueal, read from its code):
///   Roll     each truck's rolling, from as it moves (0.3 mph, or its wheels slipping) till it's stopped: with its speed, its brake
///            cylinder (its brake squeal) and, an engine's, its wheels slipping.
///   Clank    once for each of its axles in turn (one after another as far apart as its axles at its speed) as it goes over a turnout's
///            points or frog, or a diamond.
///   Squeal   a flange squealing, within SquealReach and from 8 mph: looked at again every 0.2 to 2 s, and played by a chance Run8's
///            way: 2 in 100 on the straight, on a curve 15 times the inches of cant it'd want at that speed (our track has none).
public sealed class TruckSounds : IDisposable
{
    private const string Bank = "Trucks";

    /// How far they're heard (metres: Run8's trucks within 350 m, its squeals within 100); let go a little further out.
    private const double Reach = 350.0, SquealReach = 100.0, LetGo = 1.1;

    /// Run8's: rolling from 0.3 mph till under 0.1 (or its wheels slipping); squeals from 8 mph (m/s).
    private const double RollFrom = 0.3 * Mph, RollTill = 0.1 * Mph, SquealFrom = 8.0 * Mph, Mph = 0.44704;

    /// How far apart a truck's axles are (metres): a two-axle freight truck's, and a three-axle engine truck's.
    private const double TwoAxle = 1.78, ThreeAxle = 2.0;

    /// One truck's: its rolling, where it was on the track, and its clanks and squeals to come.
    private sealed class Truck
    {
        public Emitter? Roll;
        public TrackSegment? Segment;
        public double Along;
        public int Clanks;
        public double ClankIn;
        public double SquealIn;
        public bool Seen;
    }

    private readonly Dictionary<(long Key, int Truck), Truck> _trucks = [];
    private readonly List<Emitter> _once = [];
    private readonly Random _random = new();
    private bool _bank;

    /// Where on each segment a truck clanks (metres from its From node), found the first time it's wanted, kept with it.
    private readonly ConditionalWeakTable<TrackSegment, double[]> _clanks = new();

    /// Brought up to date for this frame (the trains' poses, the simulation, the ground, the camera in world metres, dt seconds).
    public void Update(IReadOnlyList<VehiclePose> poses, Simulation simulation, TerrainSource source, (double X, double Y, double Z) camera, float dt)
    {
        if (!_bank)
        {
            AudioEngine.LoadBank(Bank);
            _bank = true;
        }

        foreach (var truck in _trucks.Values)
            truck.Seen = false;
        var trains = new Dictionary<int, Train>(simulation.Trains.Count);
        foreach (var train in simulation.Trains)
            trains[train.Id] = train;
        var railway = simulation.Railway;

        foreach (var pose in poses)
        {
            if (!trains.TryGetValue((int)(pose.Key / TrainPoses.KeysPerTrain), out var train) || (int)(pose.Key % TrainPoses.KeysPerTrain) is var index && index >= train.Cars.Count)
                continue;
            var car = train.Cars[index];
            var speed = Math.Abs(train.Velocity[index]);
            var slip = (float)(car.Systems?.WheelSlip ?? 0.0);
            var axles = Math.Max(car.Def.Axles / 2, 1);
            for (var k = 0; k < 2; k++)
            {
                var part = k == 0 ? pose.FrontTruck : pose.RearTruck;
                var (wx, wz) = source.FromRoute((part.At.X, part.At.Z));
                var at = new float3((float)(wx - camera.X), (float)(part.At.Y + 0.3 - camera.Y), (float)(wz - camera.Z));
                var distance = Math.Sqrt(at.X * at.X + at.Y * at.Y + at.Z * at.Z);
                var key = (pose.Key, k);
                var known = _trucks.TryGetValue(key, out var truck);
                if (distance > Reach * (known ? LetGo : 1.0))
                    continue;
                if (!known)
                    _trucks[key] = truck = new Truck { SquealIn = _random.NextDouble() * 2.0 };
                truck!.Seen = true;
                var dull = SoundTuning.Current.Dull(distance);
                var kmh = (float)(speed * 3.6);

                // (Where it is on the track: its train's path, back from its front to its truck.)
                var fromFront = train.CentreOf(index) - (k == 0 ? car.Def.FrontTruck : car.Def.RearTruck) * car.Facing;
                var (leg, along) = train.Path.At(fromFront);
                var on = leg.Forward ? along : leg.Length - along;
                if (truck.Segment is { } was && speed > 0.01 && Crossed(railway, was, truck.Along, leg.Segment, on))
                    (truck.Clanks, truck.ClankIn) = (axles, 0.0);
                (truck.Segment, truck.Along) = (leg.Segment, on);

                // (Its rolling: from as it moves till it's stopped.)
                var rolling = truck.Roll is null ? speed > RollFrom || slip > 0.02f : speed > RollTill || slip > 0.0f;
                if (!rolling && truck.Roll is not null)
                {
                    truck.Roll.Stop();
                    _once.Add(truck.Roll);
                    truck.Roll = null;
                }

                if (rolling && (truck.Roll ??= Emitter.Make("event:/Trucks/Roll")) is { } roll)
                {
                    roll.Place(at, default, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
                    roll.Set("Speed", kmh);
                    roll.Set("Cylinder", (float)car.Cylinder);
                    roll.Set("Slip", slip);
                    roll.Set("Dull", dull);
                    roll.Start();
                }

                // (Its axles clanking over what it's crossed, one after another.)
                if (truck.Clanks > 0 && (truck.ClankIn -= dt) <= 0.0)
                {
                    Once("event:/Trucks/Clank", at, kmh, dull);
                    truck.Clanks--;
                    truck.ClankIn = (axles == 3 ? ThreeAxle : TwoAxle) / Math.Max(speed, 0.5);
                }

                // (A flange squealing now and then: Run8's chance, looked at again in 0.2 to 2 s.)
                if (distance <= SquealReach && speed >= SquealFrom && (truck.SquealIn -= dt) <= 0.0)
                {
                    var roll100 = _random.NextDouble() * 100.0;
                    if (roll100 <= SquealChance(Railway.Curvature(leg, along), speed / Mph, TrackCant.At(leg.Segment, leg.ShareAt(along))))
                        Once("event:/Trucks/Squeal", at, kmh, dull);
                    truck.SquealIn = 0.2 + 1.8 * roll100 / 100.0;
                }
            }
        }

        foreach (var key in _trucks.Where(kv => !kv.Value.Seen).Select(kv => kv.Key).ToList())
        {
            _trucks[key].Roll?.Dispose();
            _trucks.Remove(key);
        }

        for (var k = _once.Count - 1; k >= 0; k--)
            if (!_once[k].Playing)
            {
                _once[k].Dispose();
                _once.RemoveAt(k);
            }
    }

    /// Run8's chance in 100 of a squeal (curvature 1 / metres, speed mph, the cant laid there in inches, either rail): on a curve, 15 times
    /// the cant it'd want (inches: 0.00067 times its degrees of curve times the speed squared) less what it has; 2 on the straight.
    private static double SquealChance(double curvature, double mph, double cant) =>
        curvature > 0.0 ? Math.Abs(0.00067 * DegreesOfCurve(curvature) * mph * mph - Math.Abs(cant)) * 15.0 : 2.0;

    /// A curve's degrees (the angle a 100 ft arc of it turns through) from its curvature (1 / metres).
    private static double DegreesOfCurve(double curvature) => 5729.578 / 3.28084 * curvature;

    /// Whether a truck's gone over somewhere it clanks between where it was (a segment, metres from its From node) and where it is: on the
    /// one segment, between the two; onto the next, from where it was to their shared node and on from there (the node once).
    private bool Crossed(Railway railway, TrackSegment was, double wasAlong, TrackSegment now, double nowAlong)
    {
        if (was == now)
            return Between(Clanks(railway, now), wasAlong, nowAlong);
        var shared = was.From == now.From || was.From == now.To ? was.From : was.To == now.From || was.To == now.To ? was.To : null;
        if (shared is null)
            return false;
        var (wasEnd, nowStart) = (shared == was.From ? 0.0 : was.Part.Length, shared == now.From ? 0.0 : now.Part.Length);
        return Between(Clanks(railway, was), wasAlong, wasEnd) || Between(Clanks(railway, now), nowStart, nowAlong);
    }

    /// Whether any of a segment's clanks is past one place up to another (not at the first: it was there already).
    private static bool Between(double[] clanks, double from, double to)
    {
        foreach (var c in clanks)
            if (from < to ? c > from && c <= to : c < from && c >= to)
                return true;
        return false;
    }

    /// Where a truck clanks along a segment (metres from its From node): at a turnout's points (an end of it there), at each frog (a
    /// turnout's lead on from its points along its routes, about where its routes are a gauge apart: √(2 R gauge)), and where a diamond
    /// crosses it.
    private double[] Clanks(Railway railway, TrackSegment segment)
    {
        if (_clanks.TryGetValue(segment, out var known))
            return known;
        var network = railway.Network;
        var found = new List<double>();
        foreach (var (node, end) in new[] { (segment.From, 0.0), (segment.To, segment.Part.Length) })
        {
            if (network.JunctionAt(node) is { Kind: not JunctionKind.Diamond })
                found.Add(end);

            // (A frog: back from this end through plain track (nodes of two segments) to a turnout's points this way leaves along one
            // of its routes; the frog its lead on from them, if that's on this segment.)
            var (at, through, back) = (node, segment, 0.0);
            for (var steps = 0; steps < 8 && back < 80.0; steps++)
            {
                if (network.JunctionAt(at) is { Kind: not JunctionKind.Diamond } junction)
                {
                    var lead = Math.Sqrt(2.0 * JunctionGeometry.RadiusOf(junction.Number) * JunctionGeometry.Gauge) - back;
                    var route = network.TurnoutEnds(junction).Exists(t => t.Points == at && (t.Normal.FirstOrDefault() == through || t.Reverse.FirstOrDefault() == through));
                    if (route && lead > 0.0 && lead < segment.Part.Length)
                        found.Add(end == 0.0 ? lead : segment.Part.Length - lead);
                    break;
                }

                if (at.Segments.Count != 2)
                    break;
                through = TrackNetwork.Beyond(at, through);
                back += through.Part.Length;
                at = through.From == at ? through.To : through.From;
            }
        }

        // (A diamond: where it crosses, the nearest place on the segment to it.)
        foreach (var junction in network.Junctions.Values)
            if (junction.Kind == JunctionKind.Diamond && junction.Crossing.Contains(segment.Id))
                found.Add(Nearest(railway, segment, junction.At));

        var clanks = found.ToArray();
        _clanks.AddOrUpdate(segment, clanks);
        return clanks;
    }

    /// How far along a segment (from its From node) the place on it nearest a point is (the route's metres).
    private static double Nearest(Railway railway, TrackSegment segment, (double X, double Z) point)
    {
        var leg = new Leg(segment, true);
        var (best, bestAlong) = (double.MaxValue, 0.0);
        for (var a = 0.0; a <= leg.Length; a += 0.5)
        {
            var ((x, _, z), _) = railway.Place(leg, a);
            var d = (x - point.X) * (x - point.X) + (z - point.Z) * (z - point.Z);
            if (d < best)
                (best, bestAlong) = (d, a);
        }

        return bestAlong;
    }

    private void Once(string path, float3 at, float kmh, float dull)
    {
        if (Emitter.Make(path) is not { } emitter)
            return;
        emitter.Place(at, default, new float3(0f, 0f, 1f), new float3(0f, 1f, 0f));
        emitter.Set("Speed", kmh);
        emitter.Set("Dull", dull);
        emitter.Start();
        _once.Add(emitter);
    }

    public void Dispose()
    {
        foreach (var truck in _trucks.Values)
            truck.Roll?.Dispose();
        _trucks.Clear();
        foreach (var emitter in _once)
            emitter.Dispose();
        _once.Clear();
    }
}
