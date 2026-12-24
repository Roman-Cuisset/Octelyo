using Octelyo.Abstractions;
using Octelyo.Localization;

namespace Octelyo.App.Services;

/// <summary>
/// Locale-aware formatting helpers for data volume and network speed values.
/// Strictly distinguishes binary IEC units (Kio/Mio/Gio/Tio), decimal SI units (ko/Mo/Go/To),
/// and bit-based transfer rates (bit/s, kbit/s, Mbit/s, Gbit/s).
/// Internal calculations remain exact; rounding happens only for display.
/// </summary>
public static class FormatService
{
    public static string FormatBytes(
        double bytes,
        bool autoUnits = true,
        UnitSystem unitSystem = UnitSystem.BinaryIec)
    {
        var abs = Math.Max(0, bytes);

        if (unitSystem == UnitSystem.DecimalSi)
        {
            if (!autoUnits)
            {
                return $"{L.FormatNumber(abs / 1_000_000.0, "N2")} {L.Get("Unit.MB")}";
            }

            if (abs < 1_000.0)
                return $"{L.FormatNumber(abs, "N0")} {L.Get("Unit.B")}";
            if (abs < 1_000_000.0)
                return $"{L.FormatNumber(abs / 1_000.0, "N1")} {L.Get("Unit.KB")}";
            if (abs < 1_000_000_000.0)
                return $"{L.FormatNumber(abs / 1_000_000.0, "N1")} {L.Get("Unit.MB")}";
            if (abs < 1_000_000_000_000.0)
                return $"{L.FormatNumber(abs / 1_000_000_000.0, "N2")} {L.Get("Unit.GB")}";

            return $"{L.FormatNumber(abs / 1_000_000_000_000.0, "N2")} {L.Get("Unit.TB")}";
        }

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

    public static string FormatBytesPerSecond(
        double bytesPerSecond,
        bool autoUnits = true,
        UnitSystem unitSystem = UnitSystem.BinaryIec,
        bool useBits = false)
    {
        var abs = Math.Max(0, bytesPerSecond);

        if (useBits)
        {
            var bitsPerSecond = abs * 8.0;
            if (!autoUnits)
            {
                return $"{L.FormatNumber(bitsPerSecond / 1_000_000.0, "N2")} {L.Get("Unit.MbitPerSec")}";
            }

            if (bitsPerSecond < 1_000.0)
                return $"{L.FormatNumber(bitsPerSecond, "N0")} {L.Get("Unit.BitPerSec")}";
            if (bitsPerSecond < 1_000_000.0)
                return $"{L.FormatNumber(bitsPerSecond / 1_000.0, "N1")} {L.Get("Unit.KbitPerSec")}";
            if (bitsPerSecond < 1_000_000_000.0)
                return $"{L.FormatNumber(bitsPerSecond / 1_000_000.0, "N2")} {L.Get("Unit.MbitPerSec")}";

            return $"{L.FormatNumber(bitsPerSecond / 1_000_000_000.0, "N2")} {L.Get("Unit.GbitPerSec")}";
        }

        if (unitSystem == UnitSystem.DecimalSi)
        {
            if (!autoUnits)
            {
                return $"{L.FormatNumber(abs / 1_000_000.0, "N2")} {L.Get("Unit.MBps")}";
            }

            if (abs < 1_000.0)
                return $"{L.FormatNumber(abs, "N0")} {L.Get("Unit.Bps")}";
            if (abs < 1_000_000.0)
                return $"{L.FormatNumber(abs / 1_000.0, "N1")} {L.Get("Unit.KBps")}";
            if (abs < 1_000_000_000.0)
                return $"{L.FormatNumber(abs / 1_000_000.0, "N2")} {L.Get("Unit.MBps")}";

            return $"{L.FormatNumber(abs / 1_000_000_000.0, "N2")} {L.Get("Unit.GBps")}";
        }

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

    public static string FormatSignedPercent(double percent) =>
        $"{(percent >= 0 ? "+" : string.Empty)}{L.FormatNumber(percent, "N1")} %";
}
