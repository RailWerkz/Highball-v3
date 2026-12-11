using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// A dispatcher in a game played with others: the division they're logged into (none yet: null), and the player they are. Every board of
/// the program's shares the one.
public sealed class DispatchLogin(Func<int> player)
{
    public string? Division;

    public int Player => player();
}

/// In a game played with others: logging into a division, and activating its subdivisions, each one dispatcher's at a time (Dispatchers).
/// In the game, a subdivision nobody has can be worked without; outside it, nothing's shown till a division's logged into, and only
/// what's been activated is worked, the rest watched. And outside it, the game to join picked (by the local network, or its address).
public sealed partial class DispatchBoard
{
    private string LoginWindow => $"Log In###dispatchlogin{_id}";
    private string SubdivisionsWindow => $"SUBDIVISIONS###dispatchsubdivisions{_id}";
    private string ConnectWindow => $"Connect###dispatchconnect{_id}";

    /// This dispatcher, in a game played with others (none, alone or not connected).
    public DispatchLogin? Login { get; set; }

    /// Outside the game: another game joined (its address and port), and left again (none: it's not joined one).
    public Action<string, int>? Connect { get; init; }
    public Action? Disconnect { get; set; }

    /// The division picked in the login window (none: it's not open); whether the subdivisions are shown; the game being picked.
    private string? _loggingIn;
    private bool _subdivisions;
    private ConnectDraft? _connecting;

    /// Outside the game, with a division to log into first.
    private bool LoggedOut => outside > 0 && Login is { Division: null };

    /// The divisions a page can be seen of.
    private bool Seen(int page) => outside == 0 || Login is not { } login || _regions.Exists(r => r.Heading == login.Division && r.Pages.Contains(page));

    private List<string> SubdivisionsOf(string division) =>
        [.. _regions.Where(r => r.Heading == division).SelectMany(r => r.Pages).Select(k => _subdivisionOf[k]).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    private void LoginMenus(Simulation? simulation, Func<Command, string?> send)
    {
        if (Login is { } login && simulation is not null)
        {
            if (login.Division is null)
            {
                if (ImGui.MenuItem("LOG IN"))
                    _loggingIn = _loggingIn is null ? "" : null;
            }
            else
            {
                if (ImGui.MenuItem("SUBDIVISIONS"))
                    _subdivisions = !_subdivisions;
                if (ImGui.MenuItem("LOG OUT"))
                {
                    foreach (var subdivision in simulation.Dispatchers.Had.Where(h => h.Value.Player == login.Player).Select(h => h.Key).ToList())
                        Send(send, new SubdivisionCommand(subdivision, false, ""), subdivision);
                    login.Division = null;
                }
            }
        }

        if (Connect is not null && ImGui.MenuItem("CONNECT"))
            ShowConnect(_connecting is null);
        if (Disconnect is not null && ImGui.MenuItem("DISCONNECT"))
            Disconnect();
    }

    private void LoginWindows(float2 size, Simulation? simulation, Func<Command, string?> send)
    {
        if (Login is { } login && simulation is not null)
        {
            if (login.Division is null)
                _subdivisions = false;
            else
                _loggingIn = null;
            if (_loggingIn is not null)
                LogIn(size, login);
            if (_subdivisions && login.Division is { } division)
                SubdivisionRows(size, division, login.Player, simulation, send);
        }

        if (_connecting is { } draft)
            Connecting(size, draft);
    }

    private void LogIn(float2 size, DispatchLogin login)
    {
        if (_regions.Count == 0)
            return;
        if (!_regions.Exists(r => r.Heading == _loggingIn))
            _loggingIn = _regions[0].Heading;
        Kept();
        ImGui.SetNextWindowPos(_at + size * 0.5f, ImGuiCond.Appearing, new float2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new float2(S(400f), 0f));
        var open = true;
        if (ImGui.Begin(LoginWindow, ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoSavedSettings))
        {
            Pick("Division", _loggingIn!, [.. _regions.Select(r => r.Heading)], S(80f), d => _loggingIn = d);
            var button = new float2(-1f, S(34f));
            if (ImGui.Button("Log In", button))
                (login.Division, _subdivisions, open) = (_loggingIn, true, false);
            if (ImGui.Button("Cancel", button))
                open = false;
        }

        ImGui.End();
        if (!open)
            _loggingIn = null;
    }

    /// The division's subdivisions: who has each, and those nobody has to be activated, this dispatcher's own let go of.
    private void SubdivisionRows(float2 size, string division, int player, Simulation simulation, Func<Command, string?> send)
    {
        Kept();
        ImGui.SetNextWindowPos(_at + size * 0.5f, ImGuiCond.Appearing, new float2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new float2(S(620f), S(260f)), ImGuiCond.FirstUseEver);
        var open = true;
        if (ImGui.Begin(SubdivisionsWindow, ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.MenuBar))
        {
            open &= !CloseMenu();
            if (BeginRows("##subdivisions", ("SUBDIVISION", 1f), ("DISPATCHER", 1f), ("", 0f)))
            {
                foreach (var subdivision in SubdivisionsOf(division))
                {
                    var had = simulation.Dispatchers.Had.TryGetValue(subdivision, out var who);
                    var mine = had && who.Player == player;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.Text(subdivision);
                    Cell(had ? Dispatchers.NameOf(who) : "");
                    ImGui.TableNextColumn();
                    ImGui.BeginDisabled(had && !mine);
                    if (ImGui.Button($"{(mine ? "DEACTIVATE" : "ACTIVATE")}##{subdivision}", new float2(S(110f), 0f)))
                        Send(send, new SubdivisionCommand(subdivision, !mine, DispatcherName), subdivision);
                    ImGui.EndDisabled();
                }

                ImGui.EndTable();
            }
        }

        ImGui.End();
        if (!open)
            _subdivisions = false;
    }

    /// Why this dispatcher can't give a command: somebody else has the subdivision, or (outside the game) they haven't activated it.
    private string? Barred(Command command, Simulation simulation)
    {
        if (Login is not { } login || _copy is not { } copy)
            return null;
        var dispatchers = simulation.Dispatchers;
        if (dispatchers.Refuses(command, login.Player, copy, simulation.Signals, simulation.Trains) is { } had)
            return had;
        if (outside == 0)
            return null;
        var on = Dispatchers.SubdivisionsOf(command, copy, simulation.Signals, simulation.Trains).Where(s => _subdivisionOf.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
        var not = on.FindAll(s => dispatchers.PlayerOf(s) != login.Player);
        return not.Count == 0 || Dispatchers.OfTrain(command) is not null && not.Count < on.Count ? null : $"The {not[0]} isn't activated";
    }

    // --- The game to join. ---

    private sealed class ConnectDraft : IDisposable
    {
        public readonly LanServers Lan = new();
        public ImInputString Address = Filled("", 45), Port = Filled(Protocol.DefaultPort.ToString(CultureInfo.InvariantCulture), 5);
        public (string, int)? Picked;

        public void Dispose() => Lan.Dispose();
    }

    private void ShowConnect(bool shown)
    {
        if (shown == _connecting is not null)
            return;
        _connecting?.Dispose();
        _connecting = shown ? new ConnectDraft() : null;
    }

    /// Done with: what it's opened let go of.
    public void Close() => ShowConnect(false);

    private void Connecting(float2 size, ConnectDraft draft)
    {
        Kept();
        ImGui.SetNextWindowPos(_at + size * 0.5f, ImGuiCond.Appearing, new float2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new float2(S(560f), S(340f)), ImGuiCond.FirstUseEver);
        var open = true;
        if (ImGui.Begin(ConnectWindow, ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var connect = false;
            var room = ImGui.GetContentRegionAvail();
            room.Y -= ImGui.GetFrameHeightWithSpacing() * 4f;
            if (room.X > S(40f) && room.Y > S(40f))
            {
                if (ImGui.BeginChild("##games", room) && BeginRows("##lan", ("SERVER", 1f), ("ROUTE", 1f), ("PLAYERS", 0f)))
                {
                    foreach (var server in draft.Lan.Heard())
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.BeginDisabled(!server.Compatible);
                        if (ImGui.Selectable($"{server.Name}##{server.Address}:{server.Port}", draft.Picked == (server.Address, server.Port),
                            ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowDoubleClick))
                        {
                            (draft.Picked, draft.Address, draft.Port) = ((server.Address, server.Port), Filled(server.Address, 45), Filled(server.Port.ToString(C), 5));
                            connect |= ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
                        }

                        ImGui.EndDisabled();
                        Cell(server.Compatible ? server.Route : $"{server.Route} (other version)");
                        Cell($"{server.Players}/{server.Most}");
                    }

                    ImGui.EndTable();
                }

                ImGui.EndChild();
            }

            Typed("Address", draft.Address, S(70f));
            Typed("Port", draft.Port, S(70f));
            var address = draft.Address.ToString().Trim();
            var port = int.TryParse(draft.Port.ToString().Trim(), NumberStyles.None, C, out var typed) && typed is > 0 and < 65536 ? typed : 0;
            var ready = port > 0 && address.Length > 0 && address.All(ch => char.IsAsciiDigit(ch) || ch == '.');
            var button = new float2(S(100f), 0f);
            ImGui.BeginDisabled(!ready);
            connect |= ImGui.Button("CONNECT", button);
            ImGui.EndDisabled();
            ImGui.SameLine(Math.Max(ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X - button.X, 0f));
            if (ImGui.Button("CANCEL", button))
                open = false;
            if (connect && ready)
            {
                Connect?.Invoke(address, port);
                open = false;
            }
        }

        ImGui.End();
        if (!open)
            ShowConnect(false);
    }
}
