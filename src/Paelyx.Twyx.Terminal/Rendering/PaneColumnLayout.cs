namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct PaneColumnLayout(
    int Width,
    int NameX,
    int NameWidth,
    bool ShowType,
    int TypeX,
    int TypeWidth,
    bool ShowDate,
    int DateX,
    int DateWidth,
    bool ShowSize,
    int SizeX,
    int SizeWidth)
{
    private const int LeftPadding = 1;
    private const int RightPadding = 1;
    private const int ColumnGap = 2;

    public const int DefaultTypeWidth = 7;
    public const int DefaultDateWidth = 10;
    public const int DefaultSizeWidth = 9;

    private const int MinWidthForSize = 28;
    private const int MinWidthForDate = 42;
    private const int MinWidthForType = 51;

    public bool HasMetadataColumns => ShowSize;

    public static PaneColumnLayout Create(int width)
    {
        if (width < MinWidthForSize)
        {
            return new(
                Width: width,
                NameX: LeftPadding,
                NameWidth: Math.Max(0, width - LeftPadding),
                ShowType: false,
                TypeX: 0,
                TypeWidth: 0,
                ShowDate: false,
                DateX: 0,
                DateWidth: 0,
                ShowSize: false,
                SizeX: 0,
                SizeWidth: 0);
        }

        var sizeX = width - RightPadding - DefaultSizeWidth;
        var showDate = width >= MinWidthForDate;
        var dateX = showDate ? sizeX - ColumnGap - DefaultDateWidth : 0;
        var showType = width >= MinWidthForType;
        var typeX = showType ? dateX - ColumnGap - DefaultTypeWidth : 0;

        var firstRightColumnX = showType ? typeX : showDate ? dateX : sizeX;
        var nameWidth = Math.Max(0, firstRightColumnX - ColumnGap - LeftPadding);

        return new(
            Width: width,
            NameX: LeftPadding,
            NameWidth: nameWidth,
            ShowType: showType,
            TypeX: typeX,
            TypeWidth: showType ? DefaultTypeWidth : 0,
            ShowDate: showDate,
            DateX: dateX,
            DateWidth: showDate ? DefaultDateWidth : 0,
            ShowSize: true,
            SizeX: sizeX,
            SizeWidth: DefaultSizeWidth);
    }
}
