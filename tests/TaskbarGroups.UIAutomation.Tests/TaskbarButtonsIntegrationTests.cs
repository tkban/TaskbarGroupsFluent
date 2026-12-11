using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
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
        var pins = new List<PinnedGroup>
        {
            new() { AppId = id, GroupName = group, LinkName = "OldName" }
        };
        var ready = new TaskCompletionSource<(Window Window, nint Hwnd)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var button = new Button { Content = "Integration test", Width = 180, Height = 60 };
                AutomationProperties.SetAutomationId(button, "Appid: " + id);
                var window = new Window
                {
                    Title = "TaskbarGroups UIA integration test",
                    Content = button,
                    Width = 240,
                    Height = 140,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Topmost = true,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = SystemParameters.WorkArea.Left + 30,
                    Top = SystemParameters.WorkArea.Top + 30
                };
                window.Show();
                window.UpdateLayout();
                ready.SetResult((window, new WindowInteropHelper(window).Handle));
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
            var button = Assert.Single(buttons);
            Assert.Equal(group, button.Group);
            Assert.True(button.Bounds.Width > 0 && button.Bounds.Height > 0);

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
}
