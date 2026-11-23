using System.Diagnostics;
using System.Text.Json.Nodes;
using Highball.Session;
using Highball.RouteTool;
using Highball.Session.Route;

// Route work from the command line.
//   import V2_ROUTE V3_ROUTE [--canon V2_CANON.txt] [--replace]
//       brings a v2 route across, saves it, reads it back and checks every part against v2's files; with --canon also
//       checks the track against Tools/V2Canon's text of it (v2's own code loading it)
//   info V3_ROUTE
//       what's in a v3 route
//   session V3_ROUTE
//       serves the route in a session (in this process, then over real UDP) and checks players joining get all of it
//   track V3_ROUTE OUT.txt [--against V2_TRACK.txt]
//       builds the whole route's track (Highball.Track) and writes it as TrackCanon's text; with --against, compares it with
//       Tools/V2TrackCanon's text of v2's own build, numbers within a millimetre counting as the same
//   trackdiff A.txt B.txt
//       compares two such texts
if (args.Length >= 3 && args[0] == "track")
    return Track(args[1], args[2], Option("--against"));
if (args.Length >= 3 && args[0] == "trackdiff")
    return TrackDiff.Compare(args[1], args[2]);
if (args.Length >= 3 && args[0] == "import")
    return Import(args[1], args[2], Option("--canon"), args.Contains("--replace"));
if (args.Length >= 2 && args[0] == "info")
    return Info(args[1]);
if (args.Length >= 2 && args[0] == "session")
    return SessionCheck(args[1]);
Console.WriteLine("Highball.RouteTool import V2_ROUTE V3_ROUTE [--canon V2_CANON.txt] [--replace]\nHighball.RouteTool info V3_ROUTE");
return 1;

string? Option(string name)
{
    var at = Array.IndexOf(args, name);
    return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
}

static int Import(string v2, string v3, string? canon, bool replace)
{
    v2 = Path.GetFullPath(v2);
    v3 = Path.GetFullPath(v3);
    if (RouteFiles.Exists(v3) && !replace)
    {
        Console.WriteLine($"{v3} already holds a route. --replace to bring it across again.");
        return 1;
    }

    var problems = new List<string>();
    var watch = Stopwatch.StartNew();
    var (route, report) = V2Import.Read(v2);
    Console.WriteLine($"Read v2 in {watch.ElapsedMilliseconds} ms: {report.Ways:N0} ways, {report.Nodes:N0} tagged nodes, {report.SwitchSizes} switch sizes, " +
                      $"{report.SwitchCurves} switch curves, {report.Shapes} hand shapes, {report.TerrainTiles} terrain tiles ({report.TerrainEdits} with edits)");
    foreach (var (kind, count) in report.Items.OrderBy(i => i.Key))
        Console.WriteLine($"  carried: {count,5} {kind}");
    foreach (var note in report.Notes)
        Console.WriteLine($"  note: {note}");

    watch.Restart();
    if (replace && Directory.Exists(Path.Combine(v3, RouteFiles.CellsFolder)))
        Directory.Delete(Path.Combine(v3, RouteFiles.CellsFolder), true);
    RouteFiles.Save(v3, route);
    var copied = V2Import.CopyTerrain(v2, v3);
    Console.WriteLine($"Saved {route.Cells.Count} cells and copied {copied} terrain files in {watch.ElapsedMilliseconds} ms to {v3}");

    // 1. Read back: the same cells, byte for byte.
    watch.Restart();
    var back = RouteFiles.Load(v3);
    Console.WriteLine($"Read back in {watch.ElapsedMilliseconds} ms");
    if (back.Hash() != route.Hash())
        problems.Add("The route read back doesn't hash as the one saved.");
    foreach (var (key, cell) in route.Cells)
        if (!back.Cells.TryGetValue(key, out var other) || !cell.Bytes.AsSpan().SequenceEqual(other.Bytes))
            problems.Add($"Cell {key} didn't read back as saved.");
    if (back.Cells.Count != route.Cells.Count)
        problems.Add($"{route.Cells.Count} cells saved, {back.Cells.Count} read back.");

    // 2. The track against v2's own loading of it.
    var text = RouteCanon.ToText(back);
    var mine = Path.Combine(v3, "..", Path.GetFileName(v3) + ".canon.txt");
    File.WriteAllText(mine, text);
    if (canon is not null)
    {
        var theirs = File.ReadAllText(canon).Replace("\r\n", "\n");
        if (theirs == text)
            Console.WriteLine($"Track: identical to v2's own reading of it ({text.Count(ch => ch == '\n'):N0} lines, every number to the bit)");
        else
        {
            var a = theirs.Split('\n');
            var b = text.Split('\n');
            var first = Enumerable.Range(0, Math.Min(a.Length, b.Length)).FirstOrDefault(i => a[i] != b[i], -1);
            problems.Add($"Track differs from v2's reading: {a.Length} lines against {b.Length}; first at line {first + 1}:\n    v2: {Cut(a.ElementAtOrDefault(first))}\n    v3: {Cut(b.ElementAtOrDefault(first))}");
        }
    }
    else
        Console.WriteLine("Track: not checked against v2's own reading (no --canon)");

    // 3. Everything carried, against v2's files.
    void Same(string file, JsonNode? rebuilt)
    {
        var path = Path.Combine(v2, file);
        if (!File.Exists(path))
            return;
        var original = JsonNode.Parse(File.ReadAllBytes(path));
        if (JsonNode.DeepEquals(original, rebuilt))
            Console.WriteLine($"{file}: identical to v2's");
        else
            problems.Add($"{file}: what was brought across doesn't match v2's file.");
    }

    JsonArray Array(string kind) => new([.. back.AllItems.Where(i => i.Kind == kind).OrderBy(i => i.Order).Select(i => JsonNode.Parse(i.Json))]);
    Same("Objects.json", Array(V2Import.Object));
    Same("Junctions.json", Array(V2Import.Junction));
    Same("Stock.json", Array(V2Import.Stock));
    Same("Bridges.json", Array(V2Import.Bridge));
    if (back.AllItems.FirstOrDefault(i => i.Kind == V2Import.Signalling) is { } signalling)
    {
        var rebuilt = JsonNode.Parse(signalling.Json)!.AsObject();
        rebuilt["Joints"] = Array(V2Import.Joint);
        rebuilt["Circuits"] = Array(V2Import.Circuit);
        Same("Signalling.json", rebuilt);
    }

    // 4. Terrain: every file copied as it was, every tile's edits as they were.
    var terrainChecked = 0;
    foreach (var folder in Directory.GetDirectories(Path.Combine(v2, "Tiles")))
    {
        var tile = Path.GetFileName(folder);
        foreach (var file in Directory.GetFiles(folder))
        {
            var name = Path.GetFileName(file);
            if (name == "Edits.bin.gz")
            {
                var edit = back.AllTerrainEdits.FirstOrDefault(e => e.Tile.ToString() == tile);
                if (edit is null || !edit.Data.AsSpan().SequenceEqual(File.ReadAllBytes(file)))
                    problems.Add($"Terrain edits of tile {tile} didn't come across as they were.");
            }
            else if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(v3, RouteFiles.TerrainFolder, tile, name))))
                problems.Add($"Terrain file {tile}/{name} didn't copy as it was.");
            terrainChecked++;
        }
    }

    Console.WriteLine($"Terrain: {terrainChecked} files checked");

    Console.WriteLine();
    if (problems.Count == 0)
    {
        Console.WriteLine($"IMPORT OK: everything came across exactly. Route hash {back.Hash():X16}.");
        return 0;
    }

    Console.WriteLine($"IMPORT PROBLEMS ({problems.Count}):");
    foreach (var problem in problems.Take(40))
        Console.WriteLine($"  {problem}");
    return 2;
}

static int Track(string folder, string output, string? against)
{
    folder = Path.GetFullPath(folder);
    var watch = Stopwatch.StartNew();
    var route = RouteFiles.Load(folder);
    var terrain = new Highball.Track.TerrainTiles(folder);
    Console.WriteLine($"Route read in {watch.ElapsedMilliseconds} ms: {route.AllWays.Count():N0} ways, {terrain.Tiles.Count} terrain tiles");

    var stages = new List<string>();
    var total = Stopwatch.StartNew();
    watch.Restart();
    void Stage(string name)
    {
        stages.Add($"{name} {watch.ElapsedMilliseconds} ms");
        watch.Restart();
    }

    var build = Highball.Track.TrackBuild.Run(route, terrain, Stage);
    var tiles = new System.Collections.Concurrent.ConcurrentDictionary<CellId, string>();
    build.ShapeGround((id, raw, track, _) => tiles[id] = TrackCanon.Tile(id.ToString(), raw, track, terrain.Samples));
    Stage("ground shaped");
    var details = new System.Collections.Concurrent.ConcurrentDictionary<(int, int), string>();
    build.ShapeDetails((region, heights, samples) => details[(region.Cx, region.Cz)] = TrackCanon.Detail(region.Cx, region.Cz, region.Sub, heights, samples));
    Stage("detail ground shaped");
    var buildMs = total.ElapsedMilliseconds;

    var lines = build.Lines;
    using (var o = new StreamWriter(output) { NewLine = "\n" })
    {
        TrackCanon.WriteLines(o, lines);
        o.WriteLine($"tiles {tiles.Count}");
        foreach (var id in terrain.Tiles.OrderBy(t => t.I).ThenBy(t => t.J))
            if (tiles.TryGetValue(id, out var text))
                o.Write(text);
        o.WriteLine($"details {details.Count}");
        foreach (var (_, text) in details.OrderBy(d => d.Key))
            o.Write(text);
    }

    Console.WriteLine($"v3: {lines.Lines.Count} lines ({lines.Lines.Count(l => l.Rail)} rail), {lines.Turnouts.Count} turnouts, {lines.Layouts.Count} layouts, " +
                      $"{lines.CrossingAssemblies.Count} diamonds, {lines.Pads.Count} pads, {lines.Bridges?.Count} bridges, {tiles.Count} tiles shaped, {details.Count} detail regions");
    Console.WriteLine($"v3 build {buildMs} ms: {string.Join(", ", stages)}");
    return against is null ? 0 : TrackDiff.Compare(against, output);
}

static string Cut(string? line) => line is null ? "(none)" : line.Length > 300 ? line[..300] + "..." : line;

static int Info(string folder)
{
    var route = RouteFiles.Load(Path.GetFullPath(folder));
    var rail = route.AllWays.Count(w => w.Rail);
    var laid = route.AllWays.Count(w => w.Rail && w.Id < 0);
    Console.WriteLine($"{route.Info.Name}: zone {route.Info.Zone}, {route.Cells.Count} cells, {route.AllWays.Count():N0} ways ({rail:N0} rail, {laid:N0} laid by hand), " +
                      $"{route.AllNodes.Count():N0} tagged nodes, {route.AllSwitchSizes.Count()} switch sizes, {route.AllShapes.Count()} hand shapes, " +
                      $"{route.AllItems.Count():N0} carried items, {route.AllTerrainEdits.Count()} terrain edits; hash {route.Hash():X16}");
    return 0;
}

static int SessionCheck(string folder)
{
    var route = RouteFiles.Load(Path.GetFullPath(folder));
    var state = new SessionState { RouteTitle = route.Info.Name, Route = route };
    var bytes = state.ToBytes().Length;
    var watch = Stopwatch.StartNew();
    var hash = state.Hash();
    var hashMs = watch.Elapsed.TotalMilliseconds;
    watch.Restart();
    var copy = state.Clone();
    Console.WriteLine($"State: {bytes / 1048576.0:0.0} MB whole; hash {hashMs:0} ms the first time, copy {watch.Elapsed.TotalMilliseconds:0.0} ms");
    watch.Restart();
    _ = copy.Hash();
    Console.WriteLine($"Hash again (cells' hashes kept): {watch.Elapsed.TotalMilliseconds:0.0} ms");

    var ok = true;
    bool Run(string how, IServerLinks links, Func<IClientLink> connect)
    {
        var server = new SessionServer(links, state.Clone());
        var players = new[] { new SessionClient(connect(), "Ann"), new SessionClient(connect(), "Bob") };
        var clock = Stopwatch.StartNew();
        var joinedAt = new double[players.Length];
        while (clock.Elapsed.TotalSeconds < 60 && players.Any(p => !p.Joined || p.ChecksumsMatched == 0))
        {
            server.Tick();
            for (var i = 0; i < players.Length; i++)
            {
                players[i].Update();
                if (players[i].Joined && joinedAt[i] == 0)
                    joinedAt[i] = clock.Elapsed.TotalSeconds;
            }
            Thread.Sleep(1);
        }

        var good = players.All(p => p.Joined && p.ChecksumsMatched > 0 && p.Desyncs == 0 && p.Confirmed.Route.Hash() == route.Hash());
        Console.WriteLine($"{how}: {(good ? "both players got the whole route and agree" : "FAILED")}; joined after {string.Join(", ", joinedAt.Select(t => $"{t:0.00} s"))}" +
                          $"; route hash {players[0].Confirmed.Route.Hash():X16} / {players[1].Confirmed.Route.Hash():X16}");
        foreach (var p in players)
            p.Dispose();
        server.Dispose();
        return good;
    }

    var loopback = new Loopback();
    ok &= Run("In this process", loopback.Server, loopback.Connect);
    var port = 27990;
    var udp = RakNetServerLinks.Listen(port, Protocol.MaxPlayers, out var error) ?? throw new InvalidOperationException(error);
    ok &= Run("Over UDP", udp, () => RakNetClientLink.Join("127.0.0.1", port, out _)!);
    Console.WriteLine(ok ? "SESSION OK" : "SESSION PROBLEMS");
    return ok ? 0 : 2;
}
