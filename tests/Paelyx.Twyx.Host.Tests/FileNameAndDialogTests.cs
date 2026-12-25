using FluentAssertions;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Terminal;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests;

[Collection(nameof(HeadlessTerminal))]
public class FileNameAndDialogTests
{
    [Theory]
    [InlineData("notes.txt")]
    [InlineData("main.cs")]
    [InlineData(".gitignore")]
    [InlineData("LICENSE")]
    [InlineData(".env")]
    [InlineData(".env.local")]
    [InlineData("отчёт.txt")]
    [InlineData("release.1.0")]
    [InlineData("photo-👩‍💻.png")]
    public void EntryNameValidator_AcceptsValidNames(string name)
    {
        EntryNameValidator.ValidateSingleName(name).Should().BeNull();
    }

    [Theory]
    [InlineData("", NameValidationError.Empty)]
    [InlineData(".", NameValidationError.DotName)]
    [InlineData("..", NameValidationError.DotName)]
    [InlineData(@"a\b", NameValidationError.ContainsSeparator)]
    [InlineData("a/b", NameValidationError.ContainsSeparator)]
    [InlineData("a:b", NameValidationError.InvalidCharacters)]
    [InlineData("a*b", NameValidationError.InvalidCharacters)]
    [InlineData("a?b", NameValidationError.InvalidCharacters)]
    [InlineData("bad\u0001name", NameValidationError.InvalidCharacters)]
    [InlineData("bad\u001Fname", NameValidationError.InvalidCharacters)]
    [InlineData("trailing ", NameValidationError.TrailingDotOrSpace)]
    [InlineData("trailing.", NameValidationError.TrailingDotOrSpace)]
    [InlineData("CON", NameValidationError.ReservedDeviceName)]
    [InlineData("CON.txt", NameValidationError.ReservedDeviceName)]
    [InlineData("NUL.md", NameValidationError.ReservedDeviceName)]
    [InlineData("COM1.log", NameValidationError.ReservedDeviceName)]
    [InlineData("lpt9.dat", NameValidationError.ReservedDeviceName)]
    [InlineData("AUX .txt", NameValidationError.ReservedDeviceName)]
    public void EntryNameValidator_RejectsInvalidAndReservedNames(string name, NameValidationError expected)
    {
        EntryNameValidator.ValidateSingleName(name).Should().Be(expected);
    }

    [Theory]
    [InlineData("отчёт.txt", false, "отчёт")]
    [InlineData("archive.tar.gz", false, "archive.tar")]
    [InlineData(".env", false, ".env")]
    [InlineData(".env.local", false, ".env")]
    [InlineData("README", false, "README")]
    [InlineData("release.1.0", true, "release.1.0")]
    [InlineData("отчёт👩‍💻.txt", false, "отчёт👩‍💻")]
    public void RenameSelection_SelectsStemForFilesAndFullNameForDirectories(string name, bool isDirectory, string expectedSelected)
    {
        var stemChars = RenameSelection.GetStemLengthInChars(name, isDirectory);
        name[..stemChars].Should().Be(expectedSelected);
    }

    [Fact]
    public void RenameDialog_PreservesStemSelectionOnOpenAndReplacesStemOnTyping()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        using var dialog = new RenameDialog(@"D:\Work", "отчёт👩‍💻.txt", isDirectory: false);
        var hadFocus = false;
        string? initialSelected = null;

        app.Invoke(() =>
        {
            hadFocus = dialog.InputField.HasFocus;
            initialSelected = dialog.InputField.SelectedText;

            // Typing characters replaces only the selected stem and keeps .txt
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'n'));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'e'));
            app.Keyboard.RaiseKeyDownEvent(new Key((KeyCode)'w'));
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);
        hadFocus.Should().BeTrue();
        initialSelected.Should().Be("отчёт👩‍💻");
        dialog.SubmittedName.Should().Be("new.txt");
    }

    [Fact]
    public void RenameDialog_UnchangedNameClosesWithoutSubmittingAndInvalidNameKeepsInput()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        using (var unchanged = new RenameDialog(@"D:\Work", "file.txt", isDirectory: false))
        {
            app.Invoke(() => app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter)));
            app.Run(unchanged);
            unchanged.SubmittedName.Should().BeNull();
        }

        using (var invalid = new RenameDialog(@"D:\Work", "file.txt", isDirectory: false))
        {
            string? textAfterError = null;
            string? errorAfterInvalid = null;
            app.Invoke(() =>
            {
                invalid.InputField.Text = "CON.txt";
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
                textAfterError = invalid.InputField.Text;
                errorAfterInvalid = invalid.ErrorText;
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            });

            app.Run(invalid);
            textAfterError.Should().Be("CON.txt");
            errorAfterInvalid.Should().NotBeNullOrWhiteSpace();
            invalid.SubmittedName.Should().BeNull();
        }
    }

    [Fact]
    public void NewFileDialog_PlaceholderDoesNotLeakIntoValueAndEmptyDoesNotSubmit()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        using var dialog = new NewFileDialog(@"D:\Work\Проекты");
        string? observedText = null;
        string? observedPlaceholder = null;
        string? submittedAfterEmptyEnter = "unset";
        var hasFocusAfterEmptyEnter = false;

        app.Invoke(() =>
        {
            observedText = dialog.InputField.Text;
            observedPlaceholder = dialog.InputField.Placeholder;

            // Empty Enter does not submit
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            submittedAfterEmptyEnter = dialog.SubmittedName;
            hasFocusAfterEmptyEnter = dialog.InputField.HasFocus;

            dialog.InputField.Text = ".gitignore";
            app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
        });

        app.Run(dialog);
        observedText.Should().BeEmpty();
        observedPlaceholder.Should().Be("New file.txt");
        submittedAfterEmptyEnter.Should().BeNull();
        hasFocusAfterEmptyEnter.Should().BeTrue();
        dialog.SubmittedName.Should().Be(".gitignore");
    }

    [Fact]
    public void NewFolderDialog_AcceptsUnicodeWithDotsRejectsSeparatorsAndSupportsEscCancel()
    {
        using var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();

        using (var dialog = new NewFolderDialog(@"D:\Work\Проекты"))
        {
            var focused = false;
            string? textAfterInvalid = null;
            string? errorAfterInvalid = null;

            app.Invoke(() =>
            {
                focused = dialog.InputField.HasFocus;

                // Empty Enter does not submit
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
                dialog.SubmittedName.Should().BeNull();

                // Nested path separator rejected, entered text preserved
                dialog.InputField.Text = @"a\b";
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
                textAfterInvalid = dialog.InputField.Text;
                errorAfterInvalid = dialog.ErrorText;

                // Valid Unicode name with space and dot submits verbatim
                dialog.InputField.Text = "Релиз 1.2";
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Enter));
            });

            app.Run(dialog);
            focused.Should().BeTrue();
            textAfterInvalid.Should().Be(@"a\b");
            errorAfterInvalid.Should().NotBeNullOrWhiteSpace();
            dialog.SubmittedName.Should().Be("Релиз 1.2");
        }

        using (var cancelled = new NewFolderDialog(@"D:\Work"))
        {
            app.Invoke(() =>
            {
                cancelled.InputField.Text = "Temp";
                app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Esc));
            });

            app.Run(cancelled);
            cancelled.SubmittedName.Should().BeNull();
        }
    }
}
