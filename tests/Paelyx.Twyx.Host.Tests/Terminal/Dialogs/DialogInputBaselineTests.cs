using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Dialogs;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Dialogs;

[Collection(nameof(HeadlessTerminal))]
public class DialogInputBaselineTests
{
    [Fact]
    public void ConfirmDialog_SpaceActivatesFocusedButtonAndShiftTabMovesBackward()
    {
        using var app = CreateApp();

        app.Invoke(() =>
        {
            var dialog = (ConfirmDialog)app.TopRunnableView!;
            dialog.Buttons[0].HasFocus.Should().BeTrue(); // Cancel
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab | KeyCode.ShiftMask));
            dialog.Buttons[1].HasFocus.Should().BeTrue(); // Confirm
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Space));
        });

        ConfirmDialog.Show(app, "Confirm?", "Proceed?", "Confirm", TestSettings.Default, "Cancel", defaultToCancel: true)
            .Should().BeTrue();
    }

    [Fact]
    public void MessageDialog_ScrollableListRespondsToPrimaryAndSecondaryScrollShortcuts()
    {
        using var app = CreateApp();
        app.Driver!.SetScreenSize(60, 12);
        var message = string.Join('\n', Enumerable.Range(1, 40).Select(i => $"Line {i:00}"));

        app.Invoke(() =>
        {
            var dialog = (MessageDialog)app.TopRunnableView!;
            var list = dialog.SubViews.OfType<ListView>().Single();

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            list.HasFocus.Should().BeTrue();

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown));
            list.SelectedItem.Should().Be(0);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.N | KeyCode.CtrlMask));
            list.SelectedItem.Should().Be(1);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown));
            list.SelectedItem.Should().Be(2);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorUp));
            list.SelectedItem.Should().Be(1);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.P | KeyCode.CtrlMask));
            list.SelectedItem.Should().Be(0);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.PageDown));
            var afterPageDown = list.SelectedItem!.Value;
            afterPageDown.Should().BePositive();

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.V | KeyCode.CtrlMask));
            list.SelectedItem!.Value.Should().BeGreaterThan(afterPageDown);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.PageUp));
            list.SelectedItem!.Value.Should().BeLessThan(list.Source!.Count - 1);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.End | KeyCode.CtrlMask));
            list.SelectedItem.Should().Be(list.Source.Count - 1);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Home | KeyCode.CtrlMask));
            list.SelectedItem.Should().Be(0);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        MessageDialog.Show(app, "Details", message, TestSettings.Default);
    }

    [Fact]
    public void MessageDialog_ScrollableListSupportsShiftNavigationVariantsAndRespectsRebindAndDisable()
    {
        using var app = CreateApp();
        app.Driver!.SetScreenSize(60, 12);
        var message = string.Join('\n', Enumerable.Range(1, 80).Select(i => $"Line {i:00}"));

        app.Invoke(() =>
        {
            var dialog = (MessageDialog)app.TopRunnableView!;
            var list = dialog.SubViews.OfType<ListView>().Single();

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            list.HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown));
            list.SelectedItem.Should().Be(0);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(1);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.PageDown | KeyCode.ShiftMask));
            var afterShiftPageDown = list.SelectedItem!.Value;
            afterShiftPageDown.Should().BeGreaterThan(1);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.PageUp | KeyCode.ShiftMask));
            list.SelectedItem!.Value.Should().BeLessThan(afterShiftPageDown);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.End | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(79);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Home | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(0);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Space | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(1);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.N | KeyCode.CtrlMask | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(2);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorUp | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(1);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.P | KeyCode.CtrlMask | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(0);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.End | KeyCode.CtrlMask | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(79);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Home | KeyCode.CtrlMask | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(0);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        MessageDialog.Show(app, "Details", message, TestSettings.Default);

        // Verify rebinding and disabling remove Shift variants too (no unmanaged ListView handlers remain)
        var customSettings = Paelyx.Twyx.Host.Settings.SettingsLoader.Parse("""
            {
              "schemaVersion": 1,
              "keybindings": {
                "listDown": "J",
                "listEnd": null
              }
            }
            """, @"C:\cfg\settings.json");
        customSettings.Warning.Should().BeNull();

        app.Invoke(() =>
        {
            var dialog = (MessageDialog)app.TopRunnableView!;
            var list = dialog.SubViews.OfType<ListView>().Single();

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.J));
            list.SelectedItem.Should().Be(0);

            // Old Shift variants must not move the list after rebinding/disabling
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorDown | KeyCode.ShiftMask));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Space | KeyCode.ShiftMask));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.N | KeyCode.CtrlMask | KeyCode.ShiftMask));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.End | KeyCode.ShiftMask));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.End | KeyCode.CtrlMask | KeyCode.ShiftMask));
            list.SelectedItem.Should().Be(0);

            // Configured J works
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.J));
            list.SelectedItem.Should().Be(1);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        MessageDialog.Show(app, "Details", message, customSettings);
    }

    [Fact]
    public void FullPath_FromFocusedButtonRestoresButtonFocusOnClose()
    {
        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);
        using var posted = new BlockingCollection<Action>();
        var folder = @"D:\" + new string('a', 90);
        var sawDetails = false;

        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not MessageDialog)
                return;
            sawDetails = true;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        };

        app.Invoke(() =>
        {
            var dialog = (DestinationDialog)app.TopRunnableView!;
            posted.TryTake(out var resolve, TimeSpan.FromSeconds(5)).Should().BeTrue();
            resolve!();

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            dialog.Buttons[0].HasFocus.Should().BeTrue();

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.F3));
            dialog.Buttons[0].HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        DestinationDialog.Show(
            app,
            "Copy",
            "Copy",
            @"C:\a.txt",
            folder,
            path => path == folder ? PathProbeKind.Directory : PathProbeKind.Missing,
            posted.Add,
            TestSettings.Default).Should().BeNull();

        sawDetails.Should().BeTrue();
    }

    private static IApplication CreateApp()
    {
        var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        return app;
    }
}
