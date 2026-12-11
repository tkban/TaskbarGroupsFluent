using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

// Run each query in a separate process: the symptom being investigated is an
// abrupt process exit, which cannot necessarily be caught as a .NET exception.
if (args.Length != 1 || args[0] is not ("root" or "site" or "rebar" or "children" or "native"))
{
    Console.Error.WriteLine("Usage: TaskbarUiaProbe.exe root|site|rebar|children|native");
    return 2;
}

Console.WriteLine($"pid={Environment.ProcessId} runtime={Environment.Version} os={Environment.OSVersion.Version} mode={args[0]}");
AppDomain.CurrentDomain.ProcessExit += (_, _) => Console.WriteLine("PROCESS_EXIT");
try
{
    return await Task.Run(() => args[0] == "native" ? Probe.RunNative() : Probe.Run(args[0]));
}
catch (Exception error)
{
    Console.WriteLine($"EXCEPTION {error.GetType().FullName}: {error.Message}");
    return 1;
}

internal static class Probe
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? windowName);

    internal static int RunNative()
    {
        Console.WriteLine($"apartment={Thread.CurrentThread.GetApartmentState()}");
        nint hwnd = FindWindow("Shell_TrayWnd", null);
        if (hwnd == 0) { Console.WriteLine("NO_PRIMARY_TASKBAR"); return 3; }
        Interop.UIAutomationClient.IUIAutomation automation = new Interop.UIAutomationClient.CUIAutomation8();
        var root = automation.ElementFromHandle(hwnd);
        var condition = automation.CreatePropertyCondition(
            Interop.UIAutomationClient.UIA_PropertyIds.UIA_ControlTypePropertyId,
            Interop.UIAutomationClient.UIA_ControlTypeIds.UIA_ButtonControlTypeId);
        var cache = automation.CreateCacheRequest();
        cache.AutomationElementMode = Interop.UIAutomationClient.AutomationElementMode.AutomationElementMode_None;
        cache.AddProperty(Interop.UIAutomationClient.UIA_PropertyIds.UIA_AutomationIdPropertyId);
        cache.AddProperty(Interop.UIAutomationClient.UIA_PropertyIds.UIA_BoundingRectanglePropertyId);
        cache.AddProperty(Interop.UIAutomationClient.UIA_PropertyIds.UIA_NamePropertyId);
        var stopwatch = Stopwatch.StartNew();
        Console.WriteLine("BEGIN native scope=Descendants");
        var elements = root.FindAllBuildCache(Interop.UIAutomationClient.TreeScope.TreeScope_Descendants, condition, cache);
        Console.WriteLine($"COMPLETED count={elements.Length} elapsed_ms={stopwatch.ElapsedMilliseconds}");
        return 0;
    }

    internal static int Run(string mode)
    {
        Console.WriteLine($"apartment={Thread.CurrentThread.GetApartmentState()}");
        nint hwnd = FindWindow("Shell_TrayWnd", null);
        if (hwnd == 0) { Console.WriteLine("NO_PRIMARY_TASKBAR"); return 3; }
        AutomationElement root = AutomationElement.FromHandle(hwnd);
        var button = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.NameProperty);

        if (mode is "site" or "rebar")
        {
            string cls = mode == "site" ? "Windows.UI.Input.InputSite.WindowClass" : "ReBarWindow32";
            root = root.FindFirst(TreeScope.Children,
                new PropertyCondition(AutomationElement.ClassNameProperty, cls));
            if (root is null) { Console.WriteLine("SCOPE_NOT_FOUND"); return 4; }
        }

        var scope = mode is "children" or "rebar" ? TreeScope.Children : TreeScope.Descendants;
        var condition = mode == "rebar" ? Condition.TrueCondition : button;
        var stopwatch = Stopwatch.StartNew();
        Console.WriteLine($"BEGIN scope={scope}");
        AutomationElementCollection elements;
        using (cache.Activate()) elements = root.FindAll(scope, condition);
        Console.WriteLine($"COMPLETED count={elements.Count} elapsed_ms={stopwatch.ElapsedMilliseconds}");
        return 0;
    }
}
