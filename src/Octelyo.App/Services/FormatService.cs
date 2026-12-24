using Octelyo.Localization;

namespace Octelyo.App.Services;

/// <summary>
/// Locale-aware formatting helpers for data volume and network speed values.
/// Uses decimal SI units (KB/MB/GB/TB) or binary IEC units consistently via Octelyo.Localization.
/// </summary>
public static class FormatService
{
    public static string FormatBytes(double bytes, bool autoUnits = true)
    {
        var abs = Math.Max(0, bytes);
        if (!autoUnits)
        {
            var mib = abs / (1024.0 * 1024.0);
            return $"{L.FormatNumber(mib, "N2")} {L.Get("Unit.MiB")}";
        }

        if (abs < 1024.0)
            return $"{L.FormatNumber(abs, "N0")} {L.Get("Unit.B")}";
        if (abs < 1024.0 * 1024.0)
            return $"{L.FormatNumber(abs / 1024.0, "N1")} {L.Get("Unit.KiB")}";
        if (abs < 1024.0 * 1024.0 * 1024.0)
            return $"{L.FormatNumber(abs / (1024.0 * 1024.0), "N1")} {L.Get("Unit.MiB")}";
        if (abs < 1024.0 * 1024.0 * 1024.0 * 1024.0)
            return $"{L.FormatNumber(abs / (1024.0 * 1024.0 * 1024.0), "N2")} {L.Get("Unit.GiB")}";

        return $"{L.FormatNumber(abs / (1024.0 * 1024.0 * 1024.0 * 1024.0), "N2")} {L.Get("Unit.TiB")}";
    }

    public static string FormatBytesPerSecond(double bytesPerSecond, bool autoUnits = true)
    {
        var abs = Math.Max(0, bytesPerSecond);
        if (!autoUnits)
        {
            var mibps = abs / (1024.0 * 1024.0);
            return $"{L.FormatNumber(mibps, "N2")} {L.Get("Unit.MiBps")}";
        }

        if (abs < 1024.0)
            return $"{L.FormatNumber(abs, "N0")} {L.Get("Unit.Bps")}";
        if (abs < 1024.0 * 1024.0)
            return $"{L.FormatNumber(abs / 1024.0, "N1")} {L.Get("Unit.KiBps")}";
        if (abs < 1024.0 * 1024.0 * 1024.0)
            return $"{L.FormatNumber(abs / (1024.0 * 1024.0), "N2")} {L.Get("Unit.MiBps")}";

        return $"{L.FormatNumber(abs / (1024.0 * 1024.0 * 1024.0), "N2")} {L.Get("Unit.GiBps")}";
    }

    public static string FormatPercent(double percent) =>
        $"{L.FormatNumber(Math.Clamp(percent, 0, 999.9), "N1")} %";
}
