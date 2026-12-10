using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Options;

/// The main menu's Settings rows made from the settings (SettingList): each a Menu row, its value written in capitals as the main menu
/// writes them, under its headings. Each changes the live settings at once and is saved as the menu bars' are (SettingMenus), but for
/// the display's own, changed in SettingMenus' copy and put into effect by Apply.
public static class SettingRows
{
    /// A page's rows, each heading put in before the first row under it. A page added after others with rows not under a heading of
    /// their own is headed by its own name.
    public static void Add(Menu menu, Page page, Where where = Where.Front)
    {
        var (last, first, after) = ("", true, menu.Items.Count > 0);
        foreach (var setting in SettingList.On(page, where))
        {
            var group = setting.Group.Length > 0 ? setting.Group : first && after ? page.ToString() : "";
            if (group.Length > 0 && group != last)
            {
                menu.Add(new MenuItem { Label = group, Heading = true });
                last = group;
            }

            first = false;
            menu.Add(Row(setting));
        }
    }

    /// One setting's row (the settings it changes looked up each time: the display's copy is made afresh as a change is put back).
    public static MenuItem Row(Setting setting)
    {
        Settings S() => setting.Confirmed ? SettingMenus.DisplayDraft : Settings.Current;
        return new MenuItem
        {
            Label = setting.Label,
            Value = () => setting.Shown(S()).ToUpperInvariant(),
            Meter = setting.Meter(S()) is null ? null : () => setting.Meter(S()) ?? 0f,
            Enabled = setting.Enabled is null ? null : () => setting.IsEnabled(S()),
            OnChange = d =>
            {
                setting.Step(S(), d);
                if (!setting.Confirmed)
                    SettingMenus.Changed(setting);
            },
        };
    }
}
