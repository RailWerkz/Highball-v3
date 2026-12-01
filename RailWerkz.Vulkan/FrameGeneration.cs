namespace RailWerkz.Vulkan;

/// Frame generation, by whichever of DLSS Frame Generation (Streamline) and FSR frame generation (FsrFrameGeneration) the Frame
/// generation setting picks and this GPU runs: a saved one it can't taken as the other, where that one runs. FSR's needs its own
/// swapchain, which Gpu makes when it's picked (and Streamline's again when it isn't).
public static class FrameGeneration
{
    public const int Off = 0, Dlss = 1, Fsr = 2;

    public static readonly string[] Names = ["OFF", "DLSS", "FSR"];

    /// The Frame generation setting, as the game has it (before the GPU's started, and each frame).
    public static int Setting { get; set; }

    /// Whether this GPU runs a choice.
    public static bool Offered(int mode) => mode switch
    {
        Off => true,
        Dlss => Streamline.FrameGenerationReady,
        Fsr => FsrFrameGeneration.Available,
        _ => false,
    };

    /// Whether this GPU runs either.
    public static bool Any => Offered(Dlss) || Offered(Fsr);

    /// The choice a setting runs as: itself, or where it can't run here, the other (or none).
    public static int Running(int setting) => Offered(setting) ? setting : setting == Off ? Off : Offered(Dlss) ? Dlss : Offered(Fsr) ? Fsr : Off;

    /// The choice running now.
    public static int Mode => Running(Setting);

    /// The next choice offered from mode, the way given (none past either end: it stays).
    public static int Next(int mode, int direction)
    {
        for (var k = mode + direction; k is >= Off and <= Fsr; k += direction)
            if (Offered(k))
                return k;
        return mode;
    }

    private static bool _generating;

    /// Whether frames are being generated this frame: set by the game before the frame's drawn, when the setting's on and what's on
    /// screen is the world (the camera, its depth and motion, and the picture without the interface); VSync's off while they are.
    public static bool Generating
    {
        get => _generating;
        set
        {
            _generating = value;
            Streamline.Generating = value && Mode == Dlss;
            FsrFrameGeneration.Generating = value && Mode == Fsr;
        }
    }

    /// Tells whichever's running whether to generate this frame (FSR's also the picture without the interface: Gpu.Hudless, drawn this
    /// frame while generating). Once a frame, before it's presented.
    public static void BeforePresent()
    {
        Streamline.SetFrameGeneration(Streamline.Generating);
        FsrFrameGeneration.Configure(Gpu.Hudless);
    }

    /// How many frames each frame drawn was presented as (itself and those made after it: 2 making one), while generating; else none.
    public static int Presented() => Mode switch
    {
        Dlss => Streamline.Presented(),
        Fsr => FsrFrameGeneration.Presented(),
        _ => 0,
    };
}
