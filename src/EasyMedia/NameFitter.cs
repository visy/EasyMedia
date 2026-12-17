namespace EasyMedia;

/// <summary>Decides how a row shows its full name on one line: font scale, and whether the size column fits.</summary>
public static class NameFitter
{
    public static (double Scale, bool ShowSize) Fit(double nameWidth, double sizeWidth, double rowWidth, double gap)
    {
        if (rowWidth <= 0 || nameWidth <= 0) return (1, false);
        if (sizeWidth > 0 && nameWidth + gap + sizeWidth <= rowWidth) return (1, true);
        if (nameWidth <= rowWidth) return (1, false);
        return (rowWidth / nameWidth, false);
    }
}
