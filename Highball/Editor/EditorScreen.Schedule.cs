namespace Highball.Editor;

/// The Lines window's Schedule page: the schedule written (Screens.ScheduleForm), each change a step to undo.
public sealed partial class EditorScreen
{
    private readonly Highball.Screens.ScheduleForm _scheduleForm = new();

    private void SchedulePage() => _scheduleForm.Draw(Lines, ChangeLines);
}
