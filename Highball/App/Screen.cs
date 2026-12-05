using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace Highball.App;

/// One page of the game: the splash, a menu, the route editor. The top of the stack updates and draws; screens under an
/// overlay (a pause menu, a dialog) still draw.
public abstract class Screen
{
    /// Screens under this one keep drawing (it only covers part of the picture).
    public virtual bool IsOverlay => false;


    /// The window holds the cursor (hidden, with no edge), for looking round or panning.
    public virtual bool CapturesMouse => false;

    public virtual void Enter() { }
    public virtual void Exit() { }

    /// Back on top after the screen above it closed.
    public virtual void Resume() { }

    public abstract void Update(float dt);

    /// Draws the screen's interface on the deck's draw list.
    public abstract void Draw(ImDrawListPtr draw, float2 size);

    /// Records the 3D world it shows, if it shows one, once its interface is drawn: outside any render pass, before the frame's
    /// picture is put together.
    public virtual void RenderWorld(CommandBuffer cmd) { }

    /// Puts the world it recorded on the screen: inside the present pass, under the interface (and, generating frames, alone into the
    /// picture without the interface: Gpu.BeginHudlessPass).
    public virtual void CompositeWorld(CommandBuffer cmd) { }

    /// Records what's drawn with the interface's drawing into images of its own (a cab's live screens: LiveScreen), once the interface
    /// is drawn (its fonts' texture up to date): outside any render pass, for the next frame's world to show.
    public virtual void AfterInterface(CommandBuffer cmd) { }

    /// Whether frames can be generated between those it draws (the Frame generation setting): the world fills the screen.
    public virtual bool GeneratesFrames => false;
}

