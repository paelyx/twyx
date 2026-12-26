using FluentAssertions;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Dialogs;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Dialogs;

[Collection(nameof(HeadlessTerminal))]
public class NameDialogsTests
{
    [Fact]
    public void RenameDialog_PreservesStemSelectionOnOpenAndReplacesStemOnTyping()
    {
        using var app = CreateApp();
        using var dialog = new RenameDialog(@"D:\Work", "отчёт👩‍💻.txt", isDirectory: false);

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
        using var dialog = new RenameDialog(@"D:\Work", "file.txt", isDirectory: false);

        app.Invoke(() => app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter)));
        app.Run(dialog);

        dialog.SubmittedName.Should().BeNull();
    }

    [Fact]
    public void RenameDialog_ReservedNameShowsErrorAndKeepsInput()
    {
        using var app = CreateApp();
        using var dialog = new RenameDialog(@"D:\Work", "file.txt", isDirectory: false);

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
        using var dialog = new NewFileDialog(@"D:\Work\Projects");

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
        using var dialog = new NewFolderDialog(@"D:\Work");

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
        using var dialog = new NewFolderDialog(@"D:\Work");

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
        using var dialog = new NewFolderDialog(@"D:\Work");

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
