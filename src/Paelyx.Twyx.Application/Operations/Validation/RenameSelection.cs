namespace Paelyx.Twyx.Application.Operations.Validation;

public static class RenameSelection
{
    public static int GetStemLengthInChars(string name, bool isDirectory)
    {
        if (string.IsNullOrEmpty(name) || isDirectory)
            return name?.Length ?? 0;

        var lastDot = name.LastIndexOf('.');
        return lastDot > 0 && lastDot < name.Length - 1 ? lastDot : name.Length;
    }
}
