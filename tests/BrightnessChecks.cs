using AlertMM.Core;

internal static class BrightnessChecks
{
    public static int Run()
    {
        int count = 0;
        void Check(bool result, string message)
        {
            if (!result) throw new InvalidOperationException(message);
            count++;
        }

        uint level = 500;
        bool timeout = false;
        int Percent() => (int)((level - 10) / 10);
        var quick = new QuickBrightness(10, () => (level, Percent()), requested =>
        {
            level = requested;
            if (timeout) throw new TimeoutException();
            return Percent();
        });

        level = 637;
        Check(quick.Toggle() == 0 && level == 10 && quick.RestorePercent == 62, "Dim from live brightness to native minimum");
        Check(quick.Toggle() == 62 && level == 637 && quick.RestorePercent is null, "Restore exact monitor level");

        quick.Toggle();
        quick.Cancel();
        Check(quick.Toggle() == 0 && quick.RestorePercent is null, "Do not resurrect cancelled levels when already dim");
        level = 370;
        timeout = true;
        try { quick.Toggle(); throw new InvalidOperationException("Dimming timeout was ignored"); }
        catch (TimeoutException) { count++; }
        Check(level == 10 && quick.RestorePercent == 36, "Remember level when dimming times out");
        try { quick.Toggle(); throw new InvalidOperationException("Restore timeout was ignored"); }
        catch (TimeoutException) { count++; }
        timeout = false;
        Check(quick.RestorePercent == 36 && quick.Toggle() == 36 && level == 370, "Retry failed restore");

        int SetPercent(int value)
        {
            level = (uint)(value * 10 + 10);
            if (timeout) throw new TimeoutException();
            return Percent();
        }

        level = 637;
        int UnexpectedWrite(int _) => throw new InvalidOperationException("Unexpected alarm write");
        Check(quick.RaiseForAlarm(45, UnexpectedWrite) == 62 && quick.RaiseForAlarm(62, UnexpectedWrite) == 62 &&
              level == 637, "An alarm never dims a brighter display");
        Check(quick.RaiseForAlarm(80, SetPercent) == 80 && level == 810, "Absolute alarm brightness");
        Check(quick.RaiseForAlarm(80, UnexpectedWrite) == 80 && level == 810, "Keep the level between alerts");

        quick.Toggle();
        Check(quick.RaiseForAlarm(95, SetPercent) == 95 && level == 960 && quick.RestorePercent is null,
            "After an alarm the quick button must dim, even if the screen was dimmed before");
        Check(quick.Toggle() == 0 && level == 10 && quick.RestorePercent == 95 && quick.Toggle() == 95,
            "Manually dim after the alert and restore the working brightness");

        level = 337; // Hardware keys during diagnostics.
        Check(quick.Toggle() == 0 && quick.RestorePercent == 32 && quick.Toggle() == 32 && level == 337,
            "Quick dim uses the live hardware level after an alarm");
        Check(quick.RaiseForAlarm(80, SetPercent) == 80 && level == 810, "A new alarm can raise brightness again");
        quick.Toggle();
        level = 937;
        Check(quick.RaiseForAlarm(80, UnexpectedWrite) == 92 && level == 937 && quick.RestorePercent is null,
            "Manual brightening supersedes a saved quick dim");
        timeout = true;
        try { quick.RaiseForAlarm(100, SetPercent); throw new InvalidOperationException("Alarm timeout was ignored"); }
        catch (TimeoutException) { count++; }
        timeout = false;
        Check(quick.RaiseForAlarm(100, UnexpectedWrite) == 100 && quick.Toggle() == 0 &&
            quick.Toggle() == 100, "Use the actual brightness after an unconfirmed change");
        return count;
    }
}
