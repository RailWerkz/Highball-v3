using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using RailWerkz.Core.Logging;
using RailWerkz.UI;
using RailWerkz.Vulkan;

namespace Highball.Screens;

/// Every vehicle's picture from the side, in its livery, made from its own model (Tools/Vehicles/pictures.py: Pictures beside its
/// Vehicle.xml, each so many pixels a metre), read a few a frame as they're first wanted; none where there's no file.
public static class VehiclePictures
{
    /// How tall each picture is (metres), and how many are read a frame.
    public const float Tall = 5.9f;
    private const int ReadAFrame = 2;

    private static readonly Dictionary<string, (ImTextureRef Ref, int From)?> Read = new(StringComparer.OrdinalIgnoreCase);
    private static (int Frame, int Read) _now;

    /// A car drawn standing in a box, so many pixels to its metre, its foot at the box's foot; its front at the left, or the right (an
    /// engine's other side; any other car's the same either way); tipped up at its right end by so much (radians). Whether it had a picture to draw (or one's still to be read).
    public static bool Draw(ImDrawListPtr draw, TrainCar car, float2 foot, float metre, bool frontRight = false, float tip = 0f)
    {
        var model = car.Livery.Model;
        var name = Path.GetFileNameWithoutExtension(model) + (frontRight && car.Def.Kind == VehicleKind.Locomotive ? "_right" : "");
        if (Of(model, name) is not { } picture)
            return !Read.TryGetValue(model + name, out var known) || known is not null;
        var (along, up) = (new float2(MathF.Cos(tip), -MathF.Sin(tip)) * (float)car.Def.Length * metre, new float2(-MathF.Sin(tip), -MathF.Cos(tip)) * Tall * metre);
        if (picture.From >= ImGui.GetFrameCount())
            return true;
        if (tip != 0f)
            draw.AddImageQuad(picture.Ref, foot + up, foot + up + along, foot + along, foot, new float2(0f, 0f), new float2(1f, 0f), new float2(1f, 1f), new float2(0f, 1f), Rgba.White);
        else
            draw.AddImage(picture.Ref, foot - new float2(0f, Tall * metre), foot + new float2((float)car.Def.Length * metre, 0f), null, null, Rgba.White);
        return true;
    }

    private static (ImTextureRef Ref, int From)? Of(string model, string name)
    {
        if (Read.TryGetValue(model + name, out var known))
            return known;
        var frame = ImGui.GetFrameCount();
        if (_now.Frame != frame)
            _now = (frame, 0);
        if (_now.Read >= ReadAFrame)
            return null;
        _now.Read++;
        (ImTextureRef, int)? made = null;
        try
        {
            if (FileOf(model, name) is { } path)
            {
                using var image = Brutal.StbApi.Stb.Load(path, 4);
                var texture = Texture2D.FromPixels(image.Width, image.Height, image.AsSpan(), false, true, name: name, later: true);
                made = (Game.Instance.AddTexture(texture), frame);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            Log.Warn($"Vehicle pictures: {name}: {e.Message}");
        }

        Read[model + name] = made;
        return made;
    }

    /// The picture's file: in Pictures, in the nearest folder over the model that has one.
    private static string? FileOf(string model, string name)
    {
        for (var folder = Path.GetDirectoryName(Path.Combine(VehicleLibrary.Folder, model)); folder is not null && folder.Length > VehicleLibrary.Folder.Length; folder = Path.GetDirectoryName(folder))
            if (Path.Combine(folder, "Pictures", name + ".png") is var path && File.Exists(path))
                return path;
        return null;
    }
}
