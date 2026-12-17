namespace EasyMedia;

/// <summary>Decides how a row shows its full name on one line: font scale, and whether the size column fits.</summary>
public static class NameFitter
{
    public const double MinScaleBesideColumns = 0.6;

    public static (double Scale, bool ShowSize) Fit(double nameWidth, double sizeWidth, double rowWidth, double gap)
    {
        if (rowWidth <= 0 || nameWidth <= 0) return (1, false);
        if (sizeWidth > 0 && nameWidth + gap + sizeWidth <= rowWidth) return (1, true);
        // A name a little too long is shrunk to keep the columns; a much longer one takes the whole row.
        double room = rowWidth - gap - sizeWidth;
        if (sizeWidth > 0 && room > 0 && room / nameWidth >= MinScaleBesideColumns) return (room / nameWidth, true);
        if (nameWidth <= rowWidth) return (1, false);
        return (rowWidth / nameWidth, false);
    }
}
