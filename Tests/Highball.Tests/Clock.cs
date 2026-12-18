using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The world's clock run on (World.GameClock): by the seconds run, over midnight into a new year, from a time set again by hand; the
/// settings put back as they were after (never saved: under a minute's run in all).
public static class Clock
{
    public const string Name = "clock";

    public static int Check()
    {
        var run = new Run(Name);
        var s = Settings.Current;
        var was = (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.SkyMatchComputer);
        try
        {
            s.SkyMatchComputer = false;
            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 6, 21, 10f);
            GameClock.Run(0.0);
            for (var k = 0; k < 600; k++)
                GameClock.Run(0.025);
            run.Check(Math.Abs(s.SkyHour * 3600.0 - (36000.0 + 15.0)) < 0.05, $"Run on 15 s in 600 steps: {LocalTime.Clock(s.SkyHour)}, {s.SkyHour * 3600.0 - 36000.0:0.000} s past 10:00");

            (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour) = (2026, 12, 31, 23f + 59f / 60f + 50f / 3600f);
            GameClock.Run(20.0);
            run.Check((s.SkyYear, s.SkyMonth, s.SkyDay) == (2027, 1, 1) && Math.Abs(s.SkyHour * 3600.0 - 10.0) < 0.05,
                $"From 23:59:50 on 31 December 2026, 20 s on: {s.SkyYear}-{s.SkyMonth:00}-{s.SkyDay:00}, {s.SkyHour * 3600.0:0.00} s past midnight");

            s.SkyMatchComputer = true;
            GameClock.Run(0.0);
            var computer = TimeZoneInfo.ConvertTime(DateTime.UtcNow, LocalTime.Region);
            var shown = new DateTime(s.SkyYear, s.SkyMonth, s.SkyDay).AddHours(s.SkyHour);
            run.Check(Math.Abs((shown - computer).TotalSeconds) < 2.0, $"Matched to the computer's clock: {shown:yyyy-MM-dd HH:mm:ss} against {computer:yyyy-MM-dd HH:mm:ss}");
        }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally { (s.SkyYear, s.SkyMonth, s.SkyDay, s.SkyHour, s.SkyMatchComputer) = was; }

        run.Write();
        return run.Passed ? 0 : 1;
    }
}
