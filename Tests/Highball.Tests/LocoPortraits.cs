using System.Numerics;
using System.Reflection;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using Highball.App;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.Vulkan;

namespace Highball.Tests;

/// Pictures of a locomotive on the route's track, 3840 x 2160, every graphics setting at its most but the trees (medium), the interface
/// left out: from each corner, and three in its cab. The settings are changed only while it runs.
public sealed class LocoPortraits(string name, string loco) : ITest
{
    public string Name => name;
    public TimeSpan Longest => TimeSpan.FromMinutes(14);

    private const int Width = 3840, Height = 2160;

    /// Open farmland, the player's own saved place.
    private static readonly ExtraBoardPlace Plymouth = new("Plymouth Diamond", 1024827.189, 483.979, 444090.095, 35.258f, -37.815f);

    /// The nearest place to where the route opened that's straight a good way each side of it, with no other track by it.
    private static (double X, double Y, double Z)? Straight(Run run, Railway railway, (double X, double Z) opened)
    {
        var found = new List<(double Far, (double X, double Y, double Z) At)>();
        foreach (var s in railway.Network.SegmentsNear(opened, 2500.0).Where(s => s.Part.Length > 90.0))
        {
            var leg = new Leg(s, true);
            for (var d = 45.0; d < s.Part.Length - 45.0; d += 20.0)
            {
                if (Enumerable.Range(-4, 9).Any(k => Railway.Curvature(leg, d + k * 10.0) > 1.0 / 20000.0))
                    continue;
                var p = railway.Place(leg, d).At;
                var far = Math.Sqrt((p.X - opened.X) * (p.X - opened.X) + (p.Z - opened.Z) * (p.Z - opened.Z));
                if (far > 120.0 && railway.Network.SegmentsNear((p.X, p.Z), 25.0).Count == 1)
                    found.Add((far, p));
            }
        }

        run.Note($"NOTE  {found.Count} straight, clear places");
        return found.Count > 0 ? found.MinBy(f => f.Far).At : null;
    }

    public IEnumerable<Step> Run(Run run)
    {
        var s = Settings.Current;
        var was = s.Clone();
        try
        {
            foreach (var step in Look(run, s))
                yield return step;
        }
        finally
        {
            s.CopyFrom(was);
        }
    }

    private static void Most(Settings s)
    {
        (s.Quality, s.ViewDistance) = (3, 40233.6f);
        (s.TerrainTextures, s.TrackTextures, s.RoadTextures, s.VehicleTextures) = (4096, 4096, 4096, 4096);
        (s.PlantTextures, s.SignageTextures, s.SolarTextures) = (Vegetation.TextureSizes[^1], SignMeshes.TextureSizes[^1], Sky.SolarSizes[^1]);
        (s.TreeDensity, s.TreeDistance, s.GrassDensity) = (1, 3, 4);
        (s.CloudQuality, s.AmbientOcclusion, s.HeatBlurQuality, s.SmokeQuality) = (3, 4, 3, 3);
        (s.VolumetricLights, s.Particles, s.LampShadows, s.WeatherQuality, s.WaterQuality) = (4, 4, 3, 3, 3);
        (s.LensFlare, s.Bloom, s.GodRays, s.SunShadows) = (true, true, true, true);
        (s.Upscaling, s.FrameGenerator) = (0, 0);
        s.AntiAliasing = AntiAliasing.Order.Last(AntiAliasing.Offered);
        // (Nothing of the interface's over the cab's controls, and the head held still.)
        (s.ControlHints, s.ControlSilhouettes, s.CabMotion) = (false, false, 0f);
        (s.SkyMonth, s.SkyDay) = (6, 21);
    }

    private IEnumerable<Step> Look(Run run, Settings s)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, before: () =>
                 {
                     Most(s);
                     run.Note($"NOTE  Anti-aliasing {AntiAliasing.Names[AntiAliasing.Mode]}, field of view {s.FieldOfView}, {s.SkyMonth}/{s.SkyDay} at {s.SkyHour:0.0} h");
                 }, loco: loco, place: (railway, opened) => Straight(run, railway, opened), start: Plymouth))
            yield return step;
        if (!scene.Ready)
            yield break;
        Input.LetGo();
        Window.SetWindowPos(Window.Find(), 0, 0, 0, Width, Height, 0x14);
        yield return Step.For(3.0);
        var drawn = ImGui.GetIO().DisplaySize;
        if (!run.Check((int)drawn.X == Width && (int)drawn.Y == Height, $"Drawn at {drawn.X} x {drawn.Y}"))
            yield break;

        var camera = Peek.Field<Camera>(scene.Screen, "_camera");
        var fly = Peek.Field<FlyCamera>(scene.Screen, "_fly");
        var source = scene.World.Terrain!.Source;
        var body = Peek.Field<List<VehiclePose>>(scene.Screen, "_poses").First(p => p.Vehicle == loco).Body;
        run.Note($"NOTE  Body at ({body.At.X:0.0}, {body.At.Y:0.0}, {body.At.Z:0.0})");

        // From body metres (X its left, Y up from the railhead, Z its front) to the world's.
        void Stand(Vector3 eye, Vector3 at)
        {
            var (e, t) = (Vector3.Transform(eye, body.Turn), Vector3.Transform(at, body.Turn));
            (camera.X, camera.Z) = source.FromRoute((body.At.X + e.X, body.At.Z + e.Z));
            camera.Y = body.At.Y + e.Y;
            var d = Vector3.Normalize(t - e);
            fly.Look(MathF.Atan2(d.X, -d.Z), MathF.Asin(d.Y), 1f, fly.Speed);
        }

        // The sun every half hour of the day (towards it), then the hour it's nearest behind a camera out that way (body's X, Z).
        var suns = new List<(float Hour, Vector3 To)>();
        for (var hour = 6f; hour <= 20.5f; hour += 0.5f)
        {
            s.SkyHour = hour;
            for (var k = 0; k < 3; k++)
                yield return Step.Next;
            var d = scene.World.Renderer!.Sky.RealSunDirection;
            suns.Add((hour, new Vector3(d.X, d.Y, d.Z)));
        }

        if (suns.MaxBy(p => MathF.Abs(p.To.Y)).To.Y < 0f)
            suns = [.. suns.Select(p => (p.Hour, -p.To))];
        void Sun(Vector3 from)
        {
            var out_ = Vector3.Normalize(Vector3.Transform(from, body.Turn));
            var best = suns.Where(p => p.To.Y is > 0.34f and < 0.72f).MaxBy(p => Vector3.Dot(Vector3.Normalize(new Vector3(p.To.X, 0f, p.To.Z)), out_));
            s.SkyHour = best.Hour;
            run.Note($"NOTE  Sun at {best.Hour:0.0} h, {MathF.Asin(best.To.Y) * 57.3f:0} degrees up, {Vector3.Dot(Vector3.Normalize(new Vector3(best.To.X, 0f, best.To.Z)), out_):0.00} behind the camera");
        }

        var first = true;
        foreach (var (shot, x, z, far) in new[] { ("01-front-left", 1f, 1f, 17.6f), ("02-front-right", -1f, 1f, 17.6f), ("03-rear-left", 1f, -1f, 17.6f),
                     ("04-rear-right", -0.62f, -1f, 18.2f), ("04b-rear-right", -0.8f, -1f, 15.2f) })
        {
            Sun(new Vector3(1.6f * x, 0f, z));
            Stand(new Vector3(8.6f * x, 2.7f, far * z), new Vector3(0f, 2.1f, 4.4f * z));
            // (The first longest: the plants, ground and 4K textures round it still coming in.)
            yield return Step.For(first ? 40.0 : 10.0);
            yield return Step.Until(() => scene.World.Ready, 120, "the ground in view to load");
            yield return Step.For(3.0);
            first = false;
            Save(run, scene.World.Renderer!, shot);
        }

        Input.Press(ImGuiKey._1);
        yield return Step.For(8.0);
        if (!run.Check(scene.Shown == "Cab", $"Cab view shown ({scene.Shown})"))
            yield break;
        var cab = Peek.Field<CabCamera>(scene.Screen, "_cab");
        var own = new Vector3(-0.991f, 3.734f, 7.62f);
        s.FieldOfView = 58f;
        // (High over the roof, so none of it's straight in; the inside brought up as a photographer would.)
        s.SkyHour = suns.MaxBy(p => p.To.Y).Hour;
        var bright = s.Exposure;
        yield return Step.For(8.0);
        foreach (var (shot, eye, at, zoom, exposure) in new[] {
                     ("05-behind-engineer", new Vector3(-0.72f, 4.08f, 6.76f), new Vector3(-0.85f, 3.40f, 9.0f), 1f, 1.7f),
                     ("05b-behind-engineer", new Vector3(-0.72f, 4.08f, 6.76f), new Vector3(-0.85f, 3.40f, 9.0f), 1f, 2.6f),
                     ("06-conductor-across", new Vector3(1.05f, 3.80f, 8.20f), new Vector3(-1.1f, 3.15f, 6.65f), 1f, 1.7f),
                     ("06b-conductor-across", new Vector3(1.05f, 3.80f, 8.20f), new Vector3(-1.1f, 3.15f, 6.65f), 1f, 2.6f),
                     ("07-console", new Vector3(-0.86f, 3.80f, 7.82f), new Vector3(-0.95f, 3.34f, 8.6f), 1.3f, 1.7f),
                     ("07b-console", new Vector3(-0.86f, 3.80f, 7.82f), new Vector3(-0.95f, 3.34f, 8.6f), 1.3f, 2.6f),
                     ("08-engineer-ceiling", new Vector3(0.15f, 3.75f, 7.45f), new Vector3(-1.35f, 4.08f, 7.75f), 1f, 1.7f),
                     ("08b-engineer-ceiling", new Vector3(0.15f, 3.75f, 7.45f), new Vector3(-1.35f, 4.08f, 7.75f), 1f, 2.6f),
                     ("09-conductor-ceiling", new Vector3(-0.25f, 3.75f, 7.55f), new Vector3(1.35f, 4.08f, 7.2f), 1f, 1.7f),
                     ("09b-conductor-ceiling", new Vector3(-0.25f, 3.75f, 7.55f), new Vector3(1.35f, 4.08f, 7.2f), 1f, 2.6f) })
        {
            var d = Vector3.Normalize(at - eye);
            s.Exposure = bright * exposure;
            Peek.Set(cab, "_stepTarget", eye - own);
            Peek.Set(cab, "_step", eye - own);
            Peek.Set(cab, "_turnTarget", MathF.Atan2(-d.X, d.Z));
            Peek.Set(cab, "_tiltTarget", MathF.Asin(d.Y));
            Peek.Set(cab, "_zoomTarget", zoom);
            yield return Step.For(6.0);
            Save(run, scene.World.Renderer!, shot);
        }

        run.Pass("Done");
    }

    /// The world as it was last drawn, whole and without the interface, copied off the GPU and written as a PNG.
    private static unsafe void Save(Run run, WorldRenderer renderer, string shot)
    {
        var size = new int2(Width, Height);
        var format = Gpu.SwapchainFormat;
        using var image = Gpu.CreateImage(new ImageEx.CreateInfo
        {
            Name = "test.picture",
            ImageType = VkImageType._2D,
            ImageFormat = format,
            ImageExtent = new VkExtent3D { Width = size.X, Height = size.Y, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            ImageInitialLayout = VkImageLayout.Undefined,
            AllocPreference = MemoryPreference.PreferGpu,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,
        });
        var range = Subresources.Full(VkImageAspectFlags.ColorBit);
        using var view = image.CreateImageView(VkImageViewType._2D, range, Gpu.Device.VkAllocator);
        var pass = Gpu.CreatePresentPass(format, VkImageLayout.TransferSrcOptimal);
        var attachment = view.VkImageView;
        var info = new VkFramebufferCreateInfo { RenderPass = pass, AttachmentCount = 1, Attachments = &attachment, Width = size.X, Height = size.Y, Layers = 1 };
        var framebuffer = Gpu.Device.CreateFramebuffer(in info, Gpu.Device.VkAllocator);
        using var copy = Buffers.Create((long)size.X * size.Y * 4, VkBufferUsageFlags.TransferDstBit, MemoryPreference.PreferCpu, "test.picture.pixels");
        Gpu.WaitIdle();
        Gpu.Submit(cmd =>
        {
            var clear = new VkClearValue();
            clear.Color.Float32 = new float4(0f, 0f, 0f, 1f);
            var begin = new VkRenderPassBeginInfo { RenderPass = pass, Framebuffer = framebuffer, RenderArea = new VkRect2D(size.X, size.Y), ClearValueCount = 1, ClearValues = &clear };
            cmd.BeginRenderPass(in begin, VkSubpassContents.Inline);
            renderer.CompositePlain(cmd, size);
            cmd.EndRenderPass();
            Gpu.Barrier(cmd, image.VkImage, range, VkImageLayout.TransferSrcOptimal, VkImageLayout.TransferSrcOptimal,
                VkPipelineStageFlags.ColorAttachmentOutputBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.ColorAttachmentWriteBit, VkAccessFlags.TransferReadBit);
            var region = new VkBufferImageCopy
            {
                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                ImageExtent = new VkExtent3D { Width = size.X, Height = size.Y, Depth = 1 },
            };
            cmd.CopyImageToBuffer(image.VkImage, VkImageLayout.TransferSrcOptimal, copy.VkBuffer, [region]);
        });
        Gpu.Device.DestroyFramebuffer(framebuffer, Gpu.Device.VkAllocator);
        Gpu.Device.DestroyRenderPass(pass, Gpu.Device.VkAllocator);
        var pixels = new byte[size.X * size.Y * 4];
        Buffers.Invalidate(copy);
        using (var mapped = copy.Map())
            mapped.AsSpan()[..pixels.Length].CopyTo(pixels);
        if (format != VkFormat.B8G8R8A8UNorm)
            for (var i = 0; i < pixels.Length; i += 4)
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        var path = Path.Combine(run.Folder, shot + ".png");
        var png = typeof(Screenshot).GetMethod("Png", BindingFlags.Static | BindingFlags.NonPublic)!;
        File.WriteAllBytes(path, (byte[])png.Invoke(null, [pixels, size.X, size.Y])!);
        run.Note($"SHOT  {path} ({format}, GPU {Game.Instance.GpuMs:0} ms a frame)");
    }
}
