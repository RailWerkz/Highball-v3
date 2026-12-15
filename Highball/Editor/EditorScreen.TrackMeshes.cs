using Brutal.ImGuiApi;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// How track's laid (its turnouts' stands), and the Wireframe window (View): which of what's drawn shows its triangles' edges.
public sealed partial class EditorScreen
{
    /// Which side of a turnout its stand's put on as it's laid: opposite the way its reverse route goes, or the same side; and whether
    /// it's laid controlled (a power machine) or manual (a hand throw).
    private bool _standOpposite = true, _layControlled;

    /// The Wireframe window, and what it shows in wireframe.
    private bool _showWireframe, _wireTerrain, _wireTrack;

    /// The Wireframe window: the terrain's and the track's triangles' edges, each on or off.
    private void DrawWireframeWindow()
    {
        var width = S(260f);
        if (!BeginPanel("Wireframe", ref width, ref _showWireframe))
        {
            ImGui.End();
            return;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(8f)));
        Toggle("##wireterrain", "Terrain", ref _wireTerrain, width);
        Toggle("##wiretrack", "Track", ref _wireTrack, width);
        ImGui.PopStyleVar();
        ImGui.End();
    }
}
