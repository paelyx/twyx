using FluentAssertions;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;
using Attribute = Terminal.Gui.Drawing.Attribute;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Dialogs;

[Collection(nameof(HeadlessTerminal))]
public class NameDialogsTests
{
    [Fact]
    public void RenameDialog_UnpairedSurrogatesAreOnlyShownInReadOnlyPreviews()
    {
        using var app = CreateApp();
        using var dialog = new RenameDialog("D:\\P\uDC00", "A\uD800B", false, TestSettings.Default);
        app.Invoke(() =>
        {
            dialog.InputField.Text.Should().BeEmpty();
            dialog.SubViews.OfType<Label>().Should().Contain(l => l.Text == @"D:\P<U+DC00>");
            dialog.ErrorText.Should().Contain("A<U+D800>B");
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            dialog.SubmittedName.Should().BeNull();
            dialog.InputField.Text = "new.txt";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);

        dialog.SubmittedName.Should().Be("new.txt");
    }

    [Fact]
    public void NewFolderDialog_ArrowsMoveCaretInFieldAndCycleOnlyBetweenButtons()
    {
        using var app = CreateApp();
        using var dialog = new NewFolderDialog(@"D:\Work", TestSettings.Default, "Draft");

        app.Invoke(() =>
        {
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorLeft));
            dialog.InputField.InsertionPoint.Should().Be(4);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            dialog.InputField.InsertionPoint.Should().Be(5);
            dialog.InputField.HasFocus.Should().BeTrue();

            var buttons = dialog.Buttons;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            buttons[0].HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorLeft));
            buttons[1].HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            buttons[0].HasFocus.Should().BeTrue();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.CursorRight));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);
        dialog.SubmittedName.Should().BeNull();
    }

    [Fact]
    public void NewFolderDialog_SeparatesInputAndDialogColorsAndHighlightsTheSubmitAction()
    {
        using var app = CreateApp();
        using var dialog = new NewFolderDialog(@"D:\Work", TestSettings.Default);
        var theme = TerminalTheme.Default;

        app.Invoke(() =>
        {
            dialog.GetScheme().Normal.Should().Be(DialogTheme.Text);
            dialog.SubViews.OfType<Label>().Where(label => label.GetScheme().Normal == DialogTheme.Title)
                .Select(label => label.Text).Should().Equal("Folder:", "Name:");
            dialog.Draw();
            var frame = dialog.FrameToScreen();
            var cells = app.Driver!.GetOutputBuffer().Contents!;
            cells[frame.Top, frame.Left + 2].Attribute.Should().Be(DialogTheme.Title);
            cells[frame.Top, frame.Right - 3].Attribute.Should().Be(DialogTheme.Frame);
            dialog.InputField.GetScheme().Editable.Should().Be(theme.Text);
            dialog.InputField.GetScheme().Active.Should().Be(theme.Cursor);
            var create = dialog.Buttons[0];
            var cancel = dialog.Buttons[1];
            create.GetScheme().Normal.Should().Be(DialogTheme.Primary);
            dialog.Highlight.Should().Be(CursorHighlight.Around(create));
            var primaryEdges = CursorEdges.Apply(cells, dialog.Highlight!.Value, HighlightStyle.WezTerm);
            primaryEdges.Should().NotBeNull();
            primaryEdges!.Value.Restore(cells);
            cancel.GetScheme().Normal.Should().Be(DialogTheme.Text);

            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            create.HasFocus.Should().BeTrue();
            create.GetScheme().Focus.Should().Be(DialogTheme.ButtonFocus);
            dialog.Draw();
            var p = dialog.Highlight!.Value;
            var edges = CursorEdges.Apply(cells, p, HighlightStyle.WezTerm);
            edges.Should().NotBeNull();
            edges!.Value.Restore(cells);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            cancel.HasFocus.Should().BeTrue();
            cancel.GetScheme().Focus.Should().Be(DialogTheme.ButtonFocus);
            create.GetScheme().Normal.Should().Be(DialogTheme.Text);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
            dialog.InputField.HasFocus.Should().BeTrue();
            create.GetScheme().Normal.Should().Be(DialogTheme.Primary);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });

        app.Run(dialog);
    }

    [Fact]
    public void NewFolderDialog_HoverKeepsButtonTextReadableAndLeavesFocusInTheField()
    {
        using var app = CreateApp();
        using var dialog = new NewFolderDialog(@"D:\Work", TestSettings.Default);

        app.Invoke(() =>
        {
            CheckHover(dialog.Buttons[0], DialogTheme.Primary);
            CheckHover(dialog.Buttons[1], DialogTheme.Title);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        app.Run(dialog);

        void CheckHover(Button button, Attribute colors)
        {
            var frame = button.FrameToScreen();
            app.Mouse.RaiseMouseEvent(new Mouse { ScreenPosition = frame.Location, Flags = MouseFlags.PositionReport });
            app.LayoutAndDraw(true);

            var cells = app.Driver!.GetOutputBuffer().Contents!;
            cells[frame.Top, frame.Left + 2].Attribute.Should().Be(colors with { Style = TextStyle.Italic });
            dialog.MostFocused.Should().Be(dialog.InputField);
        }
    }

    [Fact]
    public void RenameDialog_PreservesStemSelectionOnOpenAndReplacesStemOnTyping()
    {
        using var app = CreateApp();
        using var dialog = new RenameDialog(@"D:\Work", "отчёт👩‍💻.txt", isDirectory: false, TestSettings.Default);

        app.Invoke(() =>
        {
            dialog.InputField.HasFocus.Should().BeTrue();
            dialog.InputField.SelectedText.Should().Be("отчёт👩‍💻");

            // Typing characters replaces only the selected stem and keeps .txt
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'n'));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'e'));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'w'));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);
        dialog.SubmittedName.Should().Be("new.txt");
    }

    [Fact]
    public void RenameDialog_UnchangedNameClosesWithoutSubmitting()
    {
        using var app = CreateApp();
        using var dialog = new RenameDialog(@"D:\Work", "file.txt", isDirectory: false, TestSettings.Default);

        app.Invoke(() => app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter)));
        app.Run(dialog);

        dialog.SubmittedName.Should().BeNull();
    }

    [Fact]
    public void RenameDialog_ReservedNameShowsErrorAndKeepsInput()
    {
        using var app = CreateApp();
        using var dialog = new RenameDialog(@"D:\Work", "file.txt", isDirectory: false, TestSettings.Default);

        app.Invoke(() =>
        {
            dialog.InputField.Text = "CON.txt";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            dialog.InputField.Text.Should().Be("CON.txt");
            dialog.ErrorText.Should().NotBeNullOrWhiteSpace();
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        app.Run(dialog);

        dialog.SubmittedName.Should().BeNull();
    }

    [Fact]
    public void NewFileDialog_PlaceholderDoesNotLeakIntoValueAndEmptyDoesNotSubmit()
    {
        using var app = CreateApp();
        using var dialog = new NewFileDialog(@"D:\Work\Projects", TestSettings.Default);

        app.Invoke(() =>
        {
            dialog.InputField.Text.Should().BeEmpty();
            dialog.InputField.Placeholder.Should().Be("New file.txt");

            // Empty Enter does not submit
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            dialog.SubmittedName.Should().BeNull();
            dialog.InputField.HasFocus.Should().BeTrue();

            dialog.InputField.Text = ".gitignore";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);
        dialog.SubmittedName.Should().Be(".gitignore");
    }

    [Fact]
    public void NewFolderDialog_SubmitsCyrillicNameWithSpaceAndDotVerbatim()
    {
        using var app = CreateApp();
        using var dialog = new NewFolderDialog(@"D:\Work", TestSettings.Default);

        app.Invoke(() =>
        {
            dialog.InputField.HasFocus.Should().BeTrue();
            dialog.InputField.Text = "Релиз 1.2";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });
        app.Run(dialog);

        dialog.SubmittedName.Should().Be("Релиз 1.2");
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(@"a\b", "Name must not contain path separators.")]
    public void NewFolderDialog_InvalidNameKeepsFocusAndInput(string name, string expectedError)
    {
        using var app = CreateApp();
        using var dialog = new NewFolderDialog(@"D:\Work", TestSettings.Default);

        app.Invoke(() =>
        {
            dialog.InputField.Text = name;
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            dialog.SubmittedName.Should().BeNull();
            dialog.InputField.HasFocus.Should().BeTrue();
            dialog.InputField.Text.Should().Be(name);
            dialog.ErrorText.Should().Be(expectedError);
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        app.Run(dialog);
    }

    [Fact]
    public void NewFolderDialog_EscCancelsValidName()
    {
        using var app = CreateApp();
        using var dialog = new NewFolderDialog(@"D:\Work", TestSettings.Default);

        app.Invoke(() =>
        {
            dialog.InputField.Text = "Temp";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
        });
        app.Run(dialog);

        dialog.SubmittedName.Should().BeNull();
    }

    private static IApplication CreateApp()
    {
        var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        return app;
    }
}
