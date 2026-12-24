using Octelyo.Abstractions;
using Octelyo.Localization;

namespace Octelyo.App.Services;

/// <summary>
/// Strictly isolated, deterministic synthetic dataset for UI preview and visual verification only.
/// NEVER writes to SQLite, NEVER touches OctetLedger.Core, and tags every item with IsSyntheticDemo = true.
/// </summary>
public static class DemoDataProvider
{
    public const int DeterministicSeed = 20260201;

    public static (double DownloadBps, double UploadBps) GetInstantRates() =>
        (6.42 * 1024 * 1024, 1.38 * 1024 * 1024);

    public static IReadOnlyList<TrafficChartPoint> GetTrafficSeries(StatsPeriod period)
    {
        var rng = new Random(DeterministicSeed + (int)period * 97);
        var now = new DateTimeOffset(2026, 12, 24, 16, 0, 0, TimeSpan.Zero);

        var (count, step, labelFmt) = period switch
        {
            StatsPeriod.Today => (24, TimeSpan.FromHours(1), "HH:mm"),
            StatsPeriod.Yesterday => (24, TimeSpan.FromHours(1), "HH:mm"),
            StatsPeriod.Last7Days => (7, TimeSpan.FromDays(1), "dd/MM"),
            StatsPeriod.Last30Days => (30, TimeSpan.FromDays(1), "dd/MM"),
            StatsPeriod.CurrentMonth => (24, TimeSpan.FromDays(1), "dd/MM"),
            StatsPeriod.PreviousMonth => (30, TimeSpan.FromDays(1), "dd/MM"),
            StatsPeriod.CurrentYear => (12, TimeSpan.FromDays(30), "MMM"),
            StatsPeriod.PreviousYear => (12, TimeSpan.FromDays(30), "MMM"),
            StatsPeriod.AllHistory => (18, TimeSpan.FromDays(30), "MMM yy"),
            _ => (14, TimeSpan.FromDays(1), "dd/MM")
        };

        var scaleBytes = step.TotalHours <= 1.5
            ? 140.0 * 1024 * 1024
            : step.TotalDays <= 1.5
                ? 2.4 * 1024 * 1024 * 1024
                : 68.0 * 1024 * 1024 * 1024;

        var start = now - TimeSpan.FromTicks(step.Ticks * (count - 1));
        var list = new List<TrafficChartPoint>(count);
        for (var i = 0; i < count; i++)
        {
            var ts = start + TimeSpan.FromTicks(step.Ticks * i);
            var wave = 0.55 + 0.45 * Math.Sin((i / (double)Math.Max(1, count - 1)) * Math.PI * 2.2 - 0.6);
            var dl = scaleBytes * (0.28 + wave * 0.72) * (0.82 + rng.NextDouble() * 0.36);
            var ul = dl * (0.14 + rng.NextDouble() * 0.14);
            var label = L.FormatDate(ts, labelFmt);
            list.Add(new TrafficChartPoint(ts, label, dl, ul, IsSyntheticDemo: true));
        }
        return list;
    }

    public static IReadOnlyList<ApplicationTrafficItem> GetSampleApplications()
    {
        var raw = new (string Id, string Name, string CategoryKey, double DlGiB, double UlGiB, double[] Spark)[]
        {
            ("browser", "Chromium Browser", "Apps.Category.Browser", 4.82, 0.41, [12, 24, 38, 30, 52, 46, 61, 48]),
            ("media", "Stream Player", "Apps.Category.Media", 2.94, 0.08, [4, 18, 42, 45, 39, 12, 8, 22]),
            ("sync", "Cloud Drive Sync", "Apps.Category.Sync", 0.91, 1.46, [15, 19, 28, 34, 21, 18, 26, 30]),
            ("dev", "Package Manager", "Apps.Category.Dev", 1.18, 0.12, [2, 6, 48, 22, 4, 2, 16, 8]),
            ("call", "Video Conferencing", "Apps.Category.Comms", 0.64, 0.59, [0, 0, 26, 32, 30, 28, 12, 0]),
            ("updates", "System Updates", "Apps.Category.System", 0.52, 0.04, [30, 12, 4, 0, 0, 8, 18, 6])
        };

        var total = raw.Sum(x => x.DlGiB + x.UlGiB);
        const double gib = 1024.0 * 1024 * 1024;
        return raw.Select(x => new ApplicationTrafficItem(
            x.Id,
            x.Name,
            L.Get(x.CategoryKey),
            x.DlGiB * gib,
            x.UlGiB * gib,
            (x.DlGiB + x.UlGiB) / total * 100.0,
            x.Spark,
            IsSyntheticDemo: true)).ToList();
    }

    public static IReadOnlyList<BudgetItemModel> GetSampleBudgets()
    {
        const double gib = 1024.0 * 1024 * 1024;
        return
        [
            new("daily-home", L.Get("Demo.Budget.Daily"), BudgetPeriodKind.Daily, 15 * gib, 9.8 * gib, 80, 12.6 * gib, IsSyntheticDemo: true),
            new("weekly-mobile", L.Get("Demo.Budget.Weekly"), BudgetPeriodKind.Weekly, 40 * gib, 34.4 * gib, 80, 42.1 * gib, IsSyntheticDemo: true),
            new("monthly-isp", L.Get("Demo.Budget.Monthly"), BudgetPeriodKind.Monthly, 500 * gib, 284.5 * gib, 85, 368.0 * gib, IsSyntheticDemo: true)
        ];
    }
}
