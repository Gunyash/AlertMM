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
        Check(quick.SetAlarm(null, SetPercent) is null && level == 637, "No change with alarm brightness disabled");
        Check(quick.SetAlarm(45, SetPercent) is null && quick.SetAlarm(62, SetPercent) is null &&
              quick.SetAlarm(null, SetPercent) is null && level == 637, "An alarm never dims a brighter display");
        Check(quick.SetAlarm(80, SetPercent) == 80 && level == 810, "Absolute alarm brightness");
        Check(quick.SetAlarm(80, SetPercent) is null && quick.SetAlarm(null, SetPercent) == 62 && level == 637,
            "A joined alarm does not replace the original native brightness");
        quick.Toggle();
        Check(quick.SetAlarm(100, SetPercent) == 100 && quick.SetAlarm(null, SetPercent) == 0 && level == 10 &&
              quick.RestorePercent == 62 && quick.Toggle() == 62 && level == 637, "Keep quick dim memory across alarms");
        timeout = true;
        try { quick.SetAlarm(90, SetPercent); throw new InvalidOperationException("Alarm timeout was ignored"); }
        catch (TimeoutException) { count++; }
        try { quick.SetAlarm(null, SetPercent); throw new InvalidOperationException("Alarm restore timeout was ignored"); }
        catch (TimeoutException) { count++; }
        timeout = false;
        Check(quick.SetAlarm(null, SetPercent) == 62 && level == 637, "Recover from an unconfirmed alarm brightness change");
        return count;
    }
}
