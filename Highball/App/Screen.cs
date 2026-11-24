using Brutal.ImGuiApi;
using Brutal.VulkanApi;

namespace Highball.App;

/// One page of the game: the splash, a menu, the route editor. The top of the stack updates and draws; screens under an
/// overlay (a pause menu, a dialog) still draw.
public abstract class Screen
{
    /// Screens under this one keep drawing (it only covers part of the picture).
    public virtual bool IsOverlay => false;

    /// Drawn in the editor's look (Style.UseEditor: plain greys, the mono face, sentence case) instead of the menus'.
    public virtual bool EditorTheme => false;

    /// The window holds the cursor (hidden, with no edge), for looking round or panning.
    public virtual bool CapturesMouse => false;

    public virtual void Enter() { }
    public virtual void Exit() { }

    /// Back on top after the screen above it closed.
    public virtual void Resume() { }

    public abstract void Update(float dt);

    /// Draws the screen's interface on the deck's draw list.
    public abstract void Draw(ImDrawListPtr draw, float2 size);
}

/// A screen with a 3D world behind its interface (the route editor, driving): drawn offscreen before the interface, and
/// put on the screen by the screen itself (as an image at the back of its draw list).
public interface IWorldScreen
{
    void RenderWorld(CommandBuffer cmd, int width, int height);
}
