namespace HezbClean.App.Infrastructure;

using System.Globalization;

public static class Formatting
{
    public static string Size(long bytes)
    {
        const double gb = 1024d * 1024d * 1024d;
        const double mb = 1024d * 1024d;

        if (bytes >= gb)
        {
            return (bytes / gb).ToString("N1", CultureInfo.CurrentCulture) + " GB";
        }

        if (bytes >= mb)
        {
            return (bytes / mb).ToString("N0", CultureInfo.CurrentCulture) + " MB";
        }

        return (bytes / 1024d).ToString("N0", CultureInfo.CurrentCulture) + " KB";
    }

    public static string Count(int value) => value.ToString("N0", CultureInfo.CurrentCulture);
}
