namespace Paelyx.Twyx.Host.Tests.Infrastructure;

// Use the same xUnit collection for tests that temporarily change the process environment.
internal static class HeadlessTerminal
{
    public static T Create<T>(Func<T> create)
    {
        const string setting = "DisableRealDriverIO";
        var previous = Environment.GetEnvironmentVariable(setting);
        try
        {
            Environment.SetEnvironmentVariable(setting, "1");
            return create();
        }
        finally
        {
            Environment.SetEnvironmentVariable(setting, previous);
        }
    }
}
