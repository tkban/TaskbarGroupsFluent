using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using TaskbarGroups.Core;
using TaskbarGroups.Shell;
using Xunit;

namespace TaskbarGroups.UIAutomation.Tests;

public class TaskbarButtonsIntegrationTests
{
    [Fact]
    public void CachedRectPreservesFractionalCoordinatesAndRejectsInvalidValues()
    {
        Assert.Equal(new Rect(-10.25, 20.5, 44.75, 30.125),
            TaskbarButtons.RectFromAutomation(new[] { -10.25, 20.5, 44.75, 30.125 }));
        Assert.True(TaskbarButtons.RectFromAutomation(new[] { 0.0, 0.0, double.NaN, 1.0 }).IsEmpty);
        Assert.True(TaskbarButtons.RectFromAutomation(new[] { 0.0, 0.0, -1.0, 1.0 }).IsEmpty);
        Assert.True(TaskbarButtons.RectFromAutomation(null).IsEmpty);
    }

    // This exercises the real COM client against a WPF provider without depending
    // on the user's taskbar, pins or group configuration. It requires an interactive
    // Windows desktop and is run separately from the headless core test suite.
    [Fact]
    public async Task ReadsAndFindsButtonsAndFallsBackWhenGroupIsMissing()
    {
        string group = "UiaIntegrationTest";
        string id = Category.AppIdPrefix + group;
        string menuGroup = "UiaIntegrationMenu";
        string menuId = Category.AppIdPrefix + menuGroup;
        string splitGroup = "UiaIntegrationSplit";
        string splitId = Category.AppIdPrefix + splitGroup;
        string nameGroup = "UiaIntegrationByName";
        string buttonName = "UiaNameFallback";
        var pins = new List<PinnedGroup>
        {
            new() { AppId = id, GroupName = group, LinkName = "OldName" },
            new() { AppId = menuId, GroupName = menuGroup, LinkName = menuGroup },
            new() { AppId = splitId, GroupName = splitGroup, LinkName = splitGroup },
            new() { GroupName = nameGroup, LinkName = buttonName }
        };
        var ready = new TaskCompletionSource<(Window Window, nint Hwnd)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var button = new Button { Content = "Integration test", Width = 180, Height = 60 };
                AutomationProperties.SetAutomationId(button, "Appid: " + id);
                var menuItem = new MenuItem { Header = "Integration menu" };
                AutomationProperties.SetAutomationId(menuItem, "Appid: " + menuId);
                var menu = new Menu();
                menu.Items.Add(menuItem);
                var split = new SplitButtonProbe { Content = "Integration split", Width = 180, Height = 40 };
                AutomationProperties.SetAutomationId(split, "Appid: " + splitId);
                var named = new Button { Content = buttonName, Width = 180, Height = 40 };
                var content = new StackPanel();
                content.Children.Add(button);
                content.Children.Add(menu);
                content.Children.Add(split);
                content.Children.Add(named);
                var window = new Window
                {
                    Title = "TaskbarGroups UIA integration test",
                    Content = content,
                    Width = 240,
                    Height = 260,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Topmost = true,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = SystemParameters.WorkArea.Left + 30,
                    Top = SystemParameters.WorkArea.Top + 30
                };
                window.Show();
                window.UpdateLayout();
                nint hwnd = new WindowInteropHelper(window).Handle;
                // A hidden child with the legacy task-list class supplies bounds for
                // the Windows 10 name-matching path without touching the taskbar.
                if (!WindowsVersion.IsWindows11) Native.CreateTaskList(hwnd);
                ready.SetResult((window, hwnd));
                Dispatcher.Run();
            }
            catch (Exception error) { ready.TrySetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        var (window, hwnd) = await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var buttons = TaskbarButtons.Read(hwnd, pins);
            var button = Assert.Single(buttons, item => item.Group == group);
            Assert.Equal(group, button.Group);
            Assert.True(button.Bounds.Width > 0 && button.Bounds.Height > 0);
            if (WindowsVersion.IsWindows11)
            {
                Assert.DoesNotContain(buttons, item => item.Group == menuGroup || item.Group == splitGroup || item.Group == nameGroup);
            }
            else
            {
                Assert.Contains(buttons, item => item.Group == menuGroup);
                Assert.Contains(buttons, item => item.Group == splitGroup);
                Assert.Contains(buttons, item => item.Group == nameGroup);
            }

            int x = (int)(button.Bounds.Left + button.Bounds.Width / 2);
            int y = (int)(button.Bounds.Top + button.Bounds.Height / 2);
            Assert.True(TaskbarButtons.TryReadAtPoint(hwnd, x, y, pins, out string hit, out var bounds));
            Assert.Equal(group, hit);
            Assert.Equal(button.Bounds, bounds);
            Assert.False(TaskbarButtons.TryReadAtPoint(hwnd, int.MinValue, int.MinValue,
                pins, out _, out _));
            Assert.Empty(TaskbarButtons.Read(0, pins));

            var matches = TaskbarButtons.FindGroup(hwnd, group, pins, out var all);
            Assert.Contains(button.Bounds, matches);
            if (WindowsVersion.IsWindows11) Assert.Null(all); // Two IDs exercise the OR condition.

            var missing = TaskbarButtons.FindGroup(hwnd, "not-a-pinned-group", pins, out var fallback);
            Assert.Empty(missing);
            Assert.NotNull(fallback);
            Assert.Contains(fallback, item => item.Group == group);
        }
        finally
        {
            window.Dispatcher.Invoke(() =>
            {
                window.Close();
                window.Dispatcher.InvokeShutdown();
            });
            Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        }
    }

    private sealed class SplitButtonProbe : Button
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new SplitButtonProbePeer(this);
    }

    private sealed class SplitButtonProbePeer(SplitButtonProbe owner) : ButtonAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.SplitButton;
    }

    private static class Native
    {
        private delegate nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam);
        private static readonly WindowProc Proc = DefWindowProc;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            public uint Size, Style;
            public WindowProc Procedure;
            public int ClassExtra, WindowExtra;
            public nint Instance, Icon, Cursor, Background;
            public string? MenuName, ClassName;
            public nint SmallIcon;
        }

        internal static void CreateTaskList(nint parent)
        {
            const string taskListClass = "MSTaskListWClass";
            nint instance = GetModuleHandle(null);
            var cls = new WindowClass
            {
                Size = (uint)Marshal.SizeOf<WindowClass>(),
                Procedure = Proc,
                Instance = instance,
                ClassName = taskListClass
            };
            if (RegisterClassEx(ref cls) == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            // WS_CHILD only: the rectangle is queryable but the window is not visible.
            if (CreateWindowEx(0, taskListClass, "", 0x40000000, 0, 0, 600, 600,
                    parent, 0, instance, 0) == 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WindowClass windowClass);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint hwnd, uint message, nuint wParam, nint lParam);
    }
}
