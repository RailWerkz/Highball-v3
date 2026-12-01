using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using RailWerkz.Core.Logging;
using RailWerkz.UI;
using RailWerkz.Vulkan;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F12 in a game: how it's running, as text down the top right corner: the frame rate (over the last second; generating frames, the
/// frames shown besides, drawn and made) and its 1% low (the
/// slowest hundredth of the last thousand frames), the GPU and the API it's driven through, the GPU's memory and the game's, and what a
/// frame costs the GPU and the CPU. Each figure coloured from green to red by how near it is to holding the game back (the frame
/// rate against the monitor's refresh, the frame costs against a refresh's time, the memory against how much there is); under them,
/// what each timed part of the frame costs the GPU (Game.GpuPasses), in the order they were first timed. Read twice a second, so it can
/// be read. With a train being driven, the audit: the train driven at AuditSpeed, following it, through each of the runs to compare
/// (Runs: frame generation off and on, over the anti-aliasing it's most used with) in turn, the one on shown at the top: settled
/// (SettleSeconds, and at its speed), measured (MeasureSeconds), then held with that run's averages shown to be screenshot (and
/// written to the log) until the next's asked for.
public sealed class PerformanceOverlay
{
    private bool _shown;

    /// The last frames' times (milliseconds), oldest overwritten first, and how many there are.
    private readonly float[] _frames = new float[1000];
    private readonly float[] _sorted = new float[1000];
    private int _at, _count;

    /// What's shown (each row's name, its figure, and how bad it is: 0 good to 1 bad, none for one that's neither), and when it's next
    /// read.
    private (string Name, string Value, float? Bad)[] _rows = [];
    private double _readAt;

    /// The runs the audit compares, in order: each one's name, the Anti-aliasing setting, the Upscaling step (World.Upscaling) and the
    /// Frame generation setting.
    private static readonly (string Name, int Mode, int Step, bool Generate)[] Runs =
    [
        ("1a", World.Upscaling.Taa, 0, false), ("1b", World.Upscaling.Taa, 0, true),
        ("2a", World.Upscaling.Dlss, 1, false), ("2b", World.Upscaling.Dlss, 1, true),
        ("3a", World.Upscaling.Fsr, 1, false), ("3b", World.Upscaling.Fsr, 1, true),
    ];

    private int _run = -1;

    /// Where the audit is: not running, settling into a run, measuring it, or done with it (its averages shown, waiting for the next).
    private enum AuditStep { None, Settling, Measuring, Done }

    private AuditStep _audit;
    private double _stepAt;
    private bool _begin, _stop, _hasTrain;
    private float _speed;

    /// What's measured of the run: each frame's time, and the sums of what the GPU and CPU took and each timed part.
    private readonly List<float> _measured = [];
    private double _gpuSum, _cpuSum;
    private readonly Dictionary<string, double> _passSums = [];

    /// How fast the audit drives the train (15 mph, in m/s), how long each run's let settle before it's measured, and how long it's
    /// measured (seconds).
    private const float AuditSpeed = 15f * 0.44704f;
    private const double SettleSeconds = 8.0, MeasureSeconds = 20.0;

    private static readonly Rgba Good = Rgba.Hex(0x3DDC97), Middling = Rgba.Hex(0xFFD23F), Bad = Rgba.Hex(0xFF5A5F);
    private const double Gigabyte = 1024.0 * 1024.0 * 1024.0;

    /// Once a frame: F12 shows or hides it; the frame's time kept (and measured, in an audit); twice a second, shown, its figures read.
    public void Update()
    {
        if (ImGui.IsKeyPressed(ImGuiKey.F12, false))
            (_shown, _readAt) = (!_shown, 0.0);
        var frame = ImGui.GetIO().DeltaTime * 1000f;
        _frames[_at] = frame;
        _at = (_at + 1) % _frames.Length;
        _count = Math.Min(_count + 1, _frames.Length);
        if (_audit == AuditStep.Measuring)
        {
            _measured.Add(frame);
            (_gpuSum, _cpuSum) = (_gpuSum + Game.Instance.GpuMs, _cpuSum + Game.Instance.CpuMs);
            foreach (var (name, ms) in Game.Instance.GpuPasses)
                _passSums[name] = _passSums.GetValueOrDefault(name) + ms;
        }

        if (!_shown || _audit == AuditStep.Done || ImGui.GetTime() < _readAt)
            return;
        _readAt = ImGui.GetTime() + 0.5;
        Read();
    }

    /// Sets an audit run's settings.
    private void Use(int run)
    {
        _run = run;
        var s = RailWerkz.Core.Settings.Settings.Current;
        (s.AntiAliasing, s.Upscaling, s.FrameGeneration, _readAt) = (Runs[run].Mode, Runs[run].Step, Runs[run].Generate, 0.0);
    }

    /// Once a frame, with the train being driven (if there is one), this player's controls for it and the driving HUD: in an audit, the
    /// train driven at AuditSpeed (forward, its brakes let off; notched up under it, let coast or held by its dynamic brake over it),
    /// followed, and the audit stepped on as each run settles and is measured. releaseHandbrakes: lets the train's handbrakes off.
    public void Drive(Train? train, TrainControls c, DriveHud hud, Action releaseHandbrakes)
    {
        _hasTrain = train is not null;
        if (train is null)
        {
            (_audit, _begin, _stop) = (AuditStep.None, false, false);
            return;
        }

        if (_stop)
        {
            // (The audit over: the train let coast and its brake put on to stop it.)
            (c.Notch, c.Dynamic, c.Automatic, _stop) = (0, 0.0, 0.5, false);
            return;
        }

        if (_begin)
        {
            _begin = false;
            releaseHandbrakes();
            hud.Follow = true;
            Use(0);
            (_audit, _stepAt) = (AuditStep.Settling, ImGui.GetTime());
        }

        if (_audit == AuditStep.None)
            return;
        _speed = (float)Math.Abs(train.Speed);
        (c.Reverser, c.Automatic, c.Independent, c.Emergency) = (1, 0.0, 0.0, false);
        if (_speed < AuditSpeed - 0.3f)
            (c.Notch, c.Dynamic) = (_speed < AuditSpeed * 0.7f ? 6 : 3, 0.0);
        else if (_speed > AuditSpeed + 0.6f)
            (c.Notch, c.Dynamic) = (0, 0.3);
        else if (_speed > AuditSpeed + 0.2f)
            (c.Notch, c.Dynamic) = (0, 0.0);

        var since = ImGui.GetTime() - _stepAt;
        if (_audit == AuditStep.Settling && since >= SettleSeconds && Math.Abs(_speed - AuditSpeed) < 0.45f)
        {
            (_audit, _stepAt, _gpuSum, _cpuSum) = (AuditStep.Measuring, ImGui.GetTime(), 0.0, 0.0);
            _measured.Clear();
            _passSums.Clear();
        }
        else if (_audit == AuditStep.Measuring && since >= MeasureSeconds && _measured.Count > 0)
            Finish();
    }

    /// The run measured: its averages shown (held there till the next run) and written to the log.
    private void Finish()
    {
        var n = _measured.Count;
        var mean = _measured.Average();
        _measured.Sort();
        var slowest = _measured[Math.Clamp((int)Math.Ceiling(n * 0.99) - 1, 0, n - 1)];
        var (fps, low) = (1000f / mean, slowest > 0f ? 1000f / slowest : 0f);
        var (gpu, cpu) = ((float)(_gpuSum / n), (float)(_cpuSum / n));
        var passes = Game.Instance.GpuPasses.Select(p => (p.Name, (float)(_passSums.GetValueOrDefault(p.Name) / n))).ToList();
        _audit = AuditStep.Done;
        _rows = Rows(fps, low, gpu, cpu, passes);
        var c = CultureInfo.InvariantCulture;
        Log.Info(string.Create(c, $"Audit run {Runs[_run].Name} ({RunName()}): {fps:0.0} fps, shown {fps * Math.Max(_presentedEach, 1):0.0}, 1% low {low:0.0}, GPU {gpu:0.00} ms, CPU {cpu:0.00} ms; ")
                 + string.Join(", ", passes.Select(p => string.Create(c, $"{p.Name} {p.Item2:0.00}"))));
    }

    private void Read()
    {
        // (The frame rate over the last second's frames; the 1% low from the slowest hundredth of all those kept.)
        var (frames, spent) = (0, 0f);
        while (frames < _count && spent < 1000f)
            spent += _frames[(_at - 1 - frames++ + _frames.Length) % _frames.Length];
        var fps = spent > 0f ? frames * 1000f / spent : 0f;
        Array.Copy(_frames, _sorted, _count);
        Array.Sort(_sorted, 0, _count);
        var slowest = _sorted[Math.Clamp((int)Math.Ceiling(_count * 0.99) - 1, 0, _count - 1)];
        var low = slowest > 0f ? 1000f / slowest : 0f;

        // (Generating frames: how many each drawn frame's presented as.)
        _presentedEach = Streamline.Presented();
        _rows = Rows(fps, low, Game.Instance.GpuMs, Game.Instance.CpuMs, Game.Instance.GpuPasses);
    }

    /// How many frames each drawn frame was presented as when last read (2 generating one between; none not generating).
    private int _presentedEach;

    /// What's shown for these figures: the run, the audit's step in one, the figures and the machine's, each timed part.
    private (string, string, float?)[] Rows(float fps, float low, float gpu, float cpu, IEnumerable<(string Name, float Milliseconds)> passes)
    {
        var c = CultureInfo.InvariantCulture;
        var refresh = (float)Game.Instance.RefreshRate;
        var budget = 1000f / refresh;
        var (used, available) = Gpu.VideoMemory();
        var ram = Environment.WorkingSet;
        var installed = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var since = ImGui.GetTime() - _stepAt;
        string? audit = _audit switch
        {
            AuditStep.Settling when since < SettleSeconds => string.Create(c, $"SETTLING {Math.Ceiling(SettleSeconds - since):0}s"),
            AuditStep.Settling => string.Create(c, $"REACHING 15 MPH ({_speed / 0.44704f:0})"),
            AuditStep.Measuring => string.Create(c, $"MEASURING {Math.Ceiling(MeasureSeconds - since):0}s"),
            AuditStep.Done => "TAKE SCREENSHOT",
            _ => null,
        };
        return
        [
            ("RUN", (_run >= 0 ? $"{Runs[_run].Name} " : "") + RunName(), null),
            .. audit is null ? [] : new (string, string, float?)[] { ("AUDIT", audit, null) },
            ("FPS", string.Create(c, $"{fps:0}"), Scale(fps, refresh * 0.95f, refresh * 0.5f)),
            .. Streamline.Generating && _presentedEach > 1
                ? new (string, string, float?)[] { ("SHOWN FPS", string.Create(c, $"{fps * _presentedEach:0}"), Scale(fps * _presentedEach, refresh * 0.95f, refresh * 0.5f)) }
                : [],
            ("1% LOW", string.Create(c, $"{low:0}"), Scale(low, refresh * 0.8f, refresh * 0.4f)),
            ("GPU", Gpu.Name, null),
            ("API", $"Vulkan {Gpu.ApiVersion}", null),
            ("VRAM", string.Create(c, $"{used / Gigabyte:0.0} / {available / Gigabyte:0.0} GB"), available > 0 ? Scale((float)used / available, 0.7f, 0.95f) : null),
            ("RAM", string.Create(c, $"{ram / Gigabyte:0.0} GB"), installed > 0 ? Scale((float)ram / installed, 0.5f, 0.85f) : null),
            ("GPU TIME", string.Create(c, $"{gpu:0.0} ms"), Scale(gpu, budget * 0.6f, budget)),
            ("CPU TIME", string.Create(c, $"{cpu:0.0} ms"), Scale(cpu, budget * 0.6f, budget)),
            .. passes.Select(p => (p.Name.ToUpperInvariant(), string.Create(c, $"{p.Milliseconds:0.00} ms"), (float?)null)),
        ];
    }

    /// The anti-aliasing the world's running with (its fallback, where the setting's can't run here), its step, and frame generation
    /// when frames are being generated.
    private static string RunName() => (World.Upscaling.Temporal
        ? $"{World.Upscaling.Names[World.Upscaling.Mode]} {World.Upscaling.Steps[World.Upscaling.Step]}"
        : World.Upscaling.Names[World.Upscaling.Mode]) + (Streamline.Generating ? " + FRAME GEN" : "");

    /// How far a figure's gone from good to bad (0 at good or better, 1 at bad or worse; either way round).
    private static float Scale(float value, float good, float bad) => Math.Clamp((value - good) / (bad - good), 0f, 1f);

    /// Shown: a card in the top right corner of a view so big, its rows down it, each name dim on the left, its figure coloured on the
    /// right; in as many columns side by side as it takes to fit the view's height. Under them, with a train being driven, the audit's
    /// button: begin it, stop it, or (a run done) go on to the next run, or finish after the last.
    public void Draw(ImDrawListPtr draw, float2 size)
    {
        if (!_shown || _rows.Length == 0)
            return;
        var (font, height, line, pad, gap, margin) = (MonoBold, S(12f), S(15f), S(12f), S(14f), S(16f));
        var button = _hasTrain ? S(34f) : 0f;
        var names = _rows.Max(r => Canvas.TextSize(font, height, r.Name).X);
        var values = _rows.Max(r => Canvas.TextSize(font, height, r.Value).X);
        var column = names + gap + values;
        var perColumn = Math.Max(1, (int)((size.Y - margin * 2f - pad * 2f - button) / line));
        var columns = (_rows.Length + perColumn - 1) / perColumn;
        perColumn = (_rows.Length + columns - 1) / columns;
        var cardSize = new float2(columns * column + (columns - 1) * gap * 2f + pad * 2f, perColumn * line + pad * 2f + button);
        var min = new float2(size.X - margin - cardSize.X, margin);
        draw.AddRectFilled(min, min + cardSize, Surface.WithAlpha(0.9f), S(6f));
        draw.AddRect(min, min + cardSize, Stroke, S(6f));
        for (var k = 0; k < _rows.Length; k++)
        {
            var (name, value, bad) = _rows[k];
            var left = min.X + pad + k / perColumn * (column + gap * 2f);
            var y = min.Y + pad + k % perColumn * line;
            var colour = bad is { } t ? t < 0.5f ? Rgba.Mix(Good, Middling, t * 2f) : Rgba.Mix(Middling, Bad, t * 2f - 1f) : Text;
            Canvas.Text(draw, font, height, new float2(left, y), TextDim, name);
            Canvas.Text(draw, font, height, new float2(left + column, y), colour, value, Align.Right);
        }

        if (!_hasTrain)
            return;
        var (right, buttonLeft) = (min.X + cardSize.X - pad, min.X + pad);
        var label = _audit switch
        {
            AuditStep.None => "BEGIN AUDIT",
            AuditStep.Done => _run == Runs.Length - 1 ? "FINISH" : "NEXT RUN",
            _ => "STOP AUDIT",
        };
        ImGui.SetNextWindowPos(new float2(buttonLeft, min.Y + cardSize.Y - pad - S(26f)), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        if (ImGui.Begin("##audit", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
                                   ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoBackground))
        {
            if (ImGui.Button(label, new float2(right - buttonLeft, S(26f))))
            {
                if (_audit == AuditStep.None)
                    _begin = true;
                else if (_audit == AuditStep.Done && _run < Runs.Length - 1)
                {
                    Use(_run + 1);
                    (_audit, _stepAt) = (AuditStep.Settling, ImGui.GetTime());
                }
                else
                    (_audit, _stop) = (AuditStep.None, true);
            }
        }

        ImGui.End();
        ImGui.PopStyleVar();
    }
}
