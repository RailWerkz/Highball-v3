# Highball v3

A railroad game and route editor, single player and multiplayer. C# on .NET 10, Vulkan through BRUTAL.

## Projects

| Project | Holds |
|---|---|
| `Highball` | The game and the route editor |
| `RailWerkz.Core` | Logging, settings, audio, file paths, time |
| `RailWerkz.UI` | The interface's look: style, text, animation |
| `RailWerkz.Vulkan` | The GPU: device, swapchain, pipelines, shadow maps, GPU timers and sensors, DLSS and Reflex (Streamline) |

### Inside `Highball`

| Folder | Holds |
|---|---|
| `App` | Startup, the frame loop, the window |
| `Screens` | Menus, the game screen, the driving HUD, the F11 and F12 cards |
| `Editor` | The route editor and its tools |
| `World` | Drawing the route: terrain, track, vegetation, vehicles, shadows, anti-aliasing and upscaling, post-processing |
| `Sim` | Trains and crossings |
| `Net` | Hosting and joining a game |

## Build

Needs the .NET 10 SDK and the Vulkan SDK (its `glslc` compiles `Content/Shaders` during the build).

```
dotnet build Highball/Highball.csproj -c Release
```

Kept on each machine, not in git:

- `Content/`, all but `Content/Shaders`: art, models, audio, fonts and routes (`Content/Route/NAME/Route.xml`).
- `Vendor/FidelityFX/*.dll`: `amd_fidelityfx_loader_vk`, `amd_fidelityfx_upscaler_vk`.
- `Vendor/Streamline/*.dll`: `sl.interposer`, `sl.common`, `sl.dlss`, `sl.dlss_g`, `sl.reflex`, `sl.pcl`, `nvngx_dlss`, `nvngx_dlssg`.

Without the vendor DLLs the game runs as normal; FSR, DLSS and frame generation are not offered.

## Keys in a game

| Key | Does |
|---|---|
| F1 | Driving HUD |
| F2 | Make up a train and place it |
| F11 | Hardware: CPU, GPU sensors, frame time |
| F12 | Performance: anti-aliasing, frame rate, memory, GPU frame breakdown |
| Esc | Back |

## Graphics

- **Anti-aliasing:** Off, MSAA 2x / 4x / 8x, TAA, FSR, DLSS. Only what the GPU can run is offered.
- **Upscaling:** Native, Quality, Balanced, Performance; applies to TAA, FSR and DLSS.
- **Frame generation:** DLSS Frame Generation on GPUs that support it. VSync is off while it runs.

## Files

Settings and the log are in `%APPDATA%\Highball\` (`Settings.json`, `Highball.log`).

## Licences

Third-party licences are in `Vendor/`: BRUTAL, AMD FidelityFX, NVIDIA Streamline, DLSS and Reflex.
