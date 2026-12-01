using RailWerkz.Core.Settings;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The Anti-aliasing and Upscaling settings as the world takes them: how the picture's edges are smoothed (none; multisampled, each
/// pixel's edges sampled 2, 4 or 8 times; or built up over jittered frames by our temporal anti-aliasing, AMD FSR or NVIDIA DLSS: only
/// those this GPU can run offered, a saved one it can't taken as TAA), and, built over frames, how much smaller than the screen the
/// world's drawn for it to build up. One or the other, as most games have it: over frames the world's drawn one sample a pixel.
public static class AntiAliasing
{
    public const int Off = 0, Taa = 1, Fsr = 2, Dlss = 3, Msaa2 = 4, Msaa4 = 5, Msaa8 = 6;

    public static readonly string[] Names = ["OFF", "TAA", "FSR", "DLSS", "MSAA 2X", "MSAA 4X", "MSAA 8X"];
    public static readonly string[] Steps = ["NATIVE", "QUALITY", "BALANCED", "PERFORMANCE"];

    /// The choices in the order they're offered: the least smoothing to the most built up.
    public static readonly int[] Order = [Off, Msaa2, Msaa4, Msaa8, Taa, Fsr, Dlss];

    /// The share of the screen's width and height the world's drawn at for each step: all of it, then 1/1.5, 1/1.7 and 1/2, as FSR's
    /// and DLSS's own steps are.
    private static readonly float[] Shares = [1f, 1f / 1.5f, 1f / 1.7f, 0.5f];

    /// Whether this GPU can run a choice (multisampled, it takes the most samples it can up to those: RenderTarget.Samples).
    public static bool Offered(int mode) => mode switch
    {
        Off or Taa or Msaa2 or Msaa4 or Msaa8 => true,
        Fsr => World.Fsr.Available,
        Dlss => Streamline.DlssReady,
        _ => false,
    };

    /// The choice the world runs with: the setting's, or TAA where that one can't run here.
    public static int Mode => Offered(Settings.Current.AntiAliasing) ? Settings.Current.AntiAliasing : Taa;

    /// Whether the picture's built up over jittered frames (TAA, FSR or DLSS): the world jittered, history kept, Upscaling taken.
    public static bool Temporal => Mode is Taa or Fsr or Dlss;

    /// Whether FSR or DLSS builds the picture (they take their own jitter).
    public static bool External => Mode is Fsr or Dlss;

    /// The Upscaling setting's step.
    public static int Step => Math.Clamp(Settings.Current.Upscaling, 0, Shares.Length - 1);

    /// The share of the screen the world's drawn at: all of it unless it's built up over frames.
    public static float Share => Temporal ? Shares[Step] : 1f;

    /// Samples a pixel the world's drawn with.
    private static int Samples => Mode switch { Msaa2 => 2, Msaa4 => 4, Msaa8 => 8, _ => 1 };

    /// The next choice offered from mode the way given in Order (none past either end: it stays).
    public static int Next(int mode, int direction)
    {
        for (var k = Array.IndexOf(Order, mode) + direction; k >= 0 && k < Order.Length; k += direction)
            if (Offered(Order[k]))
                return Order[k];
        return mode;
    }

    /// Sets what the frame's drawing depends on: the samples a pixel (RenderTarget), and textures read as sharp as at full size for
    /// the share drawn (Texture2D). Before anything's drawn each frame.
    public static void Apply()
    {
        RenderTarget.Wanted = Samples;
        Texture2D.UpscaleLodBias = MathF.Log2(Share);
    }
}
