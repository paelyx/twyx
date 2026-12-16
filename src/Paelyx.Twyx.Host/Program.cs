using Paelyx.Twyx.Host;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;

var path = Directory.GetCurrentDirectory();
using var app = Application.Create();

app.AnsiStartupGate = new();
app.Init();
using var window = new MainWindow(path);
using var cancellation = new CancellationTokenSource();
var token = cancellation.Token;
var lifetime = new Lock();

app.Keyboard.KeyBindings.Clear();
app.Keyboard.KeyDown += (_, key) =>
{
    if (KeyboardInput.IsQuit(key))
    {
        key.Handled = true;
        app.RequestStop();
    }
};

window.DrawComplete += OnFirstDraw;
try
{
    app.Run(window);
}
finally
{
    lock (lifetime)
        cancellation.Cancel();
}

void OnFirstDraw(object? sender, DrawEventArgs args)
{
    window.DrawComplete -= OnFirstDraw;
    _ = Task.Run(LoadDirectory, token);
}

void LoadDirectory()
{
    var listing = DirectoryReader.Read(path, token);

    // Keep the application alive while queuing the result, never during I/O.
    lock (lifetime)
    {
        if (!token.IsCancellationRequested)
            app.Invoke(() => window.ShowDirectory(listing));
    }
}
