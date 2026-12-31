using Brutal.Numerics;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// A placed vehicle as the game draws it, with no window (OffScreen): stood in the auto ramp's lot on the real route's land (only read), the hi-rail
/// truck two stalls over to compare with; pictures of it from round it, near and far, by day, in low sun and at night.
public static class VehicleLook
{
    public const string Name = "vehicle-look";
    private const string Lot = "rw_auto_ramp", Beside = "rw_prop_hirail_truck";
    private const double X = 1055218.44, Z = -436530.53, Heading = 192.56, Place = 9.0;

    /// Where from, in the vehicle's own metres (right of it, ahead of it, up), what at, and the hour.
    private static readonly (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] Views =
    [
        ("front", 4.6, 7.2, 1.8, 0, 0.2, 0.9, 11f), ("rear", 4.8, -7.4, 2.0, 0, -0.2, 0.9, 15f), ("lamp", 2.6, 4.6, 1.35, 0.75, 2.4, 0.95, 11f), ("other-lamp", -2.6, 4.6, 1.35, -0.75, 2.4, 0.95, 11f),
        ("tail", 2.4, -5.0, 1.3, 0.7, -2.9, 0.95, 15f), ("side", 7.5, 0, 1.6, 0, 0, 0.95, 15f), ("pair", 1.5, 13.0, 2.6, -3.2, 0, 0.9, 11f), ("low-sun", 5.2, 7.0, 1.6, 0, 0.2, 0.9, 19.8f), ("night", 4.6, 7.2, 1.8, 0, 0.2, 0.9, 23f),
        ("far", 26, 34, 6, 0, 0, 1, 14f),
    ];

    private static readonly (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] NightShots =
    [
        ("4k-1", 4.0, 13.0, 1.1, 1.0, 0, 1.9, 23f), ("4k-2", 4.2, 8.2, 1.1, -0.95, 0, 1.6, 23f),
    ];

    /// The track materials ("track"), stood in the lot together: each one's model and its place (right, ahead), and what they're looked at from.
    private static (string Model, double Right, double Ahead)[] Track =
    [
        ("rw_prop_switch_panel", 0, 0), ("rw_prop_rail_stack", 0, -5.5), ("rw_prop_ballast_pile", 10.5, -2), ("rw_prop_tie_heap", -9.5, -1), ("rw_prop_tie_plates", 7.6, 4.2), ("rw_prop_spike_kegs", 5.6, 4.6),
        ("rw_prop_tie_bundle", -20, 6), ("rw_prop_tie_bundle Ties:New16", -23.5, 6), ("rw_prop_tie_bundle Ties:NewDouble", -27, 6), ("rw_prop_tie_bundle Ties:Used", -20, 0), ("rw_prop_tie_bundle Ties:UsedPart", -23.5, 0), ("rw_prop_tie_bundle Ties:Loose", -27.5, 0),
        ("rw_prop_tie_heap Heap:Stacked", -34, 6), ("rw_prop_tie_heap Heap:Thrown", -39.5, 6), ("rw_prop_tie_heap Heap:Few", -34, 0), ("rw_prop_tie_heap Heap:One", -39.5, 0.5),
    ];

    private static (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] TrackViews =
    [
        ("all", 5.5, 15.5, 5.5, 0.8, -1.5, 0.2, 15f), ("kegs", 6.6, 6.9, 1.6, 6.3, 4.4, 0.3, 15f), ("panel", 3.6, 3.2, 1.7, -1.0, 0, 0.4, 15f), ("rails", 7.6, -2.6, 1.5, 4.6, -5.4, 0.45, 15f), ("ties", -6.0, 3.6, 1.8, -9.5, -1, 0.6, 15f), ("plates", 8.9, 6.0, 1.15, 7.6, 4.2, 0.25, 15f), ("kegs-near", 6.1, 6.2, 1.1, 5.6, 4.6, 0.35, 15f), ("panel-near", 1.2, 2.6, 1.3, 0.2, 0.6, 0.4, 15f), ("frog", -2.2, 1.2, 1.4, -0.2, -0.2, 0.45, 15f),
        ("bundles-new", -20.5, 12.5, 2.2, -23.5, 6, 0.7, 15f), ("bundles-used", -20.5, 5.0, 2.0, -23.5, 0, 0.5, 15f), ("bundle-near", -18.0, 8.3, 1.3, -20, 6, 0.6, 15f), ("used-near", -18.0, 2.4, 1.3, -20, 0, 0.6, 15f), ("loose", -29.6, 3.2, 1.6, -27.5, 0, 0.5, 15f),
        ("heaps", -33, 13, 2.4, -36.8, 5, 0.5, 15f), ("few", -33, 5.0, 1.8, -36, 0, 0.2, 15f), ("one", -39, 2.6, 1.1, -39.5, 0.5, 0.1, 15f), ("ballast", 7.6, 3.4, 1.8, 10.3, -2, 0.7, 15f),
        ("all-low-sun", -9, 13.5, 3.0, 0, -1, 0.3, 19.6f), ("all-far", 30, 60, 9, 0, 0, 0, 14f),
    ];

    /// The water tower ("tower"), two towns' stood a way apart, and what they're looked at from.
    private const string Tower = "rw_prop_water_tower";

    private static readonly (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] TowerViews =
    [
        ("whole", 14, 105, 3, 0, 0, 25, 11f), ("two", 75, 130, 9, 25, 0, 21, 15f), ("name", 8, 62, 30, 0, 0, 37, 11f), ("under", 3, 17, 1.8, 0, 0, 26, 15f), ("roof", 22, 22, 52, 0, 0, 41, 14f), ("foot", 12, 13, 2, 5, 5, 1.6, 15f),
        ("lens", 0.9, 1.5, 46.0, 0, 0, 45.5, 15f), ("lens-night", 0.9, 1.5, 46.0, 0, 0, 45.5, 23f),
        ("walkway", -14, 16, 38.5, -4, 6, 36.5, 15f), ("low-sun", -60, 90, 4, 0, 0, 23, 19.8f), ("night", 20, 100, 3, 0, 0, 27, 23f), ("night-roof", 14, 16, 47, 0, 0, 44, 23f), ("night-far", 180, 420, 5, 0, 0, 30, 23f), ("far", 300, 700, 12, 0, 0, 25, 14f), ("farther", 900, 2000, 20, 0, 0, 25, 14f),
    ];

    /// The cell towers and the radio mast ("cell"), stood apart on open ground with the fences, poles and guys they bring.
    private static readonly (string Model, double Right, double Ahead)[] Cells = [("rw_cell_tower_192", 0, 0), ("rw_cell_tower_132", -62, 0), ("rw_cell_tower_252", 62, -8), ("rw_radio_mast", 165, -40)];

    /// The gas station ("gas") in its four brands and its diesel lot, side by side.
    private static readonly (string Model, double Right, double Ahead)[] Gas = [("rw_prop_gas_station", 0, 0), ("rw_prop_diesel_lot", 38.4, 0), ("rw_prop_gas_station Brand:BP", 77, 0), ("rw_prop_gas_station Brand:Marathon", 128, 0), ("rw_prop_gas_station Brand:Mobil", 179, 0), ("rw_prop_billboard Front:MorganMorgan", -60, 0)];

    private static readonly (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] GasViews =
    [
        ("shell", 24, 46, 5, 0, 2, 3, 15f), ("bp", 101, 46, 5, 77, 2, 3, 15f), ("marathon", 152, 46, 5, 128, 2, 3, 15f), ("mobil", 203, 46, 5, 179, 2, 3, 15f), ("pump", 7.0, 13.4, 1.9, 3.9, 10.0, 1.3, 15f), ("pump-side", 1.4, 15.2, 1.7, 3.8, 10.0, 1.3, 11f),
        ("store", 6, 2, 1.8, 0, -9, 1.9, 15f), ("window", -7, -5.2, 1.7, -8.8, -12, 1.5, 15f), ("diesel", 56, 24, 3.4, 38.4, 1, 2.6, 15f), ("truck-pump", 42.0, 4.6, 1.9, 38.4, 1.0, 1.3, 15f), ("sign", 9, 40, 2, 0, 22.6, 5.5, 15f), ("back", 20, -40, 4, 4, -18, 2, 11f), ("top", 0, 60, 45, 0, 0, 0, 13f),
        ("night-shell", 24, 46, 5, 0, 2, 3, 23f), ("night-bp", 101, 46, 5, 77, 2, 3, 23f), ("night-marathon", 152, 46, 5, 128, 2, 3, 23f), ("night-mobil", 203, 46, 5, 179, 2, 3, 23f), ("night-pump", 7.0, 13.4, 1.9, 3.9, 10.0, 1.3, 23f), ("night-store", 6, 2, 1.8, 0, -9, 1.9, 23f), ("night-diesel", 56, 24, 3.4, 38.4, 1, 2.6, 23f),
        ("far", 60, 420, 20, 60, 0, 3, 14f), ("prices", 3.2, 27, 3.4, 0, 22.6, 4.3, 14f), ("night-prices", 3.2, 27, 3.4, 0, 22.6, 4.3, 23f), ("night-under", -9, 19, 1.7, 6, 8, 3.2, 23f),
        ("billboard-night", -60, 30, 4, -60, 0, 12, 23f), ("billboard-far", -30, 90, 3, -60, 0, 9, 23f), ("billboard", -60, 30, 4, -60, 0, 12, 14f),
        ("inside", 9.5, -10, 1.9, -8, -12.6, 1.4, 15f), ("inside-night", 9.5, -10, 1.9, -8, -12.6, 1.4, 23f), ("inside-end", -6, -10.2, 1.9, 11, -11.6, 1.5, 23f),
    ];

    private static readonly (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] CellViews =
    [
        ("whole", 50, 195, 3, 52, 0, 34, 11f), ("array", -9, 13, 59.5, -2.2, -1, 55.5, 15f), ("array-under", -8, 9, 45, -2.2, -1, 54, 11f), ("deck", 6, 8, 61.5, -2, -1, 57, 11f), ("dish", -15, 6, 43, -5, 0, 43, 15f), ("site", 2.5, 17.5, 3.4, 0, -1, 2.2, 15f),
        ("hut", -3, 5.2, 1.8, 3.6, -2.5, 1.7, 11f), ("foot", -9.5, 5.5, 1.8, -4, 1.5, .8, 15f), ("mast", 150, 40, 2, 163, -40, 27, 11f), ("mast-foot", 158.5, -34.5, 2.0, 165.6, -40, 1.6, 11f), ("guys", 171, -28, 21, 165, -40, 19.6, 11f), ("anchor", 168, 12.6, 1.9, 165, 8, 1.1, 15f),
        ("lens", 3.2, 2.9, 59.4, 2.13, 1.2, 58.8, 15f), ("lens-night", 3.2, 2.9, 59.4, 2.13, 1.2, 58.8, 23f),
        ("low-sun", -90, 130, 4, 20, 0, 32, 19.8f), ("night", 50, 195, 3, 52, 0, 34, 23f), ("night-array", -9, 13, 59.5, -2.2, -1, 56.5, 23f), ("night-site", 2.5, 17.5, 3.4, 0, -1, 3, 23f), ("half", 200, 420, 6, 55, 0, 30, 14f), ("far", 400, 900, 12, 60, 0, 30, 14f),
    ];

    /// The brick bungalow and the frame house ("house") by turns, a lot apart, as on a street.
    private static readonly (string Model, double Right, double Ahead)[] Houses =
    [
        ("rw_prop_house_bungalow", 0, 0), ("rw_prop_house_frame", 13, 0), ("rw_prop_house_bungalow Brick:Buff Roof:Brown Trim:Green", 26, 0), ("rw_prop_house_frame Siding:Blue Roof:Charcoal Trim:White", 39, 0),
    ];

    private static readonly (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] HouseViews =
    [
        ("street", -9, 26, 2.2, 17, 0, 3.2, 15f), ("photo", 4.6, 23.2, 1.75, 1.2, 8.4, 3.0, 15f), ("porch", -2.7, 11.3, 2.1, -.2, 6.1, 1.4, 15f), ("corner", -6.5, 8.6, 1.8, -3.4, 5.2, 2.9, 11f), ("side", -11, -3, 2.0, -3.7, 0, 3.0, 15f), ("back", 10, -20, 6, 2, 0, 3, 11f),
        ("frame", 24, 27, 2.0, 13.5, 2, 4.2, 15f), ("frame-left", 4, 25, 2.2, 13, 3, 4.4, 11f), ("frame-porch", 16.5, 13.2, 2.1, 13.2, 6.5, 1.7, 15f), ("frame-back", 5, -22, 4.5, 13, -4, 3.2, 11f), ("frame-night", 24, 27, 2.0, 13.5, 2, 4.2, 23f), ("frame-dorm", 6, 17, 9.5, 13, 4, 7.4, 13f),
        ("roof", -8, 16, 11, 0, 0, 5, 13f), ("low-sun", -9, 26, 2.2, 17, 0, 3.2, 19.8f), ("night", -9, 26, 2.2, 17, 0, 3.2, 23f), ("night-porch", -2.7, 13.3, 2.1, -.2, 6.1, 1.6, 23f), ("far", 60, 220, 14, 18, 0, 3, 14f),
        ("street-drive", -9.5, 24.5, 2.0, -2.0, 13, .3, 15f), ("street-joint", -7.6, 16.6, 1.3, -4.6, 13.6, 0, 15f), ("street-top", 8, 34, 22, 8, 12, 0, 13f), ("drive", -7.5, 19, 1.9, -3.2, 0, 1.6, 15f), ("carts", -7.4, -.2, 1.6, -4.2, -2.7, .6, 15f), ("carts-back", -6.6, -5.2, 1.5, -4.2, -2.5, .5, 11f), ("yard", -10, -27, 6, -1, -8, 0, 11f), ("mailbox", -6.0, 15.6, 1.6, -4.1, 13.0, 1.05, 15f),
    ];

    /// The old factory ("factory"): two rows of it, its stair tower and the walkway between them, and the wooden bridge off by itself with a road up
    /// to each end; Turn: degrees more than the rest face.
    private static readonly (string Model, double Right, double Ahead, double Turn)[] Factory =
    [
        ("rw_prop_factory_section", 0, -21.15, 0), ("rw_prop_factory_section", -35.18, -21.15, 0), ("rw_prop_factory_tower", 24.44, -15.94, 0), ("rw_prop_factory_section", 0, 21.15, 180), ("rw_prop_walkway", -3.05, 0, 90),
        (Bridge, 0, -120, 0),
    ];

    private const string Bridge = "rw_prop_wood_bridge";

    private static readonly (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] FactoryViews =
    [
        ("corridor", 38, 4.2, 9, -9, -3, 12, 15f), ("tower", 52, 15, 10, 18, -14, 15, 11f), ("doors", 19, 3.7, 1.9, 3.6, -10.7, 5, 11f), ("roof", 48, -12, 46, 6, -18, 18, 13f), ("street", 45, 80, 6, -4, 21, 13, 15f), ("low-sun", 38, 4.2, 9, -9, -3, 12, 19.8f),
        ("bridge", 3, -90, 3, 0, -120, 6, 15f), ("bridge-side", 17, -86, 3.5, -5, -120, 6, 11f), ("deck", 27, -120, 10.6, 0, -120, 8, 15f), ("joint", 40, -113, 11, 30, -120, 8, 15f), ("stone", 7, -106, 2.0, 18, -117, 4.5, 15f),
        ("approach", 80, -104, 9, 36, -120, 6, 15f), ("bridge-far", 70, -50, 16, 0, -120, 4, 14f),
    ];

    /// The town's buildings ("town") in a row, their fronts about in line.
    private static (string Model, double Right, double Ahead)[] Town =
    [
        ("rw_prop_church", 0, 0), ("rw_prop_brick_block", 36, 24), ("rw_prop_brick_block Side:Wing", 68, 24), ("rw_prop_house_siding", 92, 24), ("rw_prop_house_river", 111, 24), ("rw_prop_long_building", 136, 24),
        ("rw_prop_office", 180, 20), ("rw_prop_office Roof:Pitched", 234, 20),
    ];

    private static (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] TownViews =
    [
        ("church", 46, 105, 3, 2, 10, 27, 15f), ("church-door", 9, 52, 2.2, 0, 30, 6.5, 15f), ("church-back", 62, -62, 14, 0, -8, 17, 11f), ("church-top", 34, 62, 44, 10, 27, 40, 15f), ("block", 22, 52, 2.2, 36, 24, 3.2, 15f), ("wing", 52, 54, 2.4, 66, 24, 3.2, 15f),
        ("siding", 82, 47, 2.0, 91.5, 27, 3.0, 15f), ("river", 105, 43, 1.9, 111, 26, 3.0, 15f), ("river-back", 119, 6, 4.0, 111, 21, 2.4, 11f), ("long", 116, 47, 2.4, 136, 26, 1.8, 15f), ("office", 152, 62, 3, 180, 26, 3.8, 15f), ("office-door", 175, 36, 1.9, 180.5, 27, 2.6, 15f), ("pitched", 206, 62, 3, 234, 26, 5, 15f),
        ("street", -44, 62, 3.4, 60, 16, 12, 15f), ("low-sun", -44, 62, 3.4, 60, 16, 12, 19.8f), ("church-night", 24, 66, 2.4, 0, 28, 13, 23f), ("houses-night", 80, 48, 2.2, 98, 26, 3, 23f), ("office-night", 170, 44, 2.2, 180, 26, 3, 23f), ("far", 60, 520, 24, 80, 0, 12, 14f),
    ];

    /// The storefronts ("shops") side by side, and the two factory buildings with their walkway.
    private static readonly (string Model, double Right, double Ahead)[] Shops =
    [
        ("rw_prop_shop_wide_arch", 30.175, 0), ("rw_prop_shop_double", 21.336, 0), ("rw_prop_shop_arched", 12.192, 0), ("rw_prop_shop_corner", 4.572, 0), ("rw_prop_factory_pair", 120, -10),
        ("rw_prop_shop_double Brick:Buff Storefront:Navy Sign:Books Sign2:Flowers", 62, 0),
    ];

    private static readonly (string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour)[] ShopViews =
    [
        ("far", 60, 420, 24, 60, 0, 12, 14f), ("row", 13, 36, 1.9, 16.2, 10, 4.3, 15f), ("corner", -14, 27, 2.0, 5, 8, 4.0, 15f), ("signs", 18, 21, 1.8, 21, 10, 4.2, 15f), ("narrow", 10, 23, 1.8, 12.5, 10, 4.6, 15f), ("wide", 32, 24, 1.8, 30, 10, 4.6, 15f),
        ("back", -20, -34, 9, 12, -8, 4, 11f), ("choices", 60, 27, 1.9, 62, 10, 4.2, 15f), ("night", -12, 28, 1.9, 9, 9, 3.6, 23f), ("night-close", 18, 21, 1.8, 21, 10, 3.4, 23f), ("dusk", -14, 27, 2.0, 5, 8, 4.0, 20.6f),
        ("pair", 182, 58, 16, 122, -8, 13, 15f), ("pair-under", 148, -5, 1.9, 114, -11, 11, 15f), ("pair-top", 170, -4, 44, 118, -12, 12, 11f),
    ];

    /// The game's settings as good as they go.
    private static void Best(Settings s)
    {
        (s.Quality, s.TerrainTextures, s.TrackTextures, s.RoadTextures, s.VehicleTextures) = (3, 4096, 4096, 4096, 4096);
        (s.CloudQuality, s.AmbientOcclusion, s.VolumetricLights, s.LampShadows) = (3, 4, 4, 3);
        (s.LensFlare, s.Bloom, s.AntiAliasing) = (true, true, AntiAliasing.Taa);
    }

    public static int Check(string[] args)
    {
        // ("rocks": the boulders placed by hand, in the track materials' place.)
        var rocks = args is ["rocks", ..];
        if (rocks)
            (Track, TrackViews, args) = ([("rw_prop_boulder", 0, 0), ("rw_prop_boulder Shape:Slab", 5, 0), ("rw_prop_boulder Shape:Bunch", -6, 0)],
                [("all", 0, 9, 2.6, 0, 0, 0.4, 15f), ("bunch", -5, 5.2, 1.7, -6, 0, 0.4, 15f)], ["track", .. args[1..]]);
        var track = args is ["track", ..];
        var tower = args is ["tower", ..];
        var gas = args is ["gas", ..];
        var house = args is ["house", ..];
        var factory = args is ["factory", ..];
        var shops = args is ["shops", ..];
        if (shops)
            (Town, TownViews, args) = (Shops, ShopViews, ["town", .. args[1..]]);
        var town = args is ["town", ..];
        var cell = gas || house || factory || town || args is ["cell", ..];
        var row_ = gas ? Gas : town ? Town : house ? Houses : factory ? [.. Factory.Select(p => (p.Model, p.Right, p.Ahead))] : Cells;
        var model = track ? Track[0].Model : cell ? row_[0].Model : tower ? Tower : args.Length > 0 ? args[0] : "rw_prop_heavy_pickup";
        // ("4k" last: the night shots only, 3840 x 2160 at the best settings.)
        var large = args is [.., "4k"];
        var size = large ? new int2(3840, 2160) : cell ? new int2(3440, 1440) : new int2(1720, 900);
        var run = new Run(rocks ? Name + "-rocks" : track ? Name + "-track" : tower ? Name + "-tower" : cell ? Name + (gas ? "-gas" : shops ? "-shops" : town ? "-town" : house ? "-house" : factory ? "-factory" : "-cell") : Name);
        RailWerkz.Core.IO.ContentPath.AppName = "Highball";
        var s = Settings.Current;
        (s.GrassDensity, s.TreeDensity, s.AntiAliasing, s.Upscaling, s.FrameGenerator, s.FieldOfView, s.ViewDistance) = (-1, -1, 0, 0, 0, 45f, 40233.6f);
        (s.SkyYear, s.SkyMonth, s.SkyDay, s.WeatherMode, s.Temperature, s.Humidity, s.Precipitation, s.SnowCover, s.Fog, s.Clouds) = (2028, 6, 20, "Fixed", 15f, 0.5f, "None", 0f, 0f, "Clear");
        (s.SkyHour, s.WindSpeed) = (11f, 3f);
        if (large || tower || cell)
            Best(s);
        OffScreen.Start(size);
        var source = TerrainSource.Open(TileFiles.Known()).Result;
        var terrain = new Terrain(source) { ViewLimit = 12000.0, DetailFactor = Quality.TerrainDetail };
        var renderer = new WorldRenderer();
        renderer.Sky.SetViewLimit(40000f);
        var (lat, lon) = Tiles.Inverse(X, -Z);
        LocalTime.UseRoute(lat, lon);
        var lighting = new Lighting(renderer, lat, lon, Tiles.Convergence(lon));
        var camera = new Camera();
        var way = TrackNetwork.WayOf(Heading);
        // (The same level, dry place YardGroundLook stands its yards at.)
        var (rx, rz) = (X + Math.Cos(Place * 2.4) * Place * 260.0, Z + Math.Sin(Place * 2.4) * Place * 260.0);
        // (A stall, off the lot's plan (auto_ramp_shape.py's u and v).)
        (double X, double Z) InLot(double u, double v) => (rx + way.Z * (v - 200.0) + way.X * (420.0 - u), rz - way.X * (v - 200.0) + way.Z * (420.0 - u));
        var (row, across) = (double.Parse(tower || cell ? "330" : track ? "0" : args.ElementAtOrDefault(1) ?? "0"), double.Parse(tower || cell ? "350" : track ? "0" : args.ElementAtOrDefault(2) ?? "0"));
        var (at, other) = (InLot(row, across), InLot(row, across + 6.4));
        var (cx, cz) = source.FromRoute(at);
        var level = double.NaN;

        void Look((string Name, double Right, double Ahead, double Up, double AtRight, double AtAhead, double AtUp, float Hour) v)
        {
            s.SkyHour = v.Hour;
            (double X, double Z) Of(double right, double ahead) => (cx + way.Z * -right + way.X * ahead, cz + way.X * right + way.Z * ahead);
            var ((x, z), (tx, tz)) = (Of(v.Right, v.Ahead), Of(v.AtRight, v.AtAhead));
            (camera.X, camera.Y, camera.Z) = (x, (double.IsNaN(level) ? 0.0 : level) + v.Up, z);
            (camera.Yaw, camera.Pitch) = ((float)Math.Atan2(tx - x, -(tz - z)), (float)Math.Atan2(v.AtUp - v.Up, Math.Sqrt((tx - x) * (tx - x) + (tz - z) * (tz - z))));
        }

        byte[]? Frames(int frames, bool picture)
        {
            byte[]? made = null;
            for (var k = 0; k < frames; k++)
            {
                lighting.Apply();
                var f = camera.Forward;
                terrain.Facing = (f.X, f.Z);
                terrain.Update(camera.X, camera.Y, camera.Z);
                renderer.Parts.TakeIn();
                renderer.Buildings.TakeIn();
                renderer.Objects.TakeIn();
                renderer.Roads.TakeIn();
                made = OffScreen.Frame(renderer, camera, terrain, size, picture && k == frames - 1);
            }

            return made;
        }

        // (Its parts are in, so it's drawn.)
        bool In() => town ? Town.All(p => ModelKinds.Of(p.Model.Split(' ')[0]) is { } each && each.Parts.All(q => renderer.Parts.Of(q).Ready)) : rocks ? ModelKinds.Of(model) is { } boulder && boulder.Parts.All(p => renderer.Parts.Of(p).Ready) : track || cell && !house && !factory ? (track ? Track : row_).Where(p => !p.Model.StartsWith("rw_prop_billboard", StringComparison.Ordinal)).All(p => Peek.Field<System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<List<(ModelFile.Shape Shape, ModelFile.Look Look)>?>>>(renderer.Buildings, "_models").TryGetValue(track ? p.Model : p.Model.Split(' ')[0], out var read) && read is { IsValueCreated: true, Value: not null }) : ModelKinds.Of(model.Split(' ')[0]) is { } whole && whole.Parts.All(p => renderer.Parts.Of(p).Ready);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var calm = 0;
        while (clock.Elapsed.TotalSeconds < 50 && (calm < 60 || clock.Elapsed.TotalSeconds < 14))
        {
            Look(Views[0]);
            Frames(1, false);
            if (double.IsNaN(level) && terrain.Settled && source.TryHeightAt(source.FromRoute((rx, rz)).X, source.FromRoute((rx, rz)).Z, out var h))
            {
                level = h;
                RouteObject Stood(int id, string name, (double X, double Z) p) => new() { Id = id, Kind = ObjectKind.Structure, Model = name, X = p.X, Y = h, Z = p.Z, Heading = Heading, Tile = Tiles.Under(p) };
                List<RouteObject> all = [Stood(900001, Lot, (rx, rz)), Stood(900002, model, at), Stood(900003, Beside, other)];
                if (large)
                    all = [all[0], all[1], Stood(900003, "rw_prop_heavy_pickup", other), Stood(900004, model, InLot(row, across - 6.4)) with { Options = "Color:Yellow" }];
                if (tower)
                    all = [all[0], all[1], Stood(900003, Tower, (at.X - way.Z * 50.0, at.Z + way.X * 50.0)) with { Options = "Town:RoyalOak" }];
                if (track)
                    all = [all[0], .. Track.Select((p, k) => Stood(900002 + k, p.Model.Split(' ')[0], (at.X - way.Z * p.Right + way.X * p.Ahead, at.Z + way.X * p.Right + way.Z * p.Ahead)) with { Options = p.Model.Split(' ', 2).ElementAtOrDefault(1) ?? "" })
                        .Select(o => source.FromRoute((o.X, o.Z)) is var g && source.TryHeightAt(g.X, g.Z, out var its) ? o with { Y = its } : o)];
                if (cell)
                {
                    // (Each at its own ground.)
                    all = [.. row_.Select((p, k) => Stood(900001 + k, p.Model.Split(' ')[0], (at.X - way.Z * p.Right + way.X * p.Ahead, at.Z + way.X * p.Right + way.Z * p.Ahead)) with { Options = p.Model.Split(' ', 2).ElementAtOrDefault(1) ?? "" })
                        .Select(o => source.FromRoute((o.X, o.Z)) is var g && !gas && !(factory && o.Model != Bridge) && source.TryHeightAt(g.X, g.Z, out var its) ? o with { Y = its } : o)];
                    if (factory)
                        all = [.. all.Zip(Factory, (o, p) => o with { Heading = Heading + (float)p.Turn })];
                    level = all[0].Y;
                    foreach (var o in all)
                        run.Note($"NOTE  {o.Model} at {o.Y:0.0} m");
                }

                Level(renderer, source, cell ? all : [all[0]], way, house || factory ? run : null);
                if (cell)
                {
                    List<RouteObject> bringing = [.. all, .. all.SelectMany(o => renderer.Buildings.PolesOf(o.Model).Select((p, k) => new RouteObject
                    {
                        Id = o.Id + 100 + k, Kind = ObjectKind.Pole, Model = p.Model, X = o.X + way.Z * p.X + way.X * p.Z, Y = o.Y + p.Y, Z = o.Z - way.X * p.X + way.Z * p.Z, Heading = Heading,
                        Tile = Tiles.Under((o.X + way.Z * p.X + way.X * p.Z, o.Z - way.X * p.X + way.Z * p.Z)),
                    }))];
                    renderer.Objects.Set(bringing, [], bringing.Select(o => o.Tile).ToHashSet());
                    foreach (var o in all)
                        Fenced(renderer, o, way);
                }

                renderer.Buildings.Set(all, all.Select(o => o.Tile).ToHashSet());
            }

            calm = !double.IsNaN(level) && terrain.Settled && renderer.PaintPacking == 0 && In() && Peek.Field<object?>(Peek.Field<object>(renderer, "_materials"), "_baking") is null ? calm + 1 : 0;
            Thread.Sleep(2);
        }

        run.Check(calm >= 60, $"settled in {clock.Elapsed.TotalSeconds:0} s");
        run.Check(track || cell || ModelKinds.Of(model) is not null, $"{model} is one of the vehicles to place");
        run.Check(In(), $"{model} loaded and drawn");
        foreach (var v in large ? NightShots : [])
        {
            Look(v);
            Frames(90, false);
            var full = new FullPicture();
            OffScreen.Frame(renderer, camera, terrain, size, false, cmd => full.Record(cmd, renderer, size));
            File.WriteAllBytes(Path.Combine(run.Folder, $"{v.Name}.rgba"), full.Take());
        }

        var only = tower || cell || track ? args[1..] : [];
        foreach (var v in large ? [] : track ? TrackViews : tower ? TowerViews : gas ? GasViews : town ? TownViews : house ? HouseViews : factory ? FactoryViews : cell ? CellViews : Views)
        {
            if (only.Length > 0 && !only.Contains(v.Name))
                continue;
            Look(v);
            // (A tower at night with its light's glare, which the plain picture's without.)
            if (cell || tower && v.Hour > 19f)
            {
                Frames(90, false);
                var full = new FullPicture();
                OffScreen.Frame(renderer, camera, terrain, size, false, cmd => full.Record(cmd, renderer, size));
                File.WriteAllBytes(Path.Combine(run.Folder, $"{v.Name}.rgba"), full.Take());
                if (gas && v.Name.StartsWith("inside", StringComparison.Ordinal))
                    Still(v.Name);
                continue;
            }

            Frames(30, false);
            var seen = Frames(25, true)!;
            File.WriteAllBytes(Path.Combine(run.Folder, $"{v.Name}.png"), WorldPicture.Png((OffScreen.PictureSize, false, seen)));
        }

        if (gas && (only.Length == 0 || only.Contains("walk")))
            Walk();
        run.Write();
        Environment.Exit(run.Passed ? 0 : 1);
        return 0;

        // (Walked along: how often the lamps with shadows change.)
        void Walk()
        {
            var (swaps, last) = (0, "");
            for (var k = 0; k < 120; k++)
            {
                Look(("walk", 9.5 - k * 0.15, -9.6, 1.8, -12, -12, 1.4, 23f));
                Frames(1, false);
                var lights = Peek.Field<LocalLights>(renderer, "_lights");
                var now = string.Join(" ", lights.Shadowed.Where(l => l.Range == 14f).Select(l => $"{l.Place.X + camera.X - rx:0.0},{l.Place.Z + camera.Z - rz:0.0}").Order());
                if (now != last)
                    swaps++;
                last = now;
            }

            run.Note($"NOTE  walking 18 m through the store the store's shadowed lamps change {swaps} times");
        }

        // (Nothing moves in there, so frame after frame is about the same: how much of it changes by more than a little.)
        void Still(string name)
        {
            var (least, most) = (new byte[size.X * size.Y], new byte[size.X * size.Y]);
            Array.Fill(least, byte.MaxValue);
            for (var k = 0; k < 10; k++)
            {
                // (The eye a millimetre on each time: what's lit or not by a hair shows.)
                (camera.X, camera.Y, camera.Z) = (camera.X + 0.0007, camera.Y + 0.0003, camera.Z + 0.0006);
                var full = new FullPicture();
                OffScreen.Frame(renderer, camera, terrain, size, false, cmd => full.Record(cmd, renderer, size));
                var seen = full.Take();
                for (var i = 0; i < least.Length; i++)
                    (least[i], most[i]) = (Math.Min(least[i], seen[i * 4 + 1]), Math.Max(most[i], seen[i * 4 + 1]));
            }

            // (By patches changing all over: the edges of things do as the eye moves.)
            const int Patch = 8;
            var patches = (from y in Enumerable.Range(0, size.Y / Patch) from x in Enumerable.Range(0, size.X / Patch) select (X: x * Patch, Y: y * Patch)).ToList();
            var changing = patches.Count(p => Enumerable.Range(0, Patch * Patch).All(k => ((p.Y + k / Patch) * size.X + p.X + k % Patch) is var i && most[i] - least[i] > 12)) / (double)patches.Count;
            File.WriteAllBytes(Path.Combine(run.Folder, $"{name}.change"), [.. least.Zip(most, (a, b) => (byte)(b - a))]);
            run.Check(changing < 0.02, $"{name}: {changing:0.00%} of the picture flickers");
        }
    }

    /// A building's fences stood round it, level with it.
    private static void Fenced(WorldRenderer renderer, RouteObject building, (double X, double Z) way)
    {
        renderer.Fences.Prepare();
        foreach (var (fence, n) in renderer.Buildings.FencesOf(building.Model).Select((f, n) => (f, n)))
        {
            var look = new FenceLook([.. fence.Points.Select(p => (building.X + way.Z * p.X + way.X * p.Z, building.Z - way.X * p.X + way.Z * p.Z))]) { Gates = fence.Gates, Height = fence.Height };
            foreach (var (piece, part) in FenceLine.Plan(look).Select((p, k) => (p, k)))
            {
                var stood = FenceLine.Stand(piece, (_, _) => building.Y, (_, _) => []);
                var tile = Tiles.Under((stood.Posts[0].X, stood.Posts[0].Z));
                renderer.Fences.Set(building.Id * 10 + n, part, stood, tile, FenceLine.Build(stood, (tile.I * Tiles.Size, -tile.J * Tiles.Size)));
            }
        }
    }

    /// How far a neighbourhood street's middle is from where the houses' drives end (metres).
    private const double StreetOff = 7.0;

    /// The land levelled for the lot's surfaces as the editor does it, here in memory only: never saved. street: a local street laid by
    /// them (houses in a row), each's drive laid on to it as a driveway.
    private static void Level(WorldRenderer renderer, TerrainSource source, List<RouteObject> lots, (double X, double Z) way, Run? street = null)
    {
        var lot = lots[0];
        var areas = lots.SelectMany(l => renderer.Buildings.SurfacesOf(l.Model).Select(q => (Lot: l, Of: q))).Select((s, k) => new RoadArea
        {
            Id = k + 1, Tile = s.Lot.Tile, Look = new AreaLook([.. s.Of.Corners.Select(c => (s.Lot.X + way.Z * c.X + way.X * c.Z, s.Lot.Y + c.Y, s.Lot.Z - way.X * c.X + way.Z * c.Z))], s.Of.Surface, []),
        }).ToList();
        var beds = areas.Select(RoadMeshes.BedOf).ToList();
        var roads = new List<Trackbed.Road>();
        IReadOnlyDictionary<Tile, HashSet<RoadSegment>> pieces = new Dictionary<Tile, HashSet<RoadSegment>>();
        if (street is not null && lots.Find(l => l.Model == Bridge) is { } bridge)
        {
            // (A road out from each of its ends, down at 1 in 15.)
            var net = new RoadNetwork(Path.Combine(street.Folder, "street"), Regions.Load(Path.Combine(street.Folder, "street")));
            var laid = new List<RoadSegment>();
            net.Begin();
            foreach (var end in renderer.Buildings.RoadEndsOf(bridge.Model))
            {
                var at = (X: bridge.X + way.Z * end.X + way.X * end.Z, Z: bridge.Z - way.X * end.X + way.Z * end.Z);
                var (outX, outZ) = (way.Z * Math.Sign(end.WayX), -way.X * Math.Sign(end.WayX));
                var road = net.LayChain((x, z) => bridge.Y + end.Y - Math.Sqrt((x - at.X) * (x - at.X) + (z - at.Z) * (z - at.Z)) / 15.0,
                    [TrackPart.Straight(at, (at.X + outX * 30.0, at.Z + outZ * 30.0)), TrackPart.Straight((at.X + outX * 30.0, at.Z + outZ * 30.0), (at.X + outX * 90.0, at.Z + outZ * 90.0))], null, null, RoadType.Local, "Asphalt");
                foreach (var piece in road)
                    net.SetLook(piece, RoadType.Local, "Asphalt", width: end.Width);
                laid.AddRange(road);
            }

            net.End();
            pieces = laid.GroupBy(p => p.Tile).ToDictionary(g => g.Key, g => g.ToHashSet());
            roads = [.. laid.Select(p => RoadMeshes.BedOf(p, _ => null)), .. laid.SelectMany(p => (RoadNode[])[p.From, p.To]).Distinct().SelectMany(n => RoadMeshes.FlareBeds(n, areas, _ => null))];
            street.Check(laid.Count == 4, "a road up to each end of the bridge");
        }
        else if (street is not null)
        {
            var net = new RoadNetwork(Path.Combine(street.Folder, "street"), Regions.Load(Path.Combine(street.Folder, "street")));
            var ends = lots.Select(l => (Lot: l, End: renderer.Buildings.RoadEndsOf(l.Model).Single())).Select(p => (X: p.Lot.X + way.Z * p.End.X + way.X * p.End.Z, Y: p.Lot.Y + p.End.Y,
                Z: p.Lot.Z - way.X * p.End.X + way.Z * p.End.Z, p.End.Width)).ToList();
            var joins = ends.Select(e => (X: e.X + way.X * StreetOff, Z: e.Z + way.Z * StreetOff)).ToList();
            var (dx, dz) = (way.Z * 30.0, -way.X * 30.0);
            List<(double X, double Z)> middle = [(joins[0].X + dx, joins[0].Z + dz), .. joins, (joins[^1].X - dx, joins[^1].Z - dz)];
            double Height(double x, double z) => ends.MinBy(e => (e.X - x) * (e.X - x) + (e.Z - z) * (e.Z - z)) is var e ? e.Y + 0.05 : 0.0;
            net.Begin();
            var laid = net.LayChain(Height, [.. middle.Zip(middle.Skip(1), TrackPart.Straight)], null, null, RoadType.Local, "Asphalt");
            foreach (var (e, k) in ends.Select((e, k) => (e, k)))
            {
                var drive = net.LayChain((x, z) => e.Y, [TrackPart.Straight((e.X, e.Z), joins[k])], null, net.NodeAt(joins[k], 0.5), RoadType.Driveway, "Concrete");
                net.SetLook(drive[0], RoadType.Driveway, "Concrete", width: e.Width);
                laid.AddRange(drive);
            }

            net.End();
            pieces = laid.GroupBy(p => p.Tile).ToDictionary(g => g.Key, g => g.ToHashSet());
            var nodes = laid.SelectMany(p => (RoadNode[])[p.From, p.To]).Distinct().ToList();
            roads = [.. laid.Select(p => RoadMeshes.BedOf(p, _ => null)), .. nodes.Where(n => n.Segments.Count >= 3).SelectMany(n => RoadMeshes.JunctionBeds(n, _ => null)),
                .. nodes.SelectMany(n => RoadMeshes.FlareBeds(n, areas, _ => null))];
            street.Check(nodes.Count(n => n.Segments.Count == 3) == lots.Count, $"{lots.Count} drives joined to the street");
        }

        renderer.Roads.Set(pieces, areas.GroupBy(a => a.Tile).ToDictionary(g => g.Key, g => g.ToHashSet()), _ => null, (_, _) => false);
        for (var j = -1; j <= 1; j++)
            for (var i = -1; i <= 1; i++)
            {
                var tile = new Tile(lot.Tile.I + i, lot.Tile.J + j);
                if (!Directory.Exists(TileFiles.FolderOf(tile)))
                    continue;
                var local = new Tile(tile.I - source.Origin.I, tile.J - source.Origin.J);
                TerrainSource.Edits.Open(tile).Trackbed = Trackbed.Build(tile, [], roads, beds);
                source.EditsOf(local);
                source.HeightsEdited(local.I * source.Quads - 1, -(local.J + 1) * source.Quads - 1, (local.I + 1) * source.Quads + 1, -local.J * source.Quads + 1);
            }

        source.GroundEdited();
    }
}
