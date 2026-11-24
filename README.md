# Highball v3

The train game, rebuilt around multiplayer. v2 (`../Highball_v2`) is the reference and the fallback; pieces come across
from it one at a time, deliberately.

## The one rule

**Everything players share goes through the session.** Placing track, shaping it, roads, terrain, switches, trains:
each change is a command (`Highball.Session/Commands.cs`). The player's game shows it at once, the server checks it,
applies it and gives it a number, and every game applies it in that one order. Single player is the same server on a
thread of the game (`LocalSession`). Nothing else changes the shared state.

## Projects

| Project | What it is |
|---|---|
| `RailWerkz.Core`, `.Vulkan`, `.UI`, `.Network` | The engine, from v2 as it was: logging, settings, audio, Vulkan, the menu look, RakNet. |
| `Highball.Session` | The one simulation and its multiplayer: `SessionState`, commands, `SessionServer`, `SessionClient`, the links (RakNet, Loopback). No window, no GPU. |
| `Highball.Track` | The track built from the route, whole: the ways solved into finished lines (plan and heights), switches, crossovers, diamonds and their layouts, bridges, and the ground shaped to carry them (`TrackBuild`). No window, no GPU. From v2's `World/`, without its cells, local rebuilds and meshes. After an edit only what it touches is built again (`LocalTrack`): the ways round it built as the route was and as it is, the difference taken where the window's build of the route as it was matches the full build's print (`TrackPrint`, hash for hash at every point), the window grown where it doesn't. |
| `Highball.RouteTool` | Route work from the command line: `import V2_ROUTE V3_ROUTE --canon V2CANON.txt`, `info`, `session`, `track V3_ROUTE OUT.txt --against V2TRACK.txt`. |
| `Tools/V2Canon` | Not in the solution: v2's own code reading a v2 route, written out to check the importer against. Needs `../Highball_v2` built. |
| `Tools/V2TrackCanon` | Not in the solution: v2's own whole-route track build, written as the same text `track` writes, to check `Highball.Track` against. Run it on a copy of the v2 route. |
| `Highball.Server` | The dedicated server: the session with no window. `Highball.Server --port 27960 --title "Route"` |
| `Highball` | The game: window, screens, tools. Only shows the session and sends it commands. `World/` draws the route: the finished track's meshes (`TrackMeshes`, from v2's `NetworkMeshes`), the ground it shapes (`GroundSource`, `GroundPatches`), their materials and the sky's light. |
| `Highball.Tests` | The multiplayer checks: servers and players in one process, under lag and packet loss, and over real UDP. `dotnet test` |

## Routes

`Content/Routes/NAME/`: `Route.json`, `Cells/I_J.cell` (one per 2 km cell, the same bytes a joining player is sent),
`Terrain/I_J/` (tiles as v2 built them), `Cache/Track.bin` (the finished track as drawn, its print and the route it's built from: made the first time the editor opens the route,
brought up to date after each edit by adding what changed, and read on later opens while `TrackStore.Version` matches, rebuilt round what
differs if the route does; git-ignored with the routes). The route is part of the session's shared state; copies share cells, and its
checksum is put together from each cell's. Signals, objects, circuits, junction markers, trains and bridges are carried
exactly as v2 wrote them (`CarriedItem`) until their tools come back and give them proper types.

## Adding an editor tool

One class deriving from `EditorTool` (`Highball/Editor/Tools/`): its name, group, key, hint, `Update` (pointer and keys),
`Panel` (its inspector) and `Cancel` (Esc). Add its line to `EditorTools.All`. It changes the route only by sending
commands through `EditorContext.Submit`, so every player sees the change, and refusals come back as notices.

## Adding a command

1. A record implementing `ICommand<T>`: its `Id` (never reused), `Read`, `Write`, `Check` (why not, or null) and
   `Apply` (the same on every machine: no clocks, no random numbers, no hash-ordered loops).
2. Its line in `Commands.All`'s static constructor.
3. Any new state it changes goes in `SessionState.Write`/`Read`, in a fixed order, and `Protocol.Version` goes up.

## Build order

1. ~~Skeleton, the session foundation, splash~~ (done)
2. ~~Main menu, settings, credits, multiplayer host/join and the session lobby~~ (done)
3. ~~Route format, and the importer for v2's route~~ (done: `Highball.RouteTool import`, checked against v2's own code)
4. ~~Route editor (one player, a dev tool): terrain and the route in 3D and 2D, the tool frame, Look~~ (done)
5. Saving
6. Editing tools (see `docs/v2-tool-inventory.md` for everything v2 had)
7. Exporting
8. Single player driving
9. Multiplayer hosting and joining

## Art

Textures (`Content/Materials`), models (`Content/Meshes`) and the terrain's maps (`Content/Terrain`) are v2's, hard-linked in and
git-ignored; only their small text files (`material.json`, `Content/Presets/Track.json`) are kept in git.

## Testing without a keyboard

`Highball.exe --skipsplash --shot SECONDS PATH --quit SECONDS --novsync --validation`; `HB_LOGFILE=path` moves the log.
`HB_TRACKCHECK=1` builds the route whole after each rebuild round an edit and logs how far apart the two are (`TrackCheck`).
