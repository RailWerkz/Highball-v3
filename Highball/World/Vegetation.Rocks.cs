using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Rocks lying on the ground: boulders, rocks and stones, by themselves and in bunches come to rest together, on steep banks, at the foot of
/// them and along shores. Grown with the first ring's trees (Grow), a random sequence of their own so the plants stand where they did; kept,
/// culled and counted as plants are; drawn with shaders of their own (rock.vert, rock.frag). Models: Tools/Vegetation/Rocks/rocks.py.
/// None where None's painted to grow, nor on the track, a road, or in a wall (Clear).
public sealed partial class Vegetation
{
    // (Their species are the last four of All, in this order.)
    private const int Boulder = 0, Slab = 1, Rock = 2, Stone = 3;
    private static int FirstRock => All.Length - 4;

    /// How many lie on 8 m square of each kind of place: boulders, rocks, stones, and bunches.
    private static readonly float4 OnBank = new(0.035f, 0.18f, 0.8f, 0.010f), AtFoot = new(0.05f, 0.30f, 1.3f, 0.028f), OnShore = new(0.02f, 0.16f, 0.8f, 0.016f);

    /// How far a rock leans with its ground (1: square to it).
    private const float RockLean = 0.75f;

    /// A rock's levels from its model's (Lod0 to Lod2: all one texture); a From less than 0, that level's not used.
    private void SetUpRock(int s, Func<string, (Mesh Mesh, PlantTexture Texture)?> part)
    {
        var species = All[s];
        for (var k = 0; k < species.From.Length; k++)
            if (species.From[k] >= 0f && part($"Lod{k}") is { } lod)
                _levels.Add(new Level
                {
                    Species = s, Mesh = lod.Mesh, Texture = lod.Texture.Binding, From = species.From[k], Lean = IsDeadWood(s) ? 1f : RockLean, Rock = true,
                    To = k + 1 < species.From.Length ? species.From[k + 1] : species.Reach * 1.3f,
                });
        _present[s] = true;
    }

    /// The rocks in an 8 m square (its corner sx, sz in the tile; rx, rz on the route) added to what grows there.
    private static void GrowRocks(Ground ground, int sx, int sz, long rx, long rz, double tileX, double tileZ, int quads, bool[] present, List<PlantInstance>[] into)
    {
        if (!present[FirstRock + Boulder] || !present[FirstRock + Slab] || !present[FirstRock + Rock] || !present[FirstRock + Stone])
            return;
        const double Square = 8.0;
        var (cover, painted) = ground.CoverAt(sx, sz);
        if (cover == TerrainSource.WaterClass || painted == TileEdits.NoVegetation)
            return;

        // (What kind of place it is: a steep bank; below one, the land rising over it; by water.)
        var (mx, mz) = (sx + Square / 2, sz + Square / 2);
        var bank = Smooth(0.45f, 0.9f, ground.Steepness(mx, mz, 3.0));
        var here = ground.Height(mx, mz);
        var rise = MathF.Max(MathF.Max(ground.Height(mx + 10, mz), ground.Height(mx - 10, mz)), MathF.Max(ground.Height(mx, mz + 10), ground.Height(mx, mz - 10))) - here;
        var foot = Smooth(3.5f, 7f, rise) * (1f - bank);
        var shore = ground.ByWater(sx, sz) * (1f - bank);
        if (bank + foot + shore <= 0f)
            return;

        // (In patches; hardly any in fields and towns, where they've been cleared.)
        var patch = ValueNoise(rx / 38.0, rz / 38.0, 41);
        var kept = 2.2f * patch * patch * (cover is 40 or 50 ? 0.15f : 1f);
        var many = (OnBank * bank + AtFoot * foot + OnShore * shore) * kept;
        var rng = new Random32(Hash(rx, rz, 42));
        int Count(float expected) => (int)expected + (rng.Next() < expected - (int)expected ? 1 : 0);
        var (boulders, rocks, stones, bunches) = (Count(many.X), Count(many.Y), Count(many.Z), Count(many.W));

        void Lay(int kind, double x, double z, float size, float random)
        {
            // (Past the tile's edge the ground's another's.)
            if (x < 0.0 || z < 0.0 || x > quads || z > quads || !ground.Clear(x, z, kind <= Slab ? Group.Tree : Group.Bush))
                return;
            var over = kind switch { <= Slab => 1.2, Rock => 0.5, _ => 0.3 };
            var (dx, dz) = ((ground.Height(x + over, z) - ground.Height(x - over, z)) / (float)(2 * over), (ground.Height(x, z + over) - ground.Height(x, z - over)) / (float)(2 * over));
            var steep = MathF.Sqrt(dx * dx + dz * dz);
            // (Nothing that size stays on a face much over 55 degrees.)
            if (steep > 1.5f)
                return;
            var up = 1f / MathF.Sqrt(1f + steep * steep);
            var colour = ground.DrawnAt(x, z);
            // (A bank's grass is worn through to dirt, coloured as terrain_ground.glsl's soil.)
            var (land, dirt) = (ground.GroundColour(x, z), GroundMix.Painted(1));
            dirt = (dirt + (land - dirt) * MathF.Max(0.38f, ground.AridAt((int)x, (int)z))) * 0.85f;
            colour += (dirt - colour) * Smooth(0.46f, 1.3f, steep);
            static uint Root(float v) => (uint)MathF.Round(MathF.Sqrt(Math.Clamp(v, 0f, 1f)) * 255f);
            into[FirstRock + kind].Add(new PlantInstance
            {
                Place = new float4((float)Camera.Wrap(tileX + x), ground.Height(x, z), (float)Camera.Wrap(tileZ + z), size),
                Look = new float4(Root(colour.X) | Root(colour.Y) << 8 | Root(colour.Z) << 16, -dx * up, -dz * up, Coded(FirstRock + kind, 0, random)),
            });
        }

        // (More small ones than big.)
        float Between(float least, float most) => rng.Next() is var r ? least + (most - least) * r * r : least;
        double Along() => rng.Next() * Square;
        for (var n = 0; n < boulders; n++)
            Lay(rng.Next() < 0.5f ? Boulder : Slab, sx + Along(), sz + Along(), Between(0.4f, 1.2f), rng.Next());
        for (var n = 0; n < rocks; n++)
            Lay(Rock, sx + Along(), sz + Along(), Between(0.5f, 1.6f), rng.Next());
        for (var n = 0; n < stones; n++)
            Lay(Stone, sx + Along(), sz + Along(), Between(0.16f, 0.45f), rng.Next());

        // A bunch: a boulder, perhaps a second against it, rocks close about them and stones further out, more of them downhill.
        for (var b = 0; b < bunches; b++)
        {
            var (x, z) = (sx + Along(), sz + Along());
            var size = 0.55f + 0.6f * rng.Next();
            var (gx, gz) = (ground.Height(x + 3, z) - ground.Height(x - 3, z), ground.Height(x, z + 3) - ground.Height(x, z - 3));
            var fall = Math.Max(Math.Sqrt(gx * gx + gz * gz), 1e-3);
            var lean = Math.Min(fall / 6.0, 1.0) * 0.6;
            void Near(int kind, double least, double most, float itsSize)
            {
                var (turn, far) = (rng.Next() * Math.Tau, (least + (most - least) * rng.Next()) * size);
                Lay(kind, x + (Math.Cos(turn) - gx / fall * lean) * far, z + (Math.Sin(turn) - gz / fall * lean) * far, itsSize, rng.Next());
            }

            Lay(rng.Next() < 0.6f ? Boulder : Slab, x, z, size, rng.Next());
            if (rng.Next() < 0.6f)
                Near(rng.Next() < 0.5f ? Boulder : Slab, 1.7, 2.3, size * (0.4f + 0.25f * rng.Next()));
            for (int n = 0, all = 3 + (int)(rng.Next() * 4); n < all; n++)
                Near(Rock, 1.3, 2.6, 0.7f + 0.9f * rng.Next());
            for (int n = 0, all = 8 + (int)(rng.Next() * 8); n < all; n++)
                Near(Stone, 1.3, 4.2, 0.2f + 0.35f * rng.Next());
        }
    }

    /// The rocks Update culled drawn (Draw), in the plants' layout, what they share bound as theirs is.
    private void DrawRocks(CommandBuffer cmd, VkPipeline pipeline, VkPipelineLayout layout, Push push, float3 sun, Action<VkPipelineLayout> bindShared)
    {
        var bound = false;
        for (var k = 0; k < _levels.Count; k++)
        {
            var level = _levels[k];
            if (!level.Rock || level.Capacity == 0)
                continue;
            if (!bound)
            {
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
                bindShared(layout);
                _wind?.Bind(cmd, layout);
                bound = true;
            }

            level.Texture.Bind(cmd, layout);
            push.Band = new float4(level.From, level.To, All[level.Species].Reach, level.Lean);
            push.Sun = new float4(sun, 0f);
            cmd.PushConstants(layout, Stages, ByteSize.Zero, push);
            level.Mesh.DrawIndirect(cmd, _culled, (long)level.First * System.Runtime.InteropServices.Marshal.SizeOf<PlantInstance>(), _draws, k * 20L);
        }
    }
}
