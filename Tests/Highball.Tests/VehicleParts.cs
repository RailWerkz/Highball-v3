using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Highball.World;
using RailWerkz.Vulkan;

namespace Highball.Tests;

/// The vehicles and props with options drawn as copies of shared parts (PartModels, PlacedParts), on the GPU itself but with no window:
/// one of each choice, drawn into a shadow map from straight above with the copies' own shader, against the models' triangles where they
/// stand; what's on the GPU for many of them; one changed, and nothing gone till the new one's in; and all let go.
public static unsafe class VehicleParts
{
    public const string Name = "vehicle-parts";
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
    private const int Size = 2048;
    private const float Across = 240f, Above = 60f;

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public fixed float Light[16];
        public float4 Offset;
    }

    public static int Check()
    {
        var run = new Run(Name);
        try
        {
            Go(run);
        }
        catch (Exception e) { run.Fail($"Threw: {e}"); }

        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static void Go(Run run)
    {
        VramReport.BareGpu();
        var pool = new VkCommandPoolCreateInfo { Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit, QueueFamilyIndex = Gpu.QueueFamily };
        typeof(Gpu).GetField("_oneShotPool", Any)!.SetValue(null, Gpu.Device.CreateCommandPool(in pool, Gpu.Device.VkAllocator));
        typeof(Gpu).GetProperty("Queue", Any)!.SetValue(null, Gpu.Device.GetQueue(Gpu.QueueFamily, 0));

        string[] wholes =
        [
            "rw_prop_semi", "rw_prop_semi Color:Blue", "rw_prop_semi Color:White", "rw_prop_semi Color:Blue Trailer:Box", "rw_prop_semi Trailer:Flatbed Load:Coils", "rw_prop_semi Trailer:Grain",
            "rw_prop_semi Color:White Trailer:Chassis53 ChassisColor:Orange Container:CSX", "rw_prop_semi Trailer:Chassis20 Container:HapagLloyd", "rw_prop_trailer", "rw_prop_trailer Type:Flatbed",
            .. new[] { PlacedGroup.Vehicles, PlacedGroup.Props }.SelectMany(PlacedFiles.NamesIn).Where(n => ModelKinds.Find(n) is not null || PlacedFiles.GroupOf(n) == PlacedGroup.Vehicles),
            .. new[] { "rw_prop_rolloff_truck", "rw_prop_box_truck", "rw_prop_rolloff", "rw_prop_container_40", "rw_prop_porta_john", "rw_prop_lumber" }
                .SelectMany(id => ModelKinds.Of(id)!.Chosen.SelectMany(c => c.Option.Choices.Skip(1).Select(k => $"{id} {c.Option.Name}:{k.Name}"))),
        ];
        var tile = new Tile(3, -2);
        var (x0, z0) = (tile.I * Tiles.Size + 900.0, -tile.J * Tiles.Size - 700.0);
        var placed = wholes.Select((w, k) => new RouteObject
        {
            Id = k + 1, Tile = tile, Kind = ObjectKind.Structure, Model = w.Split(' ')[0], Options = w.Contains(' ') ? w[(w.IndexOf(' ') + 1)..] : "",
            X = x0 + (k % 8 - 3.5) * 28.0, Y = 5.0 + k * 0.1, Z = z0 + (k / 8 - 3.0) * 28.0, Heading = k * 37.0,
        }).ToList();
        if (placed.Find(o => o.Tile != tile || ModelKinds.PartsOf(o) is null) is { } bad)
        {
            run.Fail($"{bad.Whole} in {bad.Tile}, not {tile}, or drawn from no parts");
            return;
        }

        using var parts = new PartModels { PixelAngle = 1e-9f };
        using var copies = new PlacedParts(parts, 2500f);
        using var buildings = new BuildingMeshes();
        var (slowest, over) = (0.0, 0);
        void Frame()
        {
            var from = Stopwatch.GetTimestamp();
            parts.TakeIn();
            copies.TakeIn();
            var ms = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
            over += ms > 8.0 ? 1 : 0;
            slowest = Math.Max(slowest, ms);
            Gpu.Submit(cmd => typeof(Buffers).GetMethod("FlushUploads", Any)!.Invoke(null, [cmd]));
            Gpu.Flush();
        }

        double Settle()
        {
            var (watch, was) = (Stopwatch.StartNew(), copies.Version);
            while (copies.Version == was && watch.Elapsed.TotalSeconds < 20)
            {
                Frame();
                Thread.Sleep(2);
            }

            return watch.Elapsed.TotalSeconds;
        }

        var only = new HashSet<Tile> { tile };
        copies.Set(placed, only);
        var took = Settle();
        int Count(string field) => ((ICollection)typeof(PartModels).GetField(field, Any)!.GetValue(parts)!).Count;
        long Megabytes() => MemoryUse.Read()!.Parts.Where(p => p.Name.StartsWith("parts.")).Sum(p => p.Bytes) >> 20;
        var (models, dressed, images, held) = (Count("_models"), Count("_dressed"), Count("_images"), Megabytes());
        run.Note($"NOTE  in after {took:0.0} s: {models} models, {dressed} ways painted, {images} textures, {held} MB; slowest frame {slowest:0.0} ms, {over} over 8 ms");

        // Drawn from above, against the models themselves.
        using var vert = Shader.Load("shadow_copies.vert");
        var layout = Pipelines.Layout(sizeof(Push));
        var pipeline = Pipelines.Create(new PipelineDesc
        {
            Vertex = vert, Layout = layout, Attributes = [new(0, 3, 0)], Stride = Marshal.SizeOf<TrackVertex>(), InstanceAttributes = [new(4, 4, 0), new(5, 2, 16)],
            InstanceStride = Marshal.SizeOf<TieInstance>(), Cull = VkCullModeFlags.None, DepthOnly = true,
        });
        using var map = new ShadowMap(Size, 1);
        using var back = Buffers.Create(Size * Size * 4, VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferCpu, "test.back");
        float[] Drawn()
        {
            Gpu.Submit(cmd =>
            {
                map.BeginFrame(cmd);
                map.BeginLayer(cmd, 0);
                cmd.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
                copies.DrawCasters(cmd, new Tile(0, 0), x0, Above, z0, (_, _) => true, offset =>
                {
                    // (East across, south down, and height as depth: 0 at the ground, 1 at Above.)
                    var push = new Push { Offset = new float4(offset, 0f) };
                    (push.Light[0], push.Light[9], push.Light[6], push.Light[14], push.Light[15]) = (2f / Across, -2f / Across, 1f / Above, 1f, 1f);
                    cmd.PushConstants(layout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, Brutal.ByteSize.Zero, push);
                });
                map.EndLayer(cmd);
                map.EndFrame(cmd);
                var image = ((ImageEx)typeof(ShadowMap).GetField("_image", Any)!.GetValue(map)!).VkImage;
                var range = Subresources.Full(VkImageAspectFlags.DepthBit);
                Gpu.Barrier(cmd, image, range, VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.TransferSrcOptimal, VkPipelineStageFlags.FragmentShaderBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.ShaderReadBit, VkAccessFlags.TransferReadBit);
                cmd.CopyImageToBuffer(image, VkImageLayout.TransferSrcOptimal, back.VkBuffer, [new VkBufferImageCopy
                {
                    ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.DepthBit, LayerCount = 1 }, ImageExtent = new VkExtent3D { Width = Size, Height = Size, Depth = 1 },
                }]);
                Gpu.Barrier(cmd, image, range, VkImageLayout.TransferSrcOptimal, VkImageLayout.ShaderReadOnlyOptimal, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.FragmentShaderBit, VkAccessFlags.TransferReadBit, VkAccessFlags.ShaderReadBit);
            });
            Buffers.Invalidate(back);
            using var mapped = back.Map();
            return [.. MemoryMarshal.Cast<byte, float>(mapped.AsSpan())[..(Size * Size)]];
        }

        // (Heights at points spread over each: the drawn, and the models' as LooksOf gives them whole.)
        (int Points, int Hit, int Off) Compare(float[] drawn, List<RouteObject> of, double near)
        {
            var (points, hit, off) = (0, 0, 0);
            Parallel.ForEach(of, o =>
            {
                var shapes = buildings.LooksOf(o.Whole)!.Select(l => l.Shape).ToList();
                var random = new Random((int)o.Id);
                var wrong = 0;
                for (var k = 0; k < 250; k++)
                {
                    var (px, pz) = ((int)((o.X - x0 + (random.NextDouble() - 0.5) * 26.0) / Across * Size + Size / 2), (int)((o.Z - z0 + (random.NextDouble() - 0.5) * 26.0) / Across * Size + Size / 2));
                    if (px < 1 || pz < 1 || px >= Size - 1 || pz >= Size - 1)
                        continue;
                    var (x, z) = (x0 + (px + 0.5 - Size / 2) * Across / Size, z0 + (pz + 0.5 - Size / 2) * Across / Size);
                    // (A long rig's own neighbours can stand over it here: only where it's the only one.)
                    var want = BuildingMeshes.Hit(shapes, o, (x, Above, z), (0.0, -1.0, 0.0)) is { } down ? Above - down : 0.0;
                    if (of.Any(n => n.Id != o.Id && Math.Abs(n.X - x) < 24 && Math.Abs(n.Z - z) < 24 && buildings.Hit(n, (x, Above, z), (0.0, -1.0, 0.0)) is not null))
                        continue;
                    var ok = false;
                    // (An edge falls either side of a pixel's middle.)
                    for (var dx = -1; dx <= 1 && !ok; dx++)
                        for (var dz = -1; dz <= 1 && !ok; dz++)
                            ok = Math.Abs(drawn[(pz + dz) * Size + px + dx] * Above - want) < near;
                    Interlocked.Increment(ref points);
                    if (want > 0.0)
                        Interlocked.Increment(ref hit);
                    if (!ok)
                    {
                        Interlocked.Increment(ref off);
                        wrong++;
                    }
                }

                if (wrong > 5)
                    lock (run)
                        run.Note($"NOTE  {o.Whole}: {wrong} points off");
            });
            return (points, hit, off);
        }

        var fine = Compare(Drawn(), placed, 0.03);
        run.Check(fine.Hit > 300 && fine.Off <= fine.Points / 500, $"drawn as the models are: {fine.Points} points, {fine.Hit} on them, {fine.Off} more than 3 cm off");
        parts.PixelAngle = 0.001f;
        var coarse = Compare(Drawn(), placed, 0.25);
        run.Check(coarse.Off <= coarse.Points / 100, $"at the detail a game's shadow has: {coarse.Off} of {coarse.Points} more than 25 cm off");
        parts.PixelAngle = 1e-9f;

        // One changed: what's there stays till the new one's in.
        var changed = placed.Select(o => o.Id == 7 ? o with { Options = ModelKinds.With(o, "ChassisColor", "Yellow") } : o).ToList();
        copies.Set(changed, only);
        copies.TakeIn();
        run.Check(Compare(Drawn(), placed, 0.03).Off <= 20, "one changed: all as they were till the new one's in");
        Settle();
        Frame();
        var after = Compare(Drawn(), changed, 0.03);
        run.Check(after.Off <= after.Points / 500, $"the change drawn: {after.Off} of {after.Points} off");

        // A thousand more of them cost only their copies.
        var many = Enumerable.Range(0, 1000).Select(k => placed[k % placed.Count] with { Id = 1000 + k, X = x0 + (k % 40 - 20) * 20.0, Z = z0 + (k / 40 - 12) * 20.0 }).ToList();
        copies.Set(many, only);
        Settle();
        run.Check(Megabytes() <= held + 1 && Count("_models") <= models, $"a thousand of them: {Megabytes()} MB (as {held} for {placed.Count})");
        var rows = Stopwatch.StartNew();
        copies.Set(many.Select(o => o.Id == 1500 ? o with { X = o.X + 1.0 } : o), only);
        copies.TakeIn();
        run.Note($"NOTE  one of the thousand moved: its tile's list again in {rows.Elapsed.TotalMilliseconds:0.0} ms");

        copies.Set([], only);
        var gone = Stopwatch.StartNew();
        while (Count("_dressed") > 0 && gone.Elapsed.TotalSeconds < 40)
        {
            Frame();
            Thread.Sleep(100);
        }

        run.Check(Count("_dressed") + Count("_models") + Count("_images") == 0 && Megabytes() == 0, $"none placed: all let go after {gone.Elapsed.TotalSeconds:0} s");
        Pipelines.Destroy(pipeline, layout);
        Gpu.Flush();
    }
}
