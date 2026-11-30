using RailWerkz.Core.Settings;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The Anti-aliasing and Upscaling settings as the world takes them: what builds the full-size picture from the jittered frames (none,
/// our temporal anti-aliasing, AMD FSR or NVIDIA DLSS: only those this GPU can run offered, a saved one it can't taken as TAA), and how
/// much smaller than the screen the world's drawn for it to build up.
public static class Upscaling
{
    public const int Off = 0, Taa = 1, Fsr = 2, Dlss = 3;

    public static readonly string[] Names = ["OFF", "TAA", "FSR", "DLSS"];
    public static readonly string[] Steps = ["NATIVE", "QUALITY", "BALANCED", "PERFORMANCE"];

    /// The share of the screen's width and height the world's drawn at for each step: all of it, then 1/1.5, 1/1.7 and 1/2, as FSR's
    /// and DLSS's own steps are.
    private static readonly float[] Shares = [1f, 1f / 1.5f, 1f / 1.7f, 0.5f];

    /// Whether this GPU can run a choice.
    public static bool Offered(int mode) => mode switch
    {
        Off or Taa => true,
        Fsr => World.Fsr.Available,
        Dlss => Streamline.Ready,
        _ => false,
    };

    /// The choice the world runs with: the setting's, or TAA where that one can't run here.
    public static int Mode => Offered(Settings.Current.AntiAliasing) ? Settings.Current.AntiAliasing : Taa;

    /// The Upscaling setting's step.
    public static int Step => Math.Clamp(Settings.Current.Upscaling, 0, Shares.Length - 1);

    /// The share of the screen the world's drawn at: all of it with nothing building it up.
    public static float Share => Mode == Off ? 1f : Shares[Step];

    /// Whether FSR or DLSS builds the picture (they take one sample a pixel and their own jitter).
    public static bool External => Mode is Fsr or Dlss;

    /// The next choice offered from mode the way given (none past either end: it stays).
    public static int Next(int mode, int direction)
    {
        for (var next = mode + direction; next is >= Off and <= Dlss; next += direction)
            if (Offered(next))
                return next;
        return mode;
    }

    /// Sets what the frame's drawing depends on: one sample a pixel under FSR and DLSS (RenderTarget), and textures read as sharp as
    /// at full size for the share drawn (Texture2D). Before anything's drawn each frame.
    public static void Apply()
    {
        RenderTarget.OneSample = External;
        Texture2D.UpscaleLodBias = MathF.Log2(Share);
    }
}
