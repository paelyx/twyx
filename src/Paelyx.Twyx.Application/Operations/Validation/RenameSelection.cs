using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Validation;

public static class RenameSelection
{
    public static int GetStemLengthInChars(string name, bool isDirectory) =>
        EntryExtension.GetStemLength(name, isDirectory);
}
