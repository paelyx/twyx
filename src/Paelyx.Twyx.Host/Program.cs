using Paelyx.Twyx.Host;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;

var navigation = new DirectoryNavigation(Directory.GetCurrentDirectory());
using var app = Application.Create();

app.AnsiStartupGate = new();
app.Init();
if (app.Driver is { SupportsTrueColor: true } driver)
    driver.Force16Colors = false;

using var window = new MainWindow(navigation);
using var loader = new DirectoryLoader(action => app.Invoke(action), () => window.SetNeedsDraw());

app.Keyboard.KeyBindings.Clear();
app.Keyboard.KeyDown += (_, key) =>
{
    if (KeyboardInput.GetCommand(key) is not { } command)
        return;

    key.Handled = true;
    if (command == NavigationCommand.Quit)
    {
        app.RequestStop();
        return;
    }

    if (navigation.Execute(command, window.Rows) is { } request)
        _ = loader.LoadAsync(request);

    window.SetNeedsDraw();
};

window.DrawComplete += OnFirstDraw;
app.Run(window);

void OnFirstDraw(object? sender, DrawEventArgs args)
{
    window.DrawComplete -= OnFirstDraw;
    _ = loader.LoadAsync(navigation.InitialRead());
}
