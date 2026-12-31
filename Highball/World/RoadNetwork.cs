using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using RailWerkz.Core.IO;

namespace Highball.World;

/// What a road is: its preset (RoadSection.Of: its lanes, their width, its shoulders, any median, and how it's painted).
public enum RoadType { Freeway, DividedHighway, Arterial, TwoLaneHighway, Collector, Local, Service, Dirt, Driveway, OneWay, FreewayDivider, Ramp, TurnLane, OneWayStreet, Alley, Industrial,
    Gravel, CityStreet, Neighborhood, Boulevard, WideBoulevard }

/// Sides of a road that have something along them: left and right as its part runs, or, a one-way road's, as its traffic does.
[Flags]
public enum RoadSides { None = 0, Left = 1, Right = 2, Both = 3 }

/// How worn asphalt and its paint are: as it comes (a road's preset's, RoadSection.Wear; a surface's, worn), or as set. The numbers are
/// track.frag's (Crossings.Laid).
public enum RoadCondition { Usual = 0, New = 1, Worn = 2, Old = 3 }

/// What's been set along a road's edges (each none: its preset's): whether it has curbs, which sides a sidewalk, whether a grass strip
/// lies between the two, and which sides are parked along (a two-way road's: both or neither); and whether a curbed median's paved in
/// concrete (else grass). And its condition.
public readonly record struct RoadEdges(bool? Curbs = null, RoadSides? Walk = null, bool? Strip = null, RoadSides? Parking = null, bool Paved = false,
    RoadCondition Condition = RoadCondition.Usual);

/// How a road's centre's painted: not at all, a dashed yellow line (passing allowed), a double yellow (no passing), or a solid and a
/// dashed side by side (passing allowed only from the dashed side): SolidDashed the solid on the left of the way the piece runs (its
/// part's From to its To), DashedSolid the dashed there.
public enum CentreLine { None, Dashed, Double, SolidDashed, DashedSolid }

/// A road's cross-section, as its preset has it (metres): lanes each way and how wide each is; the shoulder outside them and (divided)
/// inside them; the median between its two carriageways (none: one carriageway, crowned in its middle); how its centre's painted, whether
/// its edges are (white outside, yellow inside a divided road's), and its lanes dashed white between; the surface it's laid in at first;
/// and the radius of its kerbs' corners where it meets another road at a junction (the smaller of the two roads' taken). One way: one
/// carriageway, all its lanes (LanesEach) the one way, its shoulder on their right Shoulder and on their left InnerShoulder, its edge on
/// their left painted yellow and on their right white, its lanes dashed white between, its surface falling from their left to their
/// right (no crown, no centre line). Group: where it's listed (Groups); Rank: how big a road it is where roads meet (the lowest runs
/// through); Fewest, Most: the lanes (each way; a one-way road's in all) it can be set to have (none: always LanesEach). Turn: a lane
/// down its middle both ways turn left from, as wide (its InnerShoulder half of it). Barrier: its median a concrete divider, as wide.
/// GravelEdge: its shoulders gravel, not paved. CanCurb: whether it can have curbs, and Curbs whether it has: each side's pavement (Outer)
/// ends at a curb's face, the last Gutter of it a concrete gutter, a median's sides the same (its InnerShoulders their gutters);
/// behind the curb a grass strip (Strip, StripWide wide), then a sidewalk (WalkWide) on the sides that have one (Walk). CanPark, Parking:
/// the sides parked along, ParkWide of its shoulder there. PavedMedian: a curbed median's concrete, not grass.
public sealed record RoadSection(string Name, int LanesEach, double Lane, double Shoulder, double InnerShoulder, double Median, CentreLine Centre,
    bool EdgeLines, string Surface, double Corner, bool OneWay = false, double Mph = 25.0, string Group = "", int Rank = 0, int Fewest = 0, int Most = 0,
    double Turn = 0.0, bool Barrier = false, bool GravelEdge = false, bool CanCurb = false, bool Curbs = false, RoadSides Walk = RoadSides.None, double WalkWide = 1.5,
    bool Strip = false, double StripWide = 1.8, bool CanPark = false, RoadSides Parking = RoadSides.None, bool PavedMedian = false, RoadCondition Condition = RoadCondition.Usual)
{
    /// A curb's width and height over the gutter, the gutter's width, and a parked car's lane's (metres: 6 in., 6 in., 1 ft, 8 ft).
    public const double CurbWide = 0.15, CurbHigh = 0.15, Gutter = 0.3, ParkWide = 2.4;

    /// Whether a side (1 its left, -1 its right: RoadSides') has a sidewalk; how far past the pavement's edge it starts; how far past it
    /// the road goes in all there: its curb, its strip and its sidewalk (nothing without curbs).
    public bool WalkOn(double side) => Curbs && (Walk & (side > 0.0 ? RoadSides.Left : RoadSides.Right)) != 0;
    public double WalkFrom => CurbWide + (Strip ? StripWide : 0.0);
    public double Past(double side) => !Curbs ? 0.0 : WalkOn(side) ? WalkFrom + WalkWide : CurbWide;

    /// How far it goes from its middle in all, on the side it goes further: its pavement, curb and sidewalk.
    public double Full => Outer + Math.Max(Past(1.0), Past(-1.0));

    /// How worn its asphalt and its paint are (Crossings.Laid; RoadCondition's numbers): as set, else worn, the small roads old.
    public int Wear => (int)(Condition != RoadCondition.Usual ? Condition : Rank >= OldRank ? RoadCondition.Old : RoadCondition.Worn);
    private const int OldRank = 50;

    /// Whether it's a curbed median down its middle.
    public bool CurbedMedian => Curbs && Divided && !Barrier;

    /// The same road with its edges as set.
    private RoadSection Edged(RoadEdges edges)
    {
        var curbs = CanCurb && (edges.Curbs ?? Curbs);
        var parking = CanPark ? edges.Parking ?? Parking : RoadSides.None;
        double Room(RoadSides side) => ((parking & side) != 0 ? ParkWide : 0.0) - ((Parking & side) != 0 ? ParkWide : 0.0);
        return this with
        {
            Curbs = curbs, Walk = curbs ? edges.Walk ?? Walk : RoadSides.None, Strip = edges.Strip ?? Strip, Parking = parking,
            Shoulder = Shoulder + Room(RoadSides.Right), InnerShoulder = InnerShoulder + (OneWay ? Room(RoadSides.Left) : 0.0), PavedMedian = edges.Paved, Condition = edges.Condition,
        };
    }

    /// How far a carriageway's lanes reach from the road's middle: its edge line (the inner shoulder and its lanes).
    public double EdgeLine => Inner + InnerShoulder + LanesEach * Lane;

    /// How far a carriageway's paved from the road's middle to its outer edge, and from its middle to its inner edge (a divided road's;
    /// nothing for one carriageway). A one-way road's middle is its pavement's.
    public double Outer => OneWay ? (InnerShoulder + LanesEach * Lane + Shoulder) * 0.5 : Median * 0.5 + InnerShoulder + LanesEach * Lane + Shoulder;

    /// Whether a line's painted down its middle, as chosen for each piece (CentreLine).
    public bool HasCentre => !Divided && !OneWay && Turn == 0.0;

    /// How many lanes a one-way road can have.
    public const int MostLanes = 8;
    public double Inner => Median > 0.0 ? Median * 0.5 : 0.0;
    public bool Divided => Median > 0.0;

    /// A road's paint (the MUTCD's): a line's width, a dashed line's dash and the gap after it, how far each line of a double yellow is
    /// from the middle, and how far the paint's lifted over the surface (metres). The roads' and the crossings' alike, so they meet.
    public const double LineWidth = 0.12, Dash = 3.0, Gap = 9.0, DoubleOffset = 0.1, PaintLift = 0.006;

    /// The centre lines' names, in CentreLine's order (the Edit page's choice).
    public static readonly string[] CentreNames = ["None", "Dashed", "Double", "Solid | dashed", "Dashed | solid"];

    /// The centre's lines as a piece running the other way has them (a solid and a dashed swap sides).
    public static CentreLine Reversed(CentreLine centre) => centre switch
    {
        CentreLine.SolidDashed => CentreLine.DashedSolid,
        CentreLine.DashedSolid => CentreLine.SolidDashed,
        _ => centre,
    };

    /// Each line of a centre: how far left of the middle, and whether it's dashed.
    public static (double Left, bool Dashed)[] CentreLines(CentreLine centre) => centre switch
    {
        CentreLine.Dashed => [(0.0, true)],
        CentreLine.Double => [(DoubleOffset, false), (-DoubleOffset, false)],
        CentreLine.SolidDashed => [(DoubleOffset, false), (-DoubleOffset, true)],
        CentreLine.DashedSolid => [(DoubleOffset, true), (-DoubleOffset, false)],
        _ => [],
    };

    /// The worn stripes of the paint's texture (the Road.Lines use's: RoadLines020C's rows, from its top) whole along their length.
    private static readonly int[] SolidStripes = [4, 5, 7];

    /// A line's material (track.frag's Line): yellow or white, its stripe one of SolidStripes picked by a number (a piece's, a line's); how
    /// worn it is (Wear) its number's whole part.
    public static float2 LineMaterial(bool yellow, int pick, int wear) =>
        new(9f, wear + (SolidStripes[(pick % SolidStripes.Length + SolidStripes.Length) % SolidStripes.Length] + (yellow ? 8 : 0) + 0.5f) / 16f);

    /// A line's material with which way across the road its left edge is from its right, in what's left of its number past its stripe (an
    /// even half: none, a mark that's not a line): track.vert widens it that way far off, so it's never thinner than a pixel.
    public static float2 Across(float2 material, double x, double z)
    {
        var turn = Math.Atan2(z, x) / Math.Tau;
        return new(material.X, (MathF.Floor(material.Y * 16f) + 0.05f + 0.4f * (float)(turn - Math.Floor(turn))) / 16f);
    }

    /// How wide it's paved from edge to edge (a divided road's median and all).
    public double Width => Outer * 2.0;

    /// The same road paved so wide from edge to edge: its lanes made wider or narrower to it (its shoulders and median kept).
    private RoadSection Sized(double width) =>
        this with { Lane = Math.Max((width * 0.5 - Median * 0.5 - InnerShoulder - Shoulder) / LanesEach, 0.5) };

    /// Each preset (US practice: AASHTO's lane and shoulder widths, the MUTCD's lines; its design speed, for how long a taper to it
    /// is: RoadMeshes.Narrowing), in RoadType's order.
    private static readonly RoadSection[] All =
    [
        new("Freeway", 2, 3.66, 3.0, 1.2, 8.0, CentreLine.None, true, "Asphalt", 15.0, Mph: 65.0, Group: Highways, Rank: 0, Fewest: 2, Most: 6),
        new("Divided highway", 2, 3.66, 2.4, 1.0, 12.0, CentreLine.None, true, "Asphalt", 15.0, Mph: 55.0, Group: Highways, Rank: 10, Fewest: 2, Most: 4),
        new("4-lane arterial", 2, 3.35, 0.6, 0.0, 0.0, CentreLine.Double, true, "Asphalt", 12.0, Mph: 45.0, Group: MainRoads, Rank: 20, CanCurb: true),
        new("2-lane highway", 1, 3.66, 2.4, 0.0, 0.0, CentreLine.Dashed, true, "Asphalt", 15.0, Mph: 55.0, Group: Highways, Rank: 30),
        new("2-lane collector", 1, 3.35, 0.6, 0.0, 0.0, CentreLine.Double, true, "Asphalt", 9.0, Mph: 35.0, Group: MainRoads, Rank: 40, CanCurb: true),
        new("Local street", 1, 3.0, 0.3, 0.0, 0.0, CentreLine.None, false, "Asphalt", 7.5, Mph: 25.0, Group: Streets, Rank: 50, CanCurb: true),
        new("Service road", 1, 2.0, 0.3, 0.0, 0.0, CentreLine.None, false, "Asphalt", 4.5, Mph: 15.0, Group: SmallRoads, Rank: 60),
        new("Dirt road", 1, 2.5, 0.0, 0.0, 0.0, CentreLine.None, false, "Dirt", 6.0, Mph: 25.0, Group: SmallRoads, Rank: 70),
        new("Driveway", 1, 1.6, 0.0, 0.0, 0.0, CentreLine.None, false, "Concrete", 1.5, Mph: 10.0, Group: SmallRoads, Rank: 80),
        new("One-way highway", 2, 3.66, 3.0, 1.2, 0.0, CentreLine.None, true, "Asphalt", 15.0, true, 65.0, Group: Highways, Rank: 5, Fewest: 1, Most: MostLanes),
        new("Freeway with divider", 3, 3.66, 3.0, 3.0, DividerWidth, CentreLine.None, true, "Concrete", 15.0, Mph: 65.0, Group: Highways, Rank: 0, Fewest: 2, Most: 6,
            Barrier: true),
        new("Ramp", 1, 4.6, 2.4, 1.2, 0.0, CentreLine.None, true, "Asphalt", 15.0, true, 35.0, Group: Highways, Rank: 45, Fewest: 1, Most: 2),
        new("Center turn lane road", 2, 3.35, 0.6, TurnWidth * 0.5, 0.0, CentreLine.None, true, "Asphalt", 12.0, Mph: 45.0, Group: MainRoads, Rank: 20, Fewest: 1, Most: 3,
            Turn: TurnWidth, CanCurb: true, Curbs: true, Walk: RoadSides.Both, Strip: true, StripWide: 1.2),
        new("One-way street", 2, 3.35, 0.3, 0.3 + ParkWide, 0.0, CentreLine.None, true, "Asphalt", 6.0, true, 30.0, Group: Streets, Rank: 35, Fewest: 1, Most: 4,
            CanCurb: true, Curbs: true, Walk: RoadSides.Both, WalkWide: 2.4, CanPark: true, Parking: RoadSides.Left),
        new("Alley", 1, 2.45, 0.0, 0.0, 0.0, CentreLine.None, false, "Concrete", 3.0, Mph: 10.0, Group: Streets, Rank: 58),
        new("Industrial road", 1, 3.96, 1.8, 0.0, 0.0, CentreLine.Double, false, "Concrete", 12.0, Mph: 30.0, Group: SmallRoads, Rank: 55, GravelEdge: true),
        new("Gravel road", 1, 2.75, 0.0, 0.0, 0.0, CentreLine.None, false, "Gravel", 6.0, Mph: 25.0, Group: SmallRoads, Rank: 65),
        new("City street", 1, 3.35, 0.3 + ParkWide, 0.0, 0.0, CentreLine.Dashed, false, "Asphalt", 6.0, Mph: 25.0, Group: Streets, Rank: 34, Fewest: 1, Most: 2,
            CanCurb: true, Curbs: true, Walk: RoadSides.Both, WalkWide: 3.0, CanPark: true, Parking: RoadSides.Both),
        new("Neighborhood street", 1, 4.1, 0.3, 0.0, 0.0, CentreLine.None, false, "Asphalt", 6.0, Mph: 25.0, Group: Streets, Rank: 48,
            CanCurb: true, Curbs: true, Walk: RoadSides.Both, Strip: true),
        new("Boulevard", 2, 3.35, 0.3, 0.3, 4.3, CentreLine.None, false, "Asphalt", 9.0, Mph: 35.0, Group: MainRoads, Rank: 16, Fewest: 1, Most: 3,
            CanCurb: true, Curbs: true, Walk: RoadSides.Both, WalkWide: 1.8, Strip: true),
        new("Wide boulevard", 3, 3.66, 0.3, 0.3, 17.7, CentreLine.None, false, "Asphalt", 12.0, Mph: 45.0, Group: MainRoads, Rank: 14, Fewest: 2, Most: 4,
            CanCurb: true, Curbs: true, Walk: RoadSides.Both, WalkWide: 1.8, Strip: true),
    ];

    /// The groups the presets are listed in; a concrete divider's width at its foot, and a turning lane's (metres).
    private const string Highways = "Highways", MainRoads = "Main roads", Streets = "Streets", SmallRoads = "Small roads";
    public const double DividerWidth = 0.61;
    private const double TurnWidth = 3.66;

    /// The presets as they're listed: a group after another, the biggest roads of each first.
    public static readonly RoadType[] Listed = [.. Enum.GetValues<RoadType>().OrderBy(t => Array.IndexOf([Highways, MainRoads, Streets, SmallRoads], Of(t).Group)).ThenBy(t => Of(t).Rank)];

    /// Whether how many lanes it has can be set, and what a number of them (LanesEach) is called: a road with a turning lane's are
    /// counted with it, both ways together, as they're spoken of.
    public bool LanesVary => Most > Fewest;
    public string LanesName(int each) => (Turn > 0.0 ? each * 2 + 1 : each).ToString(CultureInfo.InvariantCulture);
    public string LanesTitle => OneWay || Turn > 0.0 ? "Lanes" : "Lanes each way";

    public static RoadSection Of(RoadType type) => All[(int)type];

    /// A preset paved so wide from edge to edge (its own width, width none), each kept the first time it's wanted.
    public static RoadSection Of(RoadType type, double width) =>
        width > 0.0 ? SizedOnes.GetOrAdd((type, width), k => Of(k.Type).Sized(k.Width)) : Of(type);

    /// A preset paved so wide, and (one whose lanes can be set; none: its preset's) with so many lanes. (A ramp's one lane is wider than
    /// each of two.)
    public static RoadSection Of(RoadType type, double width, int lanes) =>
        lanes > 0 && Of(type).LanesVary
            ? Laned.GetOrAdd((type, lanes), k => Of(k.Type) is var p && Math.Clamp(k.Lanes, p.Fewest, p.Most) is var n
                ? p with { LanesEach = n, Lane = k.Type == RoadType.Ramp && n > 1 ? 3.66 : p.Lane } : p)
            : Of(type, width);

    /// The same, its edges as set.
    public static RoadSection Of(RoadType type, double width, int lanes, RoadEdges edges) =>
        edges == default ? Of(type, width, lanes) : EdgedOnes.GetOrAdd((type, width, lanes, edges), k => Of(k.Type, k.Width, k.Lanes).Edged(k.Edges));

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(RoadType Type, double Width, int Lanes, RoadEdges Edges), RoadSection> EdgedOnes = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(RoadType Type, double Width), RoadSection> SizedOnes = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(RoadType Type, int Lanes), RoadSection> Laned = new();

    /// How wide a driveway can be made (metres).
    public const double NarrowestDriveway = 2.4, WidestDriveway = 9.0;

    /// The presets a grade crossing's road can be: one carriageway (a divided road isn't crossed at grade).
    public static readonly RoadType[] Crossable = [.. Enum.GetValues<RoadType>().Where(t => !Of(t).Divided && !Of(t).OneWay)];

    /// The crossable preset nearest a width (a crossing saved before they had presets).
    public static RoadType CrossableNear(double width) => Crossable.Where(t => t <= RoadType.Driveway).MinBy(t => Math.Abs(Of(t).Width - width));

    /// The crossable preset for a road of a preset: itself, or a divided road's nearest undivided one (a 4-lane arterial).
    public static RoadType CrossableFor(RoadType type) => Of(type).Divided || Of(type).OneWay ? RoadType.Arterial : type;

    /// The preset for an OpenStreetMap road, as its kind (the Tiles window's: highways, major roads, collectors, local streets, service
    /// roads) and lanes have it: a highway a freeway (each carriageway's one way), or with two lanes and both ways a 2-lane highway; a major
    /// road or collector of four lanes or more a 4-lane arterial.
    public static RoadType FromOsm(TileWay way) => (way.Kind, way.Road?.Lanes, way.Road?.OneWay ?? false) switch
    {
        (0, <= 2, false) => RoadType.TwoLaneHighway,
        (0, _, _) => RoadType.Freeway,
        (1 or 2, >= 4, _) => RoadType.Arterial,
        (1, _, _) => RoadType.TwoLaneHighway,
        (2, _, _) => RoadType.Collector,
        (3, _, _) => RoadType.Local,
        _ => RoadType.Service,
    };
}

/// A place a road's laid through: an end, or where two or more pieces meet.
public sealed class RoadNode
{
    public int Id;
    public double X, Y, Z;
    public readonly List<RoadSegment> Segments = [];
}

/// Which sides of a road's piece have a guard rail along them (left and right as its part runs).
[Flags]
public enum GuardRails { None = 0, Left = 1, Right = 2, Both = 3 }

/// How a piece of road's built, together: its type, surface, centre line, width, lanes, way, (a one-way road's) whether a concrete
/// divider runs along its traffic's left edge, and what's set along its edges.
public readonly record struct PieceLook(RoadType Type, string Surface, CentreLine Centre, double Width, int Lanes, bool Against, bool Divider,
    RoadEdges Edges = default);

/// A piece of road: a straight or a curve from one node to another, of a type (its preset), a surface (Crossings.RoadSurfaces: Asphalt,
/// Concrete, Dirt), its centre line (its preset's at first) and its width (none: its preset's; a driveway's set by hand), and its
/// heights along it as graded (RoadNetwork.Regrade); filed in the tile its middle's in, saved in that tile's file.
public sealed class RoadSegment
{
    public int Id;
    public RoadNode From = null!, To = null!;
    public TrackPart Part = null!;
    public RoadType Type;
    public string Surface = "Asphalt";
    public CentreLine Centre;
    public double Width;

    /// Its lanes, where they can be set (none: its preset's); whether a one-way road's traffic runs against its part (from its To to its
    /// From), and whether it has a concrete divider along its traffic's left edge.
    public int Lanes;
    public bool Against, Divider;

    /// What's set along its edges: curbs, sidewalks, parking (none: its preset's).
    public RoadEdges Edges;

    /// Which of its sides has a guard rail along it (left and right as its part runs).
    public GuardRails Rails;

    public Tile Tile;

    public PieceLook Look
    {
        get => new(Type, Surface, Centre, Width, Lanes, Against, Divider, Edges);
        set => (Type, Surface, Centre, Width, Lanes, Against, Divider, Edges) = value;
    }

    /// Its cross-section: its preset's, as wide as it's set, with as many lanes as it's set.
    public RoadSection Section => RoadSection.Of(Type, Width, Lanes, Edges);

    /// Its heights at its stations (GradeRules.Roads' spacing) along its part, from its part's From (none: not graded yet, its nodes'
    /// joined straight till it is).
    public double[] Heights = [];
}

/// A change made to the roads, as one step to undo or redo: the pieces and nodes it added and took away, the pieces it changed (their
/// look, before and after), the nodes it moved (from where, to where), the pieces it graded again (their heights before and after), and
/// the surfaces it laid, took away and changed (their outlines and surfaces, and the tiles they're filed in, before and after).
public sealed class RoadChange
{
    public readonly List<RoadSegment> Added = [], Removed = [];
    public readonly List<RoadNode> AddedNodes = [], RemovedNodes = [];
    public readonly Dictionary<RoadSegment, (PieceLook Before, PieceLook After)> Changed = [];
    public readonly Dictionary<RoadSegment, (GuardRails Before, GuardRails After)> Railed = [];
    public readonly Dictionary<RoadNode, ((double X, double Y, double Z) Before, (double X, double Y, double Z) After)> Moved = [];
    public readonly Dictionary<RoadSegment, (double[] Before, double[] After)> Regraded = [];
    public readonly List<RoadArea> AddedAreas = [], RemovedAreas = [];
    public readonly Dictionary<RoadArea, ((AreaLook Look, Tile Tile) Before, (AreaLook Look, Tile Tile) After)> ChangedAreas = [];

    public bool Empty => Added.Count == 0 && Removed.Count == 0 && AddedNodes.Count == 0 && RemovedNodes.Count == 0 && Changed.Count == 0 && Railed.Count == 0 && Moved.Count == 0 &&
                         Regraded.Count == 0 && AddedAreas.Count == 0 && RemovedAreas.Count == 0 && ChangedAreas.Count == 0;

    /// The tiles whose files it touches.
    public HashSet<Tile> Tiles() =>
    [
        .. Added.Concat(Removed).Concat(Changed.Keys).Concat(Railed.Keys).Concat(Regraded.Keys).Concat(Moved.Keys.SelectMany(n => n.Segments)).Select(s => s.Tile),
        .. AddedAreas.Concat(RemovedAreas).Select(a => a.Tile), .. ChangedAreas.Values.SelectMany(c => (Tile[])[c.Before.Tile, c.After.Tile]),
    ];
}

/// The route's roads: nodes and the pieces between them, each piece in one tile (its middle's), saved a file a tile:
///
///   <RoadDatabase Tile="Tile_+0500_+0217">
///     <Node Id="1" Position="1834512.204 31.250 512334.870" />      (east, height, north: the projection's metres)
///     <Segment Id="4" From="1" To="2" Type="Local" Surface="Asphalt" Heights="31.250 31.410 …" />   (its heights as laid)
///     <Segment Id="5" From="2" To="3" MidPoint="1834600.0 512400.0" Type="Dirt" Surface="Dirt" Heights="…" />   (a curve, through its middle)
///     (GuardRail="Left", "Right" or "Both": a guard rail along that side of it, as its part runs; Lanes, Against and Divider: PieceLook's; Curbs, Sidewalk, Strip,
///     Parking, PavedMedian and Condition: RoadEdges'; an Area's Condition too)
///     <Area Id="2" Surface="Concrete" Corners="1834512.2 31.25 512334.8 …">   (a surface: its corners round it, east, height, north)
///       <Bays A="1834515.0 512330.0" B="1834560.0 512330.0" Angle="90" Double="true" Left="true" Width="2.74" Depth="5.49" />
///     </Area>
///   </RoadDatabase>
///
/// in each region's Roads folder (beside its Track folder), every node a tile's pieces reach written in its file; the next ids in
/// Roads/NextIds.xml under the route. Streamed as the track is (Stream): the tiles round the camera read on the tile streamer and taken in
/// a frame later, those well past them let go but where something still holds them; a tile wanted at once (an edit's) read there and then
/// (EnsureLoaded).
public sealed partial class RoadNetwork(string routeFolder, Regions regions)
{
    private const string FolderName = "Roads";

    private readonly Dictionary<int, RoadNode> _nodes = [];
    private readonly Dictionary<int, RoadSegment> _segments = [];
    private readonly Dictionary<Tile, HashSet<RoadSegment>> _tileSegments = [];
    private readonly Dictionary<Tile, string> _files = [];
    private readonly HashSet<Tile> _loaded = [], _unreadable = [], _loading = [];
    private int _nextNodeId = 1, _nextSegmentId = 1;
    private RoadChange? _change;
    private Task _io = Task.CompletedTask;

    /// The streamer reading tiles, once there is one; the tiles read on it waiting to be taken in; where the tiles were last chosen
    /// round (and how far); the tiles with writes not finished yet, and how many.
    private TileStreamer? _streamer;
    private readonly ConcurrentQueue<(Tile Tile, TileRoads? Read)> _read = new();
    private (Tile Tile, int Reach)? _streamedAt;
    private readonly ConcurrentDictionary<Tile, int> _writing = [];

    /// What a tile's file holds, read: its nodes (the route's metres), its pieces (their nodes' ids, the middle a curve runs through,
    /// its type, surface, centre line and heights), and its surfaces (their corners and surface).
    private sealed record TileRoads(List<(int Id, double X, double Y, double Z)> Nodes,
        List<(int Id, int From, int To, (double X, double Z)? Mid, PieceLook Look, double[] Heights, GuardRails Rails)> Segments,
        List<(int Id, AreaLook Look, int Building)> Areas);

    /// Counts up whenever the roads change.
    public int Version { get; private set; }

    /// The tiles each change touches, for what's made from the roads to make again only round them.
    public ChangedTiles Changed { get; } = new();

    /// The tiles a node's in: where it is, and where its pieces are filed.
    private void TouchNode(RoadNode node)
    {
        Changed.Touch(Tiles.Under((node.X, node.Z)));
        foreach (var segment in node.Segments)
            Changed.Touch(segment.Tile);
    }

    public IReadOnlyDictionary<int, RoadNode> Nodes => _nodes;
    public IReadOnlyDictionary<int, RoadSegment> Segments => _segments;
    public IReadOnlyDictionary<Tile, HashSet<RoadSegment>> TileSegments => _tileSegments;

    private string IdsFile => Path.Combine(routeFolder, FolderName, "NextIds.xml");

    private static double Squared((double X, double Z) p, RoadNode n) => (p.X - n.X) * (p.X - n.X) + (p.Z - n.Z) * (p.Z - n.Z);

    private string FileOf(Tile tile) => Path.Combine(routeFolder, regions.FolderOf(regions.OfTile(tile)), FolderName, TileFiles.NameOf(tile) + ".xml");

    /// Every tile with a file found, and the next ids read.
    public void Open()
    {
        foreach (var region in regions.Names)
        {
            var folder = Path.Combine(routeFolder, regions.FolderOf(region), FolderName);
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "Tile_*.xml"))
                if (TileFiles.TileOfName(Path.GetFileNameWithoutExtension(file)) is { } tile)
                    _files[tile] = file;
        }

        if (File.Exists(IdsFile))
        {
            var root = XDocument.Load(IdsFile).Root!;
            (_nextNodeId, _nextSegmentId, _nextAreaId) = ((int?)root.Attribute("NextNode") ?? 1, (int?)root.Attribute("NextSegment") ?? 1,
                (int?)root.Attribute("NextArea") ?? 1);
        }
    }

    /// Tiles read on the world's tile streamer from now on (null: one after another, alone).
    public void UseStreamer(TileStreamer? streamer)
    {
        _streamer = streamer;
        _loading.Clear();
        _streamedAt = null;
    }

    /// Whether the tiles round a place have been chosen to be read (Stream's been called), and how many are still being read.
    public bool Streamed => _streamedAt is not null;
    public int Reading => _loading.Count;

    /// Once a frame: tiles read in the background taken in; and when the place streamed round has moved into another tile (or the reach
    /// has changed), the tiles within reach of it with files read, and tiles well past it let go unless held (or being written).
    public void Stream(Tile centre, int reach, Func<HashSet<Tile>> held)
    {
        while (_read.TryDequeue(out var done))
        {
            _loading.Remove(done.Tile);
            if (done.Read is null)
                _unreadable.Add(done.Tile);
            else if (_loaded.Add(done.Tile))
                TakeIn(done.Tile, done.Read);
        }

        if (_streamedAt == (centre, reach))
            return;
        _streamedAt = (centre, reach);
        for (var dj = -reach; dj <= reach; dj++)
            for (var di = -reach; di <= reach; di++)
            {
                var tile = new Tile(centre.I + di, centre.J + dj);
                if (_loaded.Contains(tile) || _loading.Contains(tile) || _unreadable.Contains(tile) || !_files.TryGetValue(tile, out var file))
                    continue;
                _loading.Add(tile);
                void Read()
                {
                    try
                    {
                        _read.Enqueue((tile, ReadTile(file)));
                    }
                    catch (Exception e) when (e is IOException or System.Xml.XmlException or FormatException or NullReferenceException)
                    {
                        RailWerkz.Core.Logging.Log.Warn($"Roads: {TileFiles.NameOf(tile)}: {e.Message}");
                        _read.Enqueue((tile, null));
                    }
                }

                if (_streamer is { } streamer)
                    streamer.Enqueue(tile, TrackNetwork.Band, Read);
                else
                    _io = _io.ContinueWith(_ => Read(), TaskScheduler.Default);
            }

        var keep = held();
        foreach (var tile in _loaded.Where(t => Math.Max(Math.Abs(t.I - centre.I), Math.Abs(t.J - centre.J)) > reach + 2).ToList())
            if (!keep.Contains(tile) && !_writing.ContainsKey(tile))
                LetGo(tile);
    }

    /// A tile's roads read now, if it has a file and they aren't already (its own writes finished first: a tile written is held till
    /// they're done, so one that isn't held has none).
    public void EnsureLoaded(Tile tile)
    {
        if (_loaded.Contains(tile) || !_files.TryGetValue(tile, out var file) || _unreadable.Contains(tile))
            return;
        if (_writing.ContainsKey(tile))
            try
            {
                _io.Wait();
            }
            catch (AggregateException)
            {
            }

        _loaded.Add(tile);
        try
        {
            TakeIn(tile, ReadTile(file));
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or FormatException or NullReferenceException)
        {
            RailWerkz.Core.Logging.Log.Warn($"Roads: {TileFiles.NameOf(tile)}: {e.Message}");
            _unreadable.Add(tile);
        }
    }

    /// A tile's file read (any thread).
    private static TileRoads ReadTile(string file)
    {
        var c = CultureInfo.InvariantCulture;
        var root = XDocument.Load(file).Root!;
        var nodes = new List<(int, double, double, double)>();
        foreach (var e in root.Elements("Node"))
        {
            var p = ((string)e.Attribute("Position")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
            nodes.Add(((int)e.Attribute("Id")!, p[0], p[1], -p[2]));
        }

        RoadCondition Condition(XElement e) => Enum.TryParse<RoadCondition>((string?)e.Attribute("Condition"), out var condition) ? condition : RoadCondition.Usual;
        var segments = new List<(int, int, int, (double, double)?, PieceLook, double[], GuardRails)>();
        foreach (var e in root.Elements("Segment"))
        {
            (double, double)? mid = (string?)e.Attribute("MidPoint") is { } text && text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray() is { } m
                ? (m[0], -m[1]) : null;
            var type = Enum.TryParse<RoadType>((string?)e.Attribute("Type"), out var t) ? t : RoadType.Local;
            RoadSides? Sides(string name) => Enum.TryParse<RoadSides>((string?)e.Attribute(name), out var sides) ? sides : null;
            segments.Add(((int)e.Attribute("Id")!, (int)e.Attribute("From")!, (int)e.Attribute("To")!, mid, new PieceLook(type, (string?)e.Attribute("Surface") ?? "Asphalt",
                Enum.TryParse<CentreLine>((string?)e.Attribute("Centre"), out var centre) ? centre : RoadSection.Of(type).Centre,
                (double?)e.Attribute("Width") ?? 0.0, (int?)e.Attribute("Lanes") ?? 0, (bool?)e.Attribute("Against") ?? false,
                (bool?)e.Attribute("Divider") ?? false,
                new RoadEdges((bool?)e.Attribute("Curbs"), Sides("Sidewalk"), (bool?)e.Attribute("Strip"), Sides("Parking"), (bool?)e.Attribute("PavedMedian") ?? false, Condition(e))),
                (string?)e.Attribute("Heights") is { } heights ? [.. heights.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c))] : [],
                Enum.TryParse<GuardRails>((string?)e.Attribute("GuardRail"), out var rails) ? rails : GuardRails.None));
        }

        var areas = new List<(int, AreaLook, int)>();
        (double, double) Place(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, c)).ToArray() is var p
            ? (p[0], -p[1]) : default;
        foreach (var e in root.Elements("Area"))
        {
            var v = ((string)e.Attribute("Corners")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, c)).ToArray();
            var bays = e.Elements("Bays").Select(b => new BayRow(Place((string)b.Attribute("A")!), Place((string)b.Attribute("B")!),
                (int?)b.Attribute("Angle") ?? 90, (bool?)b.Attribute("Double") ?? false, (bool?)b.Attribute("Left") ?? true,
                (double?)b.Attribute("Width") ?? BayRow.UsualWidth, (double?)b.Attribute("Depth") ?? BayRow.UsualDepth)).ToArray();
            areas.Add(((int)e.Attribute("Id")!, new AreaLook([.. Enumerable.Range(0, v.Length / 3).Select(k => (v[k * 3], v[k * 3 + 1], -v[k * 3 + 2]))],
                (string?)e.Attribute("Surface") ?? "Asphalt", bays, Condition(e)), (int?)e.Attribute("Building") ?? 0));
        }

        return new TileRoads(nodes, segments, areas);
    }

    /// A tile's file, read, taken in: its nodes (one node however many tiles' files it's in) and its pieces.
    private void TakeIn(Tile tile, TileRoads read)
    {
        foreach (var (id, x, y, z) in read.Nodes)
            if (!_nodes.ContainsKey(id))
                _nodes[id] = new RoadNode { Id = id, X = x, Y = y, Z = z };
        foreach (var (id, fromId, toId, mid, look, heights, rails) in read.Segments)
        {
            if (_segments.ContainsKey(id) || !_nodes.TryGetValue(fromId, out var from) || !_nodes.TryGetValue(toId, out var to))
                continue;
            var part = mid is { } m ? TrackPart.Through((from.X, from.Z), m, (to.X, to.Z)) : TrackPart.Straight((from.X, from.Z), (to.X, to.Z));
            Attach(new RoadSegment
            {
                Id = id, From = from, To = to, Part = part, Look = look, Tile = tile,
                Heights = heights, Rails = rails,
            });
        }

        foreach (var (id, look, building) in read.Areas)
            if (!_areas.ContainsKey(id) && look.Corners.Length >= 3)
                AttachArea(new RoadArea { Id = id, Look = look, Tile = tile, Building = building });
    }

    /// A tile let go: its pieces, any node left with none, and its surfaces.
    private void LetGo(Tile tile)
    {
        if (_tileAreas.TryGetValue(tile, out var areas))
            foreach (var area in areas.ToList())
                DetachArea(area);
        _tileAreas.Remove(tile);
        if (_tileSegments.TryGetValue(tile, out var segments))
            foreach (var segment in segments.ToList())
            {
                Detach(segment);
                foreach (var end in (ReadOnlySpan<RoadNode>)[segment.From, segment.To])
                    if (end.Segments.Count == 0)
                        _nodes.Remove(end.Id);
            }

        _tileSegments.Remove(tile);
        _loaded.Remove(tile);
    }

    /// The pieces filed in a tile (read first if it wasn't).
    public IReadOnlyCollection<RoadSegment> SegmentsIn(Tile tile)
    {
        EnsureLoaded(tile);
        return _tileSegments.TryGetValue(tile, out var segments) ? segments : [];
    }

    /// The pieces in the tiles round a place (read first where they weren't) that come within so far of it.
    public List<RoadSegment> SegmentsNear((double X, double Z) at, double reach)
    {
        var tile = Tiles.Under(at);
        var near = new List<RoadSegment>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                EnsureLoaded(round);
                if (_tileSegments.TryGetValue(round, out var segments))
                    near.AddRange(segments.Where(s => s.Part.DistanceTo(at) < reach));
            }

        return near;
    }

    /// The node within so far of a place, nearest it, if there's one.
    public RoadNode? NodeAt((double X, double Z) at, double reach) =>
        SegmentsNear(at, reach).SelectMany(s => (RoadNode[])[s.From, s.To]).Distinct()
            .Where(n => Squared(at, n) <= reach * reach).MinBy(n => Squared(at, n));

    /// The road on from a place on a piece, one way or the other (forward: toward its part's To): each piece's part from there, turned
    /// to run the way walked, on through the nodes with two pieces, to the next junction or end; with its piece.
    public static IEnumerable<(RoadSegment Segment, TrackPart Part)> Walk(RoadSegment segment, double t, bool forward)
    {
        yield return (segment, forward ? segment.Part.Between(t, 1.0) : segment.Part.Between(0.0, t).Reversed());
        var (first, last) = EndsOf(segment);
        var (node, current) = (forward ? last : first, segment);
        var seen = new HashSet<RoadSegment> { segment };
        while (node.Segments.Count == 2)
        {
            var next = node.Segments[0] == current ? node.Segments[1] : node.Segments[0];
            if (!seen.Add(next))
                yield break;
            var (from, to) = EndsOf(next);
            yield return (next, from == node ? next.Part : next.Part.Reversed());
            (node, current) = (from == node ? to : from, next);
        }
    }

    /// The road on from a node: its pieces, each on through the nodes with two pieces, to the next junction or end.
    public List<RoadSegment> ChainFrom(RoadNode node)
    {
        var chain = new List<RoadSegment>();
        var seen = new HashSet<RoadSegment>();
        foreach (var first in node.Segments)
        {
            var (segment, at) = (first, node);
            while (seen.Add(segment))
            {
                chain.Add(segment);
                at = segment.From == at ? segment.To : segment.From;
                if (at.Segments.Count != 2)
                    break;
                segment = at.Segments[0] == segment ? at.Segments[1] : at.Segments[0];
            }
        }

        return chain;
    }

    // --- Changing the roads. ---

    /// A change begun: what's added, taken away and changed from now on is kept in it.
    public void Begin() => _change = new RoadChange();

    /// The change finished and the tiles it touched saved; the change, or null if it changed nothing.
    public RoadChange? End()
    {
        var change = _change;
        _change = null;
        if (change is null || change.Empty)
            return null;
        Save(change.Tiles());
        return change;
    }

    public RoadNode NewNode(double x, double y, double z)
    {
        var node = new RoadNode { Id = _nextNodeId++, X = x, Y = y, Z = z };
        _nodes[node.Id] = node;
        _change?.AddedNodes.Add(node);
        Version++;
        return node;
    }

    /// A piece laid from one node to another along a part, of a type and surface (graded once the change is: Regrade), as part of the
    /// change being made.
    public RoadSegment AddSegment(RoadNode from, RoadNode to, TrackPart part, RoadType type, string surface)
    {
        var segment = new RoadSegment
        {
            Id = _nextSegmentId++, From = from, To = to, Part = part, Type = type, Surface = surface, Centre = RoadSection.Of(type).Centre,
            Tile = Tiles.Under(part.At(0.5)),
        };
        EnsureLoaded(segment.Tile);
        Attach(segment);
        _change?.Added.Add(segment);
        return segment;
    }

    /// A piece taken away (and either node left with nothing), as part of the change being made.
    public void RemoveSegment(RoadSegment segment)
    {
        Detach(segment);
        if (_change is { } change && !change.Added.Remove(segment))
            change.Removed.Add(segment);
        foreach (var node in (ReadOnlySpan<RoadNode>)[segment.From, segment.To])
            if (node.Segments.Count == 0 && _nodes.Remove(node.Id) && _change is { } c && !c.AddedNodes.Remove(node))
                c.RemovedNodes.Add(node);
    }

    /// A piece laid again along a new part between the same nodes (its look kept), as part of the change being made: the new piece, in
    /// its place.
    public RoadSegment Reshape(RoadSegment segment, TrackPart part)
    {
        Detach(segment);
        if (_change is { } change && !change.Added.Remove(segment))
            change.Removed.Add(segment);
        var reshaped = AddSegment(segment.From, segment.To, part, segment.Type, segment.Surface);
        (reshaped.Look, reshaped.Rails) = (segment.Look, segment.Rails);
        return reshaped;
    }

    /// A piece cut in two a share of the way along its part, as part of the change being made: a new node there (at the piece's height
    /// there), the two pieces either side of it in its look, each with its heights as the piece had them; the new node.
    public RoadNode Split(RoadSegment segment, double t)
    {
        var heights = HeightsFor(segment);
        var at = segment.Part.At(t);
        var node = NewNode(at.X, Interpolate(heights, t), at.Z);
        var (first, last) = EndsOf(segment);
        Detach(segment);
        if (_change is { } change && !change.Added.Remove(segment))
            change.Removed.Add(segment);
        foreach (var (from, to, t0, t1) in (ReadOnlySpan<(RoadNode, RoadNode, double, double)>)[(first, node, 0.0, t), (node, last, t, 1.0)])
        {
            var part = segment.Part.Between(t0, t1);
            var piece = AddSegment(from, to, part, segment.Type, segment.Surface);
            (piece.Look, piece.Rails) = (segment.Look, segment.Rails);
            var n = GradeRules.Roads.Intervals(part.Length);
            piece.Heights = [.. Enumerable.Range(0, n + 1).Select(k => Interpolate(heights, t0 + (t1 - t0) * k / n))];
        }

        return node;
    }

    /// A node moved, as part of the change being made.
    public void MoveNode(RoadNode node, double x, double y, double z)
    {
        if (_change is { } change)
            change.Moved[node] = (change.Moved.TryGetValue(node, out var known) ? known.Before : (node.X, node.Y, node.Z), (x, y, z));
        TouchNode(node);
        (node.X, node.Y, node.Z) = (x, y, z);
        TouchNode(node);
        Version++;
    }

    /// A piece's look changed, as part of the change being made: its type, its surface, its centre line, its width, its lanes, its way,
    /// its divider and its edges (any not given: its own kept while its type is, its new type's otherwise, but its condition, kept).
    public void SetLook(RoadSegment segment, RoadType type, string surface, CentreLine? centre = null, double? width = null, int? lanes = null,
        bool? against = null, bool? divider = null, RoadEdges? edges = null)
    {
        var same = type == segment.Type;
        var look = new PieceLook(type, surface, centre ?? (same ? segment.Centre : RoadSection.Of(type).Centre), width ?? (same ? segment.Width : 0.0),
            lanes ?? (same ? segment.Lanes : 0), against ?? (same && segment.Against), divider ?? (same && segment.Divider),
            edges ?? (same ? segment.Edges : new RoadEdges(Condition: segment.Edges.Condition)));
        if (segment.Look == look)
            return;
        if (_change is { } change)
            change.Changed[segment] = (change.Changed.TryGetValue(segment, out var known) ? known.Before : segment.Look, look);
        segment.Look = look;
        Changed.Touch(segment.Tile);
        Version++;
    }

    /// A piece's guard rails changed, as part of the change being made.
    public void SetRails(RoadSegment segment, GuardRails rails)
    {
        if (segment.Rails == rails)
            return;
        if (_change is { } change)
            change.Railed[segment] = (change.Railed.TryGetValue(segment, out var known) ? known.Before : segment.Rails, rails);
        segment.Rails = rails;
        Changed.Touch(segment.Tile);
        Version++;
    }

    /// Parts one after another laid as pieces of a type and surface: from a node (or a new one where the first starts), through a new
    /// node between each, to a node (or a new one where the last ends), new nodes at the height given. The pieces laid, in order.
    public List<RoadSegment> LayChain(Func<double, double, double> heightAt, List<TrackPart> parts, RoadNode? from, RoadNode? to, RoadType type, string surface)
    {
        var laid = new List<RoadSegment>();
        var at = from ?? NewNode(parts[0].From.X, heightAt(parts[0].From.X, parts[0].From.Z), parts[0].From.Z);
        for (var k = 0; k < parts.Count; k++)
        {
            var end = parts[k].To;
            var next = k == parts.Count - 1 && to is not null ? to : NewNode(end.X, heightAt(end.X, end.Z), end.Z);
            laid.Add(AddSegment(at, next, parts[k], type, surface));
            at = next;
        }

        return laid;
    }

    /// A change put back as it was, and the tiles it touched saved.
    public void Undo(RoadChange change)
    {
        foreach (var (segment, (before, _)) in change.Changed)
            segment.Look = before;
        foreach (var (segment, (before, _)) in change.Railed)
            segment.Rails = before;
        foreach (var (node, (before, _)) in change.Moved)
            (node.X, node.Y, node.Z) = before;
        foreach (var (segment, (before, _)) in change.Regraded)
            segment.Heights = before;
        foreach (var segment in change.Added)
            Detach(segment);
        foreach (var node in change.AddedNodes)
            _nodes.Remove(node.Id);
        foreach (var node in change.RemovedNodes)
            _nodes[node.Id] = node;
        foreach (var segment in change.Removed)
            Attach(segment);
        foreach (var area in change.AddedAreas)
            DetachArea(area);
        foreach (var area in change.RemovedAreas)
            AttachArea(area);
        foreach (var (area, (before, _)) in change.ChangedAreas)
            Refile(area, before.Look, before.Tile);
        Version++;
        TouchChange(change);
        Save(change.Tiles());
    }

    /// A change undone made again, and the tiles it touched saved.
    public void Redo(RoadChange change)
    {
        foreach (var segment in change.Removed)
            Detach(segment);
        foreach (var node in change.RemovedNodes)
            _nodes.Remove(node.Id);
        foreach (var node in change.AddedNodes)
            _nodes[node.Id] = node;
        foreach (var segment in change.Added)
            Attach(segment);
        foreach (var (segment, (_, after)) in change.Changed)
            segment.Look = after;
        foreach (var (segment, (_, after)) in change.Railed)
            segment.Rails = after;
        foreach (var (node, (_, after)) in change.Moved)
            (node.X, node.Y, node.Z) = after;
        foreach (var (segment, (_, after)) in change.Regraded)
            segment.Heights = after;
        foreach (var area in change.RemovedAreas)
            DetachArea(area);
        foreach (var area in change.AddedAreas)
            AttachArea(area);
        foreach (var (area, (_, after)) in change.ChangedAreas)
            Refile(area, after.Look, after.Tile);
        Version++;
        TouchChange(change);
        Save(change.Tiles());
    }

    /// The tiles a change undone or made again touches: its files', and where the nodes it moved are.
    private void TouchChange(RoadChange change)
    {
        Changed.Touch(change.Tiles());
        foreach (var node in change.Moved.Keys)
            TouchNode(node);
    }

    private void Attach(RoadSegment segment)
    {
        Changed.Touch(segment.Tile);
        _segments[segment.Id] = segment;
        segment.From.Segments.Add(segment);
        segment.To.Segments.Add(segment);
        if (!_tileSegments.TryGetValue(segment.Tile, out var set))
            _tileSegments[segment.Tile] = set = [];
        set.Add(segment);
        Version++;
    }

    private void Detach(RoadSegment segment)
    {
        Changed.Touch(segment.Tile);
        _segments.Remove(segment.Id);
        segment.From.Segments.Remove(segment);
        segment.To.Segments.Remove(segment);
        if (_tileSegments.TryGetValue(segment.Tile, out var set))
            set.Remove(segment);
        Version++;
    }

    // --- Saving. ---

    /// The tiles given written again (in the background, one after another), and the next ids.
    private void Save(IEnumerable<Tile> tiles)
    {
        var c = CultureInfo.InvariantCulture;
        foreach (var tile in tiles)
        {
            var segments = _tileSegments.TryGetValue(tile, out var set) ? set.OrderBy(s => s.Id).ToList() : [];
            var file = FileOf(tile);
            var text = new StringBuilder();
            text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
            text.Append(c, $"<RoadDatabase Tile=\"{TileFiles.NameOf(tile)}\">\r\n");
            foreach (var n in segments.SelectMany(s => (RoadNode[])[s.From, s.To]).Distinct().OrderBy(n => n.Id))
                text.Append(c, $"  <Node Id=\"{n.Id}\" Position=\"{n.X:0.000} {n.Y:0.000} {-n.Z:0.000}\" />\r\n");
            foreach (var s in segments)
            {
                text.Append(c, $"  <Segment Id=\"{s.Id}\" From=\"{s.From.Id}\" To=\"{s.To.Id}\"");
                if (s.Part.Curve)
                {
                    var m = s.Part.At(0.5);
                    text.Append(c, $" MidPoint=\"{m.X:0.000} {-m.Z:0.000}\"");
                }

                text.Append(c, $" Type=\"{s.Type}\" Surface=\"{System.Security.SecurityElement.Escape(s.Surface)}\" Centre=\"{s.Centre}\"");
                if (s.Width > 0.0)
                    text.Append(c, $" Width=\"{s.Width:0.00}\"");
                if (s.Lanes > 0)
                    text.Append(c, $" Lanes=\"{s.Lanes}\"");
                if (s.Against)
                    text.Append(" Against=\"true\"");
                if (s.Divider)
                    text.Append(" Divider=\"true\"");
                if (s.Edges.Curbs is { } curbs)
                    text.Append(curbs ? " Curbs=\"true\"" : " Curbs=\"false\"");
                if (s.Edges.Walk is { } walk)
                    text.Append($" Sidewalk=\"{walk}\"");
                if (s.Edges.Strip is { } strip)
                    text.Append(strip ? " Strip=\"true\"" : " Strip=\"false\"");
                if (s.Edges.Parking is { } parking)
                    text.Append($" Parking=\"{parking}\"");
                if (s.Edges.Paved)
                    text.Append(" PavedMedian=\"true\"");
                if (s.Edges.Condition != RoadCondition.Usual)
                    text.Append($" Condition=\"{s.Edges.Condition}\"");
                if (s.Rails != GuardRails.None)
                    text.Append($" GuardRail=\"{s.Rails}\"");
                if (s.Heights.Length > 1)
                    text.Append(c, $" Heights=\"{string.Join(' ', s.Heights.Select(h => h.ToString("0.000", c)))}\"");
                text.Append(" />\r\n");
            }

            foreach (var a in _tileAreas.TryGetValue(tile, out var areas) ? areas.OrderBy(a => a.Id) : Enumerable.Empty<RoadArea>())
            {
                text.Append(c, $"  <Area Id=\"{a.Id}\" Surface=\"{System.Security.SecurityElement.Escape(a.Surface)}\" Corners=\"{string.Join(' ', a.Corners.Select(p => string.Create(c, $"{p.X:0.000} {p.Y:0.000} {-p.Z:0.000}")))}\"");
                if (a.Building != 0)
                    text.Append(c, $" Building=\"{a.Building}\"");
                if (a.Look.Condition != RoadCondition.Usual)
                    text.Append($" Condition=\"{a.Look.Condition}\"");
                if (a.Bays.Length == 0)
                {
                    text.Append(" />\r\n");
                    continue;
                }

                text.Append(">\r\n");
                foreach (var r in a.Bays)
                    text.Append(c, $"    <Bays A=\"{r.A.X:0.000} {-r.A.Z:0.000}\" B=\"{r.B.X:0.000} {-r.B.Z:0.000}\" Angle=\"{r.Angle}\" Double=\"{(r.Double ? "true" : "false")}\" Left=\"{(r.Left ? "true" : "false")}\" Width=\"{r.Width:0.00}\" Depth=\"{r.Depth:0.00}\" />\r\n");
                text.Append("  </Area>\r\n");
            }
            text.Append("</RoadDatabase>\r\n");
            _files[tile] = file;
            _loaded.Add(tile);
            _writing.AddOrUpdate(tile, 1, (_, n) => n + 1);
            Write(file, text.ToString(), tile);
        }

        Write(IdsFile, string.Create(c, $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<NextIds NextNode=\"{_nextNodeId}\" NextSegment=\"{_nextSegmentId}\" NextArea=\"{_nextAreaId}\" />\r\n"));
    }

    /// A file written in the background (after what's written before it); the tile it's for, if it's one, marked written when it's done.
    private void Write(string file, string content, Tile? tile = null) =>
        _io = _io.ContinueWith(previous =>
        {
            try
            {
                Files.ReplaceText(file, content);
            }
            finally
            {
                if (tile is { } t && _writing.AddOrUpdate(t, 0, (_, n) => n - 1) <= 0)
                    _writing.TryRemove(t, out _);
            }
        }, TaskScheduler.Default);
}
