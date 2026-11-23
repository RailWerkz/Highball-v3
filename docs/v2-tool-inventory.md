# Everything v2's route builder had

Read from the v2 code on 2026-11-23 so nothing gets forgotten in the rewrite. Grouped by what each tool does, not by
v2's menus. Paths are under `Highball_v2/Highball/`. **[DEAD] [HIDDEN] [HALF] [BUG]** are listed again at the end.

v2's layout, for reference: a menu bar (File / Edit / Route / View / Window / Developer); a left rail of tools (Area,
Look, Draw, Edit, Yard, Switches, Place, Signals, Roads, Terrain, Train, Undo, Redo), each with modes (Draw = Track /
Pen; Edit = Points / Shape / Join; Yard = Lay / Parallel / Siding; Place = Pieces / Bridges / Lineside; Signals =
Signals / Circuits; Terrain = Raise / Lower / Smooth / Flatten / Paint / Ballast); docked Outliner and Inspector; a
MAP / 2D / 3D switch.

## 1. Lay new track
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Draw > Track | Lays track piece by piece like real track design: straights and circular curves with easements, running on from the last piece or a loose end | LMB; Tab straight/curve [BUG]; `[` `]` radius; Alt no guide snap; Enter lay; Backspace undo piece; Esc | Straight/Curve; Free/Fixed radius 100-3000 m; least radius; easement (auto-200 m); kink check; length, tightest curve, grades; warning when curves don't fit | `Builder/DrawTrackTool.cs` |
| Draw > Pen | Point-by-point track: click corners, drag for Bézier; snaps to control points (joins), track (branches) and mapped guides; ends eased over 80 m | LMB; drag; Shift straight on; Alt; Enter; Backspace; Esc. Key 8 | points, length, curve, grades; kink check | `Builder/PenTrackTool.cs`, `PenTool.cs` |
| Yard > Lay > Follow | Click along mapped OSM guides; fits straights and curves and lays Yard class | LMB; Enter; Backspace; key = | Smooth over 0-400 m, stay within 0-10 m, sample back 10-400 m; guides progress | `Builder/LayYardTool.cs` |
| Yard > Lay > Crossover | Two clicks on two tracks lays a crossover | LMB ×2; Backspace | switch size Auto / No. N | `LayYardTool.cs`, `YardLaying.cs` |
| Yard > Lay > Ladder | Lead start then yard end lays a ladder | as Crossover | spacing, track count, switch size ≤ No. 10 | same |
| Track class | Class for new track (Auto from the track it leaves) | | Auto/Main/Branch/Indust/Yard/Disused; apply to selection | `Builder/EditorView.Chrome.cs` |
| Track bed | Bed and ballast height for new track | | Auto/Main/Low/Sunken/Street; height; apply to selection | same |
| Kink check | Marks joins kinked over 0.5° | | | `Builder/BuiltTrack.cs` |
| Attach markers | Shows loose ends and control points to snap to | | | `EditorView.cs` |

## 2. Reshape existing track
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Edit > Points | Select and move control points; one-key operations | LMB, Shift+LMB, box drag, Ctrl+LMB insert; L straighten, K smooth, I simplify, J join, U split, Del; Esc. Key 7 | buttons for each op | `Builder/EditTrackTool.cs` |
| Height pins | Level, steady grade between ends, nudge ±0.25 m, unpin | | shows height range and grade | `EditTrackTool.cs` |
| Edit > Shape | Hand-shape a solved line by its handles; straighten or ease between two marked handles | LMB, drag, Shift mark, L, K, Del, Alt. Key - | length, tightest curve, off the map; Back to Solved; leeway 0.05-3 m | `Builder/ShapeTrackTool.cs`, `ShapeTool.cs` |
| Switch handles | Slide a switch along the track; lengthen/shorten its diverging curve; crossover partners together | drag | | `Builder/SwitchHandles.cs` |
| Solve Track Again | Refit all track to the map from scratch (not undoable) | Route menu | | `EditorView.cs` |
| Auto Classify Track | Class from the mapped track it runs along (undoable) | Route menu | | `EditorView.cs` |

## 3. Connect, joins and junctions
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Edit > Join | Two loose ends joined by a smooth spiral (Bézier fallback) | LMB ×2; Enter; Backspace; Esc | sample back, least radius, match curvature | `Builder/JoinTrackTool.cs` |
| Join / Split | Join ways at the selection / unjoin at a point | J, U | | `EditTrackTool.cs` |
| Switches | Every switch marked; set size, drag handles, what works it, list of junctions needing fixes | LMB; drag; key 0 | Automatic / As mapped / No. N tiles; Machine / Hand throw, Other Side | `Builder/SwitchesTool.cs` |
| Throw switch | Throws the nearest switch within 40 m | T anywhere | | `EditorView.cs` |
| Diamond | Click a crossing to fit a diamond (refused under 8°); also automatic when track crosses track | LMB | | `Builder/ObjectsTool.cs` |
| Track pieces | Premade switches, three-way, crossovers, scissors, slips, diamonds, ladders, straights, curves | LMB; R ±15°; R+wheel fine turn; V mirror; Esc | spacing for double pieces | `Builder/ObjectsTool.Palette.cs`, `TrackStamps.cs` |

## 4. Parallel track and sidings
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Yard > Parallel | N tracks beside a track (click start and end), beside a drawn path, or following guides | LMB; drag; Shift; F flip; Enter; Backspace; Esc. Key P | Draw / Follow; count; spacing | `Builder/ParallelTool.cs` |
| Yard > Siding | Two clicks on a track: passing siding or stub following the line's curves | LMB; drag ends; Tab passing/stub [BUG]; F side; `[` `]` switch size; Enter; Esc | passing/stub, side, switch No., spacing; stats | `Builder/SidingTool.cs` |

## 5. Roads
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Roads | City-builder style; each stretch laid on its last click and joins what it lands on; Remove mode | LMB; Shift 15° steps; Esc. Key ; | Straight / Curved / Freeform / Remove; 10 kinds from dirt track to freeway | `Builder/RoadsTool.cs`, `RoadTool.cs` |
| Grade crossing | Snaps to track, takes the road's line and width | LMB | width, surface, texture, gate turn, warning (gates/lights/crossbuck/none), bell, approach, cut roads [BUG label] | `Builder/ObjectsTool.cs` |
| Restore roads | Roads back from map data for selected or all tiles | Map | | `Builder/PlannerView.cs` |

## 6. Terrain
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Raise / Lower / Smooth / Flatten | Brush strokes; one undo each | LMB; Shift 4×; `[` `]` size; Flatten F samples height. Keys 2-5 | radius 0.3-400 m, strength | `Builder/TerrainBrush.cs` |
| Paint | Land cover | LMB; P cycles. Key 6 | grass, forest, crops, shrub, built-up, bare, water | same |
| Ballast | Brushes ground off the ballast | LMB | radius, strength | same |

## 7. Objects, lineside and bridges
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Place | Place, pick, drag, turn, flip, delete objects | LMB; R; R+wheel; V; Del; Esc. Keys \ or O | | `Builder/ObjectsTool.cs` |
| Picked object | Turn 15, Turn Round, Delete, Delete Its Run | | | same |
| Transform gizmo | Move arrows, plane, turn ring; typed position and heading | drag; Ctrl swaps snap | local axes, grid snap, turn snap | `Builder/ObjectsTool.Gizmo.cs`, `Gizmo.cs` |
| Materials | Per-model paint slots, saved to asset.json | | | `Builder/ObjectsTool.Materials.cs` |
| Lineside | Utility poles, light poles, ties: one, fence-style runs, or pen paths | LMB; Enter; Backspace; Esc | keeps to anywhere / road / track with offset; gap per kind | `Builder/PlaceTool.cs`, `PoleRuns.cs` |
| Bridges | Place along a road or track (can span past a loose end); edit piers, deck, width, abutments; remove | LMB; drag piers; Del | steel/concrete; pier types; widths; abutments (wall/slope/bank) with lengths and flares | `Builder/ObjectsTool.Bridges.cs` |

## 8. Signals and circuits
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Signals | Signal beside the nearest track facing the clicked side; signal bridges spanning tracks | LMB + Place keys | heads per stack (triple/hooded/searchlight); bridge/cantilever; lamp test | `Builder/ObjectsTool.Signals.cs` |
| Hand throw | Instead of a switch machine | Switches tool | | `SwitchesTool.cs` |
| Circuits | Circuits coloured with insulated joints; rename, add/move/remove joints | LMB; Shift+LMB; drag; Del. Key 9 | block length 200-10000 m, Lay Out Again | `Builder/CircuitsTool.cs`, `CircuitEditor.cs` |
| Lay Out Signals | Auto control points at switches and automatic signals at block joints; keeps hand-placed ones | Route menu | | `Builder/EditorView.Signals.cs` |
| Remove Laid-Out Signals | | Route menu | | same |

## 9. Testing with trains
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Train | Put saved consists on track, pick cuts/vehicles/couplings, take control | LMB; Esc | consist, running/starting/cold, cuts list, take/release, remove | `Builder/TrainPanel.*.cs`, `Trains/TrainSession.cs` |
| Vehicle card | Handbrake, lead unit, bleed brakes, DP remote, fill up, breakers, engine, lights, load | | | `TrainPanel.Window.cs` |
| Coupling card | Angle cocks, uncouple, hoses | | | same |
| Driving keys | Throttle, dynamic, horn, bell, sand | Up/Down, PgUp/PgDn, Space, B, X | | `TrainPanel.cs` |
| Drive (debug) window | The only full drive controls in the builder [HALF] | Window menu | reverser, throttle, brakes, emergency, power, DP | `TrainPanel.Builder.cs` |
| Consist Builder | Build a consist inside the editor | Window menu | | `TrainPanel.Build.cs` |
| Air Graphs | Brake air and coupler forces | Window menu | | `Builder/TrainGraphs.cs` |
| Camera follows train / name tags | | View menu | | `EditorView.Panels.cs` |
| Consist Editor screen | Standalone consist maker with 3D preview (no test running) | many keys; L load and P paint unlisted | | `Screens/ConsistEditorScreen*.cs` |
| Audio Editor | Train and crossing sound tuning | Window menu | | `Builder/AudioEditor.cs` |

## 10. Planner (map and tiles)
| Tool | What it does | Keys | Options | v2 source |
|---|---|---|---|---|
| Area map | OSM map; pick and build tiles; first pick sets the origin | drag; Shift rect; Ctrl remove; RMB pan; wheel. F1 | place search | `Builder/PlannerView.cs`, `MapView.cs` |
| Build | Build selected tiles, or along track with padding; lidar or standard heights | | | `PlannerView.cs` |
| Map detail | Road and rail detail levels to fetch | | | same |
| Regions | Paint West / Midwest / South / Northeast on tiles | | | same |
| Rebuild | Restore roads, regenerate tiles, factory reset | | | same |
| Needs fixing | Junction issues, click to go there | | | same |

## 11. Files and history
Save (Ctrl+S, also on leaving and before export) · Export for players and servers · Undo/Redo across everything
(Ctrl+Z/Y) · unsaved dot · Settings · Exit · Audit Route (findings, click to go) · Material Editor (M).

## 12. Camera and view
MAP / 2D / 3D (F1-F3, Tab) · 3D fly (RMB look, WASD, Q/E, Shift, wheel speed, Alt+wheel zoom) · 2D pan/zoom · Look
tool (1) · track overlay grades/classes/map (G) · wireframe (Shift+F) · 2D background map/aerial · Outliner (search
and fly to anything) · Inspector · Reset layout · status line (lat/lon, heights, speed) · Esc chain.

## 13. Developer
Developer menu (frame stats, profiler, threads, camera, lighting scene; F4-F7) [HIDDEN] · about 70 command-line
flags and scripted ops [HIDDEN].

## Dead, hidden, half-finished and bugs in v2
1. [BUG] Tab is read by the view switch before the tools, so Draw's and Siding's Tab change the view.
2. [BUG] "Train (C)" has no C key in the builder.
3. [BUG] Button label "Cut context.Roads".
4. Rail key labels don't match their keys (Draw says 8, which is Pen; Signals says 9, which is Circuits).
5. [DEAD] Hand throw placement mode has no palette entry.
6. [HIDDEN] Yard guide area box (clear/regenerate guides) only reachable from scripts.
7. [DEAD] Leftover tool arrays and wrappers in `EditorView.cs`.
8. [HALF] Driving in the builder: full controls only in a debug window; no cab or orbit camera.
9. `[` `]` always resize the terrain brush, even in tools where they mean radius or switch size.
10. P cycles cover in Paint, so it can't switch to Parallel from there.
11. Edit > Delete Selected only works in the Place tool.
12. Consist Editor L and P keys aren't in its hints; it has no test running.
13. Developer menu hidden unless Debug or a setting; F4-F7 work anyway.
