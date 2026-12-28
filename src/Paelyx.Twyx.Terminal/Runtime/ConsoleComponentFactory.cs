using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal.Runtime;

// Keep the ANSI renderer, but read Windows key records before VT input folds
// Ctrl+Shift+letter and Ctrl+letter into the same control character.
internal sealed class ConsoleComponentFactory(Action wake, TerminalTheme theme) : WindowsComponentFactory
{
    private readonly AnsiComponentFactory _ansi = new(output: new PaneOutput(theme));

    public override IInput<WindowsConsole.InputRecord> CreateInput() =>
        new ConsoleInput(base.CreateInput(), wake);

    public override IOutput CreateOutput() => _ansi.CreateOutput();

    public override ISizeMonitor CreateSizeMonitor(IOutput output, IOutputBuffer outputBuffer) =>
        _ansi.CreateSizeMonitor(output, outputBuffer);
}
