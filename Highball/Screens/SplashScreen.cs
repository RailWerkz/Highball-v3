using Brutal.ImGuiApi;
using Highball.App;
using Highball.Session;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using RailWerkz.UI.Anim;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The startup checks, one a frame so the screen keeps moving, each shown as it finishes: the GPU, the audio, the
/// interface sounds, and the session: a real server started on a thread, joined, sent a command and checked against,
/// exactly as single player and multiplayer will be. Then the main menu.
public sealed class SplashScreen : Screen
{
    /// Long enough to read the checks before moving on.
    private const double HoldAfter = 1.2;

    private Startup _startup = null!;
    private double _doneAt = -1.0;
    private double _enteredAt;
    private bool _leaving;

    private LocalSession? _check;
    private double _checkStart;

    public override void Enter()
    {
        var game = Game.Instance;
        _enteredAt = Tween.Now;
        AudioEngine.PlayMusic(MusicTrack.Menu);

        _startup = new Startup(
        [
            new("Display", _ => new(Startup.Status.Ok, game.GpuName)),
            new("Vulkan", _ => new(Startup.Status.Ok, game.ApiVersion)),
            new("Audio", _ => AudioEngine.Available ? new(Startup.Status.Ok, "OpenAL") : new(Startup.Status.Warn, "No device")),
            new("Interface sounds", _ =>
            {
                Sfx.Register();
                return new(Startup.Status.Ok, AudioEngine.Available ? "Loaded" : "Silent");
            }),
            new("Routes", _ =>
            {
                var routes = Routes.All();
                if (routes.Count == 0)
                    return new(Startup.Status.Warn, "None yet: bring v2's across with Highball.RouteTool");
                var world = Highball.Session.Route.RouteFiles.Exists(Routes.World) ? " (World among them)" : "";
                return new(Startup.Status.Ok, $"{routes.Count} found{world}");
            }),
            new("Session", CheckSession, Patience: 5.0),
        ]);
    }

    /// Starts a local server, joins it, renames its route and waits for the server to confirm it and its checksum to
    /// agree: the whole multiplayer path, on this machine, before the menu opens.
    private Startup.Result CheckSession(bool last)
    {
        if (_check is null)
        {
            _check = LocalSession.Start("Startup check", new SessionState { RouteTitle = "Check" });
            _checkStart = Tween.Now;
        }

        var client = _check.Client;
        client.Update();

        if (client.State is SessionClient.Phase.Refused or SessionClient.Phase.Disconnected)
            return Finish(new(Startup.Status.Fail, client.Reason ?? "Closed"));

        if (client.Joined && client.Confirmed.RouteTitle == "Check")
            client.Submit(new SetRouteTitle("Checked"), out _);

        if (client.Joined && client.Confirmed.RouteTitle == "Checked" && client.ChecksumsMatched > 0)
        {
            var ms = (Tween.Now - _checkStart) * 1000.0;
            return Finish(new(Startup.Status.Ok, $"Protocol {Protocol.Version}, server answered in {ms:0} ms"));
        }

        return last ? Finish(new(Startup.Status.Fail, "The local server didn't answer")) : new(Startup.Status.Wait, string.Empty);
    }

    private Startup.Result Finish(Startup.Result result)
    {
        _check?.Dispose();
        _check = null;
        return result;
    }

    public override void Exit() => _check?.Dispose();

    public override void Update(float dt)
    {
        if (!_startup.Done)
        {
            _startup.Advance(Tween.Now);
            if (_startup.Done)
                _doneAt = Tween.Now;
        }
        else if (!_leaving && Tween.Now - _doneAt >= HoldAfter)
        {
            _leaving = true;
            Game.Instance.Replace(new MainMenuScreen());
            switch (DevArgs.Open)
            {
                case "settings": Game.Instance.Push(new SettingsScreen()); break;
                case "credits": Game.Instance.Push(new CreditsScreen()); break;
                case "multiplayer": Game.Instance.Push(new MultiplayerScreen()); break;
                case "host": Game.Instance.Push(new MultiplayerScreen(MultiplayerScreen.Start.Host)); break;
                case "join": Game.Instance.Push(new MultiplayerScreen(MultiplayerScreen.Start.Join)); break;
                case "editor": RouteEditorMenuScreen.EditAlone(); break;
                case "hosteditor": Game.Instance.Push(new RouteEditorMenuScreen(RouteEditorMenuScreen.Start.Host)); break;
                case "joineditor": Game.Instance.Push(new RouteEditorMenuScreen(RouteEditorMenuScreen.Start.Join)); break;
            }
        }
    }

    public override void Draw(ImDrawListPtr draw, float2 size)
    {
        draw.AddRectFilled(new float2(0f, 0f), size, Background);

        var left = size.X * 0.5f - S(260f);
        var top = size.Y * 0.5f - S(150f);
        var appear = Tween.Progress(_enteredAt, 0.6f, Ease.OutCubic);

        Canvas.Text(draw, Heavy, S(64f), new float2(left, top - S(20f) * (1f - appear)), Text.Fade(appear), "HIGHBALL");
        Canvas.Spaced(draw, Medium, S(13f), new float2(left + S(3f), top + S(72f)), TextDim.Fade(appear), "STARTING UP", 0.3f);

        // The checks, each line lit as it finishes.
        var y = top + S(120f);
        for (var i = 0; i < _startup.Count; i++)
        {
            var finished = i < _startup.Current;
            var running = i == _startup.Current;
            var result = _startup.ResultOf(i);
            var color = !finished ? TextFaint : result.State switch
            {
                Startup.Status.Ok => Clear,
                Startup.Status.Warn => Caution,
                _ => Stop,
            };

            var pulse = running ? 0.5f + 0.5f * MathF.Sin((float)Tween.Now * 8f) : 1f;
            Canvas.Lamp(draw, new float2(left + S(6f), y + S(9f)), S(4f), color, finished || running ? pulse : 0.4f, finished);
            Canvas.Spaced(draw, Medium, S(13f), new float2(left + S(24f), y), finished ? Text : TextDim, _startup.Label(i).ToUpperInvariant(), 0.12f);
            if (finished)
                Canvas.Text(draw, Mono, S(13f), new float2(left + S(230f), y + S(1f)), TextDim, result.Value);
            y += S(28f);
        }

        var bar = new float2(left, y + S(16f));
        Canvas.SegmentBar(draw, bar, bar + new float2(S(520f), S(6f)), _startup.Progress, Accent);
    }
}
