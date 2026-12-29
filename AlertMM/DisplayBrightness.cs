using System;
using System.Collections;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using AlertMM.Core;

namespace AlertMM;

internal sealed class DisplayBrightness
{
    private const string ReadQuery = "SELECT * FROM WmiMonitorBrightness WHERE Active = TRUE";
    private const string ControlQuery = "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE";
    private const string SetMethod = "WmiSetBrightness";
    private const int NotFound = unchecked((int)0x80041002);
    private const int InvalidNamespace = unchecked((int)0x8004100E);
    private const int InvalidClass = unchecked((int)0x80041010);

    private readonly Func<int, int> _setBrightness;
    private readonly Func<int> _restoreBrightness;

    internal DisplayBrightness(int initialBrightness, int minimum, int maximum, string targetDescription,
        Func<int, int> setBrightness, QuickBrightness quick, Func<int>? restoreBrightness = null)
    {
        InitialBrightness = initialBrightness;
        Minimum = minimum;
        Maximum = maximum;
        TargetDescription = targetDescription;
        Quick = quick;
        _setBrightness = setBrightness;
        _restoreBrightness = restoreBrightness ?? (() => setBrightness(initialBrightness));
    }

    public int InitialBrightness { get; }
    public int Minimum { get; }
    public int Maximum { get; }
    public string TargetDescription { get; }
    public QuickBrightness Quick { get; }

    public static DisplayBrightness? Find()
    {
        DisplayBrightness? builtIn;
        try
        {
            builtIn = FindBuiltIn();
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            if (PhysicalMonitorBrightness.Find() is { } external) return external;
            throw;
        }

        return builtIn ?? PhysicalMonitorBrightness.Find();
    }

    public int SetBrightness(int percent) => _setBrightness(percent);
    public int RestoreBrightness() => _restoreBrightness();

    private static DisplayBrightness? FindBuiltIn()
    {
        try
        {
            dynamic service = Connect();
            IEnumerable monitors = service.ExecQuery(ReadQuery);
            foreach (dynamic monitor in monitors)
            {
                string instanceName = monitor.Properties_.Item("InstanceName").Value;
                Array reportedLevels = monitor.Properties_.Item("Level").Value;
                int[] levels = reportedLevels.Cast<object>().Select(Convert.ToInt32)
                    .Where(level => level is >= 0 and <= 100).Distinct().Order().ToArray();
                if (levels.Length < 2 || FindActiveInstance(service, ControlQuery, instanceName) is null)
                {
                    continue;
                }

                int brightness = Convert.ToInt32((object)monitor.Properties_.Item("CurrentBrightness").Value);
                int Set(int percent) => SetBuiltInBrightness(instanceName, levels, percent);
                return new DisplayBrightness(brightness, levels[0], levels[^1], "Встроенный экран", Set,
                    new QuickBrightness((uint)levels[0], () => ReadBuiltInBrightness(instanceName), level => Set((int)level)));
            }

            return null;
        }
        catch (COMException exception) when (exception.HResult is InvalidNamespace or InvalidClass)
        {
            return null;
        }
    }

    private static (uint, int) ReadBuiltInBrightness(string instanceName)
    {
        dynamic? monitor = FindActiveInstance(Connect(), ReadQuery, instanceName);
        object? value = monitor?.Properties_.Item("CurrentBrightness").Value;
        int percent = value is null ? -1 : Convert.ToInt32(value);
        if (percent is < 0 or > 100)
            throw new InvalidOperationException("Не удалось прочитать текущую яркость экрана.");
        return ((uint)percent, percent);
    }

    private static int SetBuiltInBrightness(string instanceName, int[] levels, int percent)
    {
        int requested = Math.Clamp(percent, 0, 100);
        int level = levels.MinBy(value => Math.Abs(value - requested));
        dynamic service = Connect();
        dynamic controller = FindActiveInstance(service, ControlQuery, instanceName)
            ?? throw new InvalidOperationException("Windows больше не видит экран с управляемой яркостью.");
        dynamic method = controller.Methods_.Item(SetMethod);
        dynamic parameters = method.InParameters.SpawnInstance_();
        parameters.Properties_.Item("Timeout").Value = 0;
        parameters.Properties_.Item("Brightness").Value = (byte)level;
        dynamic result = controller.ExecMethod_(SetMethod, parameters);
        object? returnValue;
        try
        {
            returnValue = result?.Properties_?.Item("ReturnValue")?.Value;
        }
        catch (COMException exception) when (exception.HResult == NotFound)
        {
            returnValue = null;
        }

        uint status = returnValue is int signed ? unchecked((uint)signed) : Convert.ToUInt32(returnValue);
        if (status != 0)
        {
            throw new InvalidOperationException($"Windows не изменила яркость экрана. Код WMI 0x{status:X8}.");
        }

        // Some providers apply the change without returning an output object.
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0) Thread.Sleep(50);
            dynamic? monitor = FindActiveInstance(service, ReadQuery, instanceName);
            object? brightness = monitor?.Properties_.Item("CurrentBrightness").Value;
            if (brightness is not null && Convert.ToInt32(brightness) == level)
            {
                return level;
            }
        }

        throw new InvalidOperationException($"Windows не подтвердила установку яркости {level}%.");
    }

    private static object? FindActiveInstance(dynamic service, string query, string instanceName)
    {
        IEnumerable instances = service.ExecQuery(query);
        foreach (dynamic instance in instances)
        {
            string name = instance.Properties_.Item("InstanceName").Value;
            if (string.Equals(name, instanceName, StringComparison.OrdinalIgnoreCase))
            {
                return instance;
            }
        }

        return null;
    }

    private static dynamic Connect()
    {
        var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator")
            ?? throw new InvalidOperationException("Windows WMI недоступна.");
        dynamic locator = Activator.CreateInstance(locatorType)!;
        return locator.ConnectServer(".", @"root\wmi");
    }
}
