using System.Runtime.CompilerServices;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal.Runtime;

internal static class TerminalGuiFactory
{
    public static IApplication Create(IComponentFactory factory) => (IApplication)CreateInstance(factory);

    // 2.6.0 ignores DriverDescriptor.CreateFactory during Init. Bind only the existing
    // factory constructor until Application.Create accepts IComponentFactory publicly.
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    [return: UnsafeAccessorType("Terminal.Gui.App.ApplicationImpl, Terminal.Gui")]
    private static extern object CreateInstance(IComponentFactory factory);
}
