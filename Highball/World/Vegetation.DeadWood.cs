using Brutal.Numerics;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Dead wood where trees grow: dead ones standing, fallen ones, stumps, dead bushes and heaps of branches. Grown with the first ring's trees
/// once they all stand (Grow), a random sequence of its own so they stand where they did; kept, culled, counted and drawn as the rocks are
/// (Vegetation.Rocks.cs). Models: Tools/Vegetation/DeadWood/deadwood.py. As much of it as there are trees and bushes there: none in ploughed
/// fields, on lawns, where None's painted to grow, nor on the track, a road or in a wall (Clear).
public sealed partial class Vegetation
{
    // (Their species are the eight of All before the rocks, in this order.)
    private const int DeadLeafy = 0, DeadConifer = 1, DeadSnapped = 2, FallenTree = 3, FallenLog = 4, DeadStump = 5, DeadBush = 6, DeadHeap = 7, DeadKinds = 8;
    private static int FirstDead => FirstRock - DeadKinds;
    private static bool IsDeadWood(int species) => species >= FirstDead && species < FirstRock;

    /// How many there are for each living tree there: dead ones standing, fallen ones, stumps by themselves, heaps; and dead bushes for each bush.
    private const float StandingShare = 0.038f, FallenShare = 0.062f, StumpShare = 0.028f, HeapShare = 0.030f, DeadBushShare = 0.067f;

    /// How far either way along it a fallen one lies from its middle (metres, at a size of 1): its root end, and its trunk's other.
    private static (float Root, float Tip) LengthOf(int kind) => kind == FallenTree ? (7.2f, 6.5f) : (4.6f, 5.1f);

    /// The dead wood in an 8 m square (its corner sx, sz in the tile; rx, rz on the route) added to what grows there.
    private static void GrowDeadWood(Ground ground, int sx, int sz, long rx, long rz, double tileX, double tileZ, int quads, string region, float share, bool[] present, List<PlantInstance>[] into)
    {
        const double Square = 8.0;
        if (!present.AsSpan(FirstDead, DeadKinds).Contains(true))
            return;
        var (cover, painted) = ground.CoverAt(sx, sz);
        if (cover == TerrainSource.WaterClass || painted == TileEdits.NoVegetation || cover == 50 && painted == 0)
            return;
        var (bush, tree) = ground.Plants(sx, sz);
        if (bush <= 0f && tree <= 0f)
            return;

        // (More of it at a wood's edge and in the wet; in patches; and none where the ground's too steep for it to have stayed.)
        bool Wood(int x, int z) => ground.CoverAt(Math.Clamp(x, 0, quads - 1), Math.Clamp(z, 0, quads - 1)).Cover == 10;
        var edge = cover == 10 && !(Wood(sx - 16, sz) && Wood(sx + 16, sz) && Wood(sx, sz - 16) && Wood(sx, sz + 16));
        var wet = MathF.Max(ground.ByWater(sx, sz), cover is 90 or 95 ? 1f : 0f);
        var patch = ValueNoise(rx / 30.0, rz / 30.0, 51);
        var kept = 3.1f * patch * patch * share * (1f + 0.5f * (edge ? 1f : 0f) + 0.7f * wet) * (float)(Square * Square);
        // (A few stand alone in the weeds.)
        var alone = cover is 20 or 30 ? 0.00004f * ground.MixAt(sx + Square / 2, sz + Square / 2).Weedy * share * (float)(Square * Square) : 0f;
        var rng = new Random32(Hash(rx, rz, 52));
        int Count(float expected) => (int)expected + (rng.Next() < expected - (int)expected ? 1 : 0);
        var (standing, down, stumps, heaps, bushes) = (Count(tree * StandingShare * kept + alone), Count(tree * FallenShare * kept), Count(tree * StumpShare * kept), Count(tree * HeapShare * kept), Count(bush * DeadBushShare * kept));
        double Along() => rng.Next() * Square;

        bool Free(double x, double z, Group group) => x >= 0.0 && z >= 0.0 && x <= quads && z <= quads && ground.Clear(x, z, group);

        // (None through a tree's trunk: only this cell's own trees are looked at.)
        bool ByTree(double ax, double az, double bx, double bz, double off)
        {
            var (ox, oz) = (Camera.Wrap(tileX + ax), Camera.Wrap(tileZ + az));
            var (dx, dz) = (bx - ax, bz - az);
            var length = Math.Max(dx * dx + dz * dz, 1e-6);
            for (var s = 0; s < FirstDead; s++)
                if (All[s].Group == Group.Tree)
                    foreach (var other in into[s])
                    {
                        var (px, pz) = (other.Place.X - ox, other.Place.Z - oz);
                        var t = Math.Clamp((px * dx + pz * dz) / length, 0.0, 1.0);
                        var (qx, qz) = (px - dx * t, pz - dz * t);
                        if (qx * qx + qz * qz < off * off)
                            return true;
                    }

            return false;
        }

        // (dx, dz: how the ground it's square to falls; none, it's upright.)
        void Add(int kind, double x, float y, double z, float size, float dx, float dz, float random)
        {
            if (!present[FirstDead + kind])
                return;
            var up = 1f / MathF.Sqrt(1f + dx * dx + dz * dz);
            var colour = ground.DrawnAt(x, z);
            static uint Root(float v) => (uint)MathF.Round(MathF.Sqrt(Math.Clamp(v, 0f, 1f)) * 255f);
            into[FirstDead + kind].Add(new PlantInstance
            {
                Place = new float4((float)Camera.Wrap(tileX + x), y, (float)Camera.Wrap(tileZ + z), size),
                Look = new float4(Root(colour.X) | Root(colour.Y) << 8 | Root(colour.Z) << 16, -dx * up, -dz * up, Coded(FirstDead + kind, 0, random)),
            });
        }

        void Stand(int kind, double x, double z, float size, Group group, double off)
        {
            var random = rng.Next();
            if (!Free(x, z, group) || ground.Steepness(x, z, 1.5) is var steep && steep > 1.0f || ByTree(x, z, x, z, off))
                return;
            // (Its foot in the ground all round. What's low and wide is square to it.)
            var flat = kind is DeadHeap or DeadBush;
            var (dx, dz) = flat ? ((ground.Height(x + 1, z) - ground.Height(x - 1, z)) / 2f, (ground.Height(x, z + 1) - ground.Height(x, z - 1)) / 2f) : (0f, 0f);
            for (var k = 0; k < 8 && flat; k++)
                if (new double2(Math.Cos(k * Math.PI / 4), Math.Sin(k * Math.PI / 4)) is var way && Math.Abs(ground.Height(x + way.X, z + way.Y) - ground.Height(x, z) - dx * way.X - dz * way.Y) > 0.15)
                    return;
            Add(kind, x, ground.Height(x, z) - (flat ? 0f : 0.35f * steep * size), z, size, dx, dz, random);
        }

        for (var n = 0; n < standing; n++)
        {
            var (x, z, which) = (sx + Along(), sz + Along(), rng.Next());
            var conifer = rng.Next() < (ground.PaintedConifers(sx, sz, out var its) ? its ? 1f : 0f : ConiferShare(rx, rz, region));
            Stand(which < 0.28f ? DeadSnapped : conifer ? DeadConifer : DeadLeafy, x, z, 0.75f + 0.4f * rng.Next(), Group.Tree, 1.2);
        }

        for (var n = 0; n < stumps; n++)
            Stand(DeadStump, sx + Along(), sz + Along(), 0.7f + 0.6f * rng.Next(), Group.Bush, 1.0);
        for (var n = 0; n < heaps; n++)
            Stand(DeadHeap, sx + Along(), sz + Along(), 0.7f + 0.5f * rng.Next(), Group.Bush, 0.9);
        for (var n = 0; n < bushes; n++)
            Stand(DeadBush, sx + Along(), sz + Along(), 0.55f + 0.6f * rng.Next(), Group.Bush, 0.5);

        // Fallen: along the ground under it, the first way of a few it lies well, from its foot to its tip clear of the track, a road, water and the trees.
        for (var n = 0; n < down; n++)
        {
            var (x, z, kind, size) = (sx + Along(), sz + Along(), rng.Next() < 0.5f ? FallenTree : FallenLog, 0.75f + 0.35f * rng.Next());
            var withStump = rng.Next() < 0.35f;
            var (root, tip) = LengthOf(kind);
            for (var tried = 0; tried < 5; tried++)
            {
                // (Turned as rock.vert will turn it, from its random number.)
                var random = rng.Next();
                var turn = random * 37.7f;
                turn = (turn - MathF.Floor(turn)) * MathF.Tau;
                var (cos, sin) = (Math.Cos(turn), Math.Sin(turn));
                (double X, double Z) At(double along, double across = 0.0) => (x + cos * along - sin * across, z + sin * along + cos * across);
                var ((ax, az), (bx, bz)) = (At(-root * size), At(tip * size));
                if (!Free(ax, az, Group.Tree) || !Free(bx, bz, Group.Tree) || ByTree(ax, az, bx, bz, 0.9))
                    continue;

                // (The line its ends rest on; the ground between neither far under it nor over it.)
                var (low, high) = (ground.Height(ax, az), ground.Height(bx, bz));
                var slope = (high - low) / ((root + tip) * size);
                var well = MathF.Abs(slope) < 0.6f;
                for (var k = 1; k < 6 && well; k++)
                {
                    var (px, pz) = At(-root * size + (root + tip) * size * k / 6.0);
                    var over = ground.Height(px, pz) - (low + (high - low) * k / 6f);
                    well = over is > -0.22f and < 0.28f && Free(px, pz, Group.Tree) && ground.CoverAt((int)px, (int)pz).Cover != TerrainSource.WaterClass;
                }

                if (!well)
                    continue;
                var ((lx, lz), (mx, mz)) = (At(0.0, -1.0), At(0.0, 1.0));
                var across = Math.Clamp((ground.Height(mx, mz) - ground.Height(lx, lz)) / 2f, -0.6f, 0.6f);
                Add(kind, x, low + slope * root * size - 0.04f, z, size, (float)(slope * cos - across * sin), (float)(slope * sin + across * cos), random);
                // (The stump it broke from, just past its foot.)
                if (withStump && kind == FallenLog && At(-(root * size + 1.3)) is var (ex, ez))
                    Stand(DeadStump, ex, ez, 0.85f + 0.3f * rng.Next(), Group.Bush, 0.9);
                break;
            }
        }
    }
}
