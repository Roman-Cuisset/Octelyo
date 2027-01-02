using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;
using OctetLedger.Core;

namespace Octelyo.Engine;

/// <summary>
/// Thin adapter over the shared <c>OctetLedger.Core</c> engine (pinned commit v0.17.0).
/// Avoids duplicating counter reading, physical/virtual filtering, rate math, and SQLite storage.
/// </summary>
public sealed class OctetLedgerEngineInfo
{
    public const string SourceRepository = "https://github.com/Roman-Cuisset/octet-ledger";
    public const string PinnedTag = "v0.17.0";
    public const string PinnedCommit = "bb43e8318bf800553b7a3aa4e1aa332c7091b025";
    public const int SchemaVersion = TrafficStore.CurrentSchemaVersion;

    public static string ProductVersion { get; } = ResolveProductVersion();

    private static string ResolveProductVersion()
    {
        var attr = typeof(OctetLedgerEngineInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(attr)) return "1.0.0-rc.4";
        var plus = attr.IndexOf('+');
        return plus > 0 ? attr[..plus] : attr;
    }
}

public sealed class OctetLedgerNetworkMonitor : INetworkMonitor
{
    // Additive vendor VPN markers supplementing OctetLedger.Core.NetworkInterfaceClassifier v0.13.0.
    private static readonly string[] ExtraVpnMarkers =
    [
        "NordLynx", "ProtonVPN", "Mullvad", "Cloudflare WARP", "ZeroTier", "SoftEther",
        "AnyConnect", "Fortinet", "PANGP", "GlobalProtect"
    ];

    private static readonly string[] ExtraHypervisorMarkers =
    [
        "Hyper-V", "vEthernet", "vSwitch", "WSL", "VirtualBox", "VMware", "Docker"
    ];

    public IReadOnlyList<NetworkInterfaceInfo> ReadInterfaces(bool includeFilterDuplicates = false)
    {
        var snapshots = includeFilterDuplicates
            ? NetworkInterfaceReader.ReadAll()
            : NetworkInterfaceReader.ReadDistinct();
        return snapshots.Select(ToInfo).ToArray();
    }

    public NetworkInterfaceInfo? SelectPrimary(
        IReadOnlyList<NetworkInterfaceInfo> interfaces,
        string? preferredInterfaceId = null)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        var snapshots = interfaces.Select(ToSnapshot).ToArray();
        var selected = NetworkInterfaceSelector.SelectPrimary(snapshots, preferredInterfaceId);
        return selected is null ? null : interfaces.FirstOrDefault(i =>
            string.Equals(i.Id, selected.Id, StringComparison.OrdinalIgnoreCase));
    }

    public TrafficRateInfo CalculateRate(NetworkInterfaceInfo previous, NetworkInterfaceInfo current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        var rate = TrafficRateCalculator.Calculate(ToSnapshot(previous), ToSnapshot(current));
        return new TrafficRateInfo(current.Id, rate.ReceivedBytesPerSecond, rate.SentBytesPerSecond);
    }

    public static bool IsPhysicalByEngine(string name, string description, string type) =>
        NetworkInterfaceSelector.IsLikelyPhysical(name, description, type);

    public static IReadOnlyList<NetworkInterfaceInfo> CollapseFilterDuplicates(IEnumerable<NetworkInterfaceInfo> interfaces)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        var collapsed = NetworkInterfaceReader.CollapseDuplicates(interfaces.Select(ToSnapshot));
        return collapsed.Select(ToInfo).ToArray();
    }

    public static InterfaceClassification Classify(string name, string description, string type)
    {
        var core = NetworkInterfaceClassifier.Classify(name, description, type);
        if (core.Category == NetworkInterfaceCategory.Loopback)
            return InterfaceClassification.Loopback;

        var identity = string.IsNullOrWhiteSpace(description) ? name : description;

        if (core.Category is NetworkInterfaceCategory.HypervisorVirtual or NetworkInterfaceCategory.ContainerVirtual ||
            ContainsAnyDelimitedMarker(identity, ExtraHypervisorMarkers))
            return InterfaceClassification.VirtualHypervisor;

        if (core.Category is NetworkInterfaceCategory.VpnTunnel or NetworkInterfaceCategory.VirtualTunTap ||
            string.Equals(type, "PropVirtual", StringComparison.OrdinalIgnoreCase) ||
            ContainsAnyDelimitedMarker(identity, ExtraVpnMarkers) ||
            ContainsAnyDelimitedMarker(name, ExtraVpnMarkers))
            return InterfaceClassification.VirtualVpn;

        if (core.IsLikelyPhysical)
            return InterfaceClassification.Physical;

        return InterfaceClassification.VirtualOther;
    }

    public static NetworkInterfaceInfo ToInfo(NetworkInterfaceSnapshot snapshot)
    {
        var isPhysical = NetworkInterfaceSelector.IsLikelyPhysical(snapshot.Name, snapshot.Description, snapshot.Type);
        return new NetworkInterfaceInfo(
            snapshot.Id,
            snapshot.Name,
            snapshot.Description,
            snapshot.Type,
            snapshot.Status,
            snapshot.SpeedBitsPerSecond,
            snapshot.BytesReceived,
            snapshot.BytesSent,
            snapshot.CapturedAt,
            isPhysical,
            Classify(snapshot.Name, snapshot.Description, snapshot.Type));
    }

    public static HashSet<string> SelectIncludedInterfaceIds(
        IReadOnlyList<NetworkInterfaceInfo> interfaces,
        bool manualSelection,
        IReadOnlyList<string>? selectedInterfaceIds,
        string? preferredInterfaceId = null)
    {
        if (manualSelection && selectedInterfaceIds is { Count: > 0 })
        {
            return new HashSet<string>(
                interfaces.Where(i => selectedInterfaceIds.Contains(i.Id, StringComparer.OrdinalIgnoreCase)).Select(i => i.Id),
                StringComparer.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(preferredInterfaceId) &&
            interfaces.Any(i => string.Equals(i.Id, preferredInterfaceId, StringComparison.OrdinalIgnoreCase)))
        {
            return new HashSet<string>([preferredInterfaceId], StringComparer.OrdinalIgnoreCase);
        }

        return new HashSet<string>(
            interfaces.Where(i => i.IsPhysicalByEngine && i.Classification != InterfaceClassification.Loopback)
                .Select(i => i.Id),
            StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<TrackedInterfaceInfo> DescribeInterfaces(
        IReadOnlyList<NetworkInterfaceInfo> interfaces,
        bool manualSelection,
        IReadOnlyList<string>? selectedInterfaceIds,
        string? preferredInterfaceId = null)
    {
        var included = SelectIncludedInterfaceIds(interfaces, manualSelection, selectedInterfaceIds, preferredInterfaceId);
        return interfaces.Select(i =>
        {
            var isIncluded = included.Contains(i.Id);
            var reasonCode = isIncluded
                ? (manualSelection ? "included_manual" : "included_physical")
                : i.Classification switch
                {
                    InterfaceClassification.Loopback => "excluded_loopback",
                    InterfaceClassification.VirtualVpn => "excluded_vpn",
                    InterfaceClassification.VirtualHypervisor => "excluded_hypervisor",
                    InterfaceClassification.VirtualOther => "excluded_virtual",
                    _ => manualSelection ? "excluded_manual" : "excluded_other"
                };
            return new TrackedInterfaceInfo(
                i.Id, i.Name, i.Description, i.Type, i.Status, i.SpeedBitsPerSecond,
                i.Classification, i.IsPhysicalByEngine, isIncluded, reasonCode);
        }).ToArray();
    }

    public static NetworkInterfaceSnapshot ToSnapshot(NetworkInterfaceInfo info) =>
        new(
            info.Id,
            info.Name,
            info.Description,
            info.Type,
            info.Status,
            info.SpeedBitsPerSecond,
            info.BytesReceived,
            info.BytesSent,
            info.CapturedAt);

    private static bool ContainsAnyDelimitedMarker(string text, string[] markers)
    {
        foreach (var marker in markers)
        {
            var start = 0;
            while (start < text.Length)
            {
                var idx = text.IndexOf(marker, start, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) break;
                var end = idx + marker.Length;
                if ((idx == 0 || !char.IsLetterOrDigit(text[idx - 1])) &&
                    (end == text.Length || !char.IsLetterOrDigit(text[end])))
                {
                    return true;
                }
                start = end;
            }
        }
        return false;
    }
}

/// <summary>
/// Wraps <see cref="TrafficStore"/> with an explicit Octelyo database path so Octelyo never opens
/// or modifies OctetLedger's database.
/// </summary>
public sealed class OctetLedgerTrafficHistoryStore : ITrafficHistoryStore
{
    private readonly TrafficStore inner;

    public OctetLedgerTrafficHistoryStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        inner = new TrafficStore(Path.GetFullPath(databasePath));
    }

    public string DatabasePath => inner.DatabasePath;

    public TrafficSampleResult CollectCurrent(Func<IReadOnlyList<NetworkInterfaceInfo>> capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        var capturedAt = DateTimeOffset.UtcNow;
        var result = inner.CollectCurrent(() =>
        {
            var items = capture();
            return items.Select(OctetLedgerNetworkMonitor.ToSnapshot).ToArray();
        });
        return new TrafficSampleResult(
            result.InterfacesObserved,
            result.BaselinesCreated,
            result.BytesReceived,
            result.BytesSent,
            capturedAt);
    }

    public sealed record StoredAdapterMetadata(
        string InterfaceId,
        string Name,
        string Description,
        string Type);

    /// <summary>Lists registered adapters via OctetLedger.Core v0.17.0 without scanning traffic rows.</summary>
    public IReadOnlyList<StoredAdapterMetadata> ReadAdapters() =>
        inner.ListInterfaces()
            .Select(a => new StoredAdapterMetadata(a.InterfaceId, a.Name, a.Description, a.Type))
            .ToArray();

    public IReadOnlyList<TrafficBucketInfo> ReadBuckets(DateTimeOffset fromUtc) =>
        ReadBucketsInRange(fromUtc, toUtcExclusive: null, interfaceIds: null);

    /// <summary>Reads bounded traffic buckets via OctetLedger.Core v0.17.0 indexed query API.</summary>
    public IReadOnlyList<TrafficBucketInfo> ReadBucketsInRange(
        DateTimeOffset fromUtc,
        DateTimeOffset? toUtcExclusive = null,
        IReadOnlyCollection<string>? interfaceIds = null,
        bool includeDailyArchives = true,
        bool includeZeroTraffic = true,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string>? ids = interfaceIds switch
        {
            null => null,
            IReadOnlyList<string> list => list,
            _ => interfaceIds.ToArray()
        };

        var filter = new TrafficQueryFilter(
            FromUtc: fromUtc,
            ToUtc: toUtcExclusive,
            InterfaceIds: ids,
            IncludeDailyArchives: includeDailyArchives,
            IncludeZeroTraffic: includeZeroTraffic);

        return inner.ReadBucketsRange(filter, cancellationToken)
            .Select(b => new TrafficBucketInfo(
                b.InterfaceId,
                b.InterfaceName,
                b.MinuteUtc,
                b.BytesReceived,
                b.BytesSent,
                b.IntervalSeconds,
                b.PeakBytesPerSecond,
                b.LongestIntervalSeconds,
                b.InterfaceDescription,
                b.InterfaceType,
                b.IsDailyArchive))
            .ToArray();
    }

    /// <summary>Streams traffic buckets via OctetLedger.Core v0.17.0 indexed query API without duplicating SQL.</summary>
    public int StreamBucketsInRange(
        DateTimeOffset fromUtc,
        DateTimeOffset? toUtcExclusive,
        IReadOnlyCollection<string> interfaceIds,
        Action<string, DateTimeOffset, long, long, double, double, double, bool> onRow,
        bool includeDailyArchives = true,
        bool includeZeroTraffic = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(interfaceIds);
        ArgumentNullException.ThrowIfNull(onRow);
        if (interfaceIds.Count == 0) return 0;

        IReadOnlyList<string> ids = interfaceIds as IReadOnlyList<string> ?? interfaceIds.ToArray();
        var filter = new TrafficQueryFilter(
            FromUtc: fromUtc,
            ToUtc: toUtcExclusive,
            InterfaceIds: ids,
            IncludeDailyArchives: includeDailyArchives,
            IncludeZeroTraffic: includeZeroTraffic);

        var buckets = inner.ReadBucketsRange(filter, cancellationToken);
        foreach (var b in buckets)
        {
            onRow(
                b.InterfaceId,
                b.MinuteUtc,
                b.BytesReceived,
                b.BytesSent,
                b.IntervalSeconds,
                b.PeakBytesPerSecond ?? 0.0,
                b.LongestIntervalSeconds ?? b.IntervalSeconds,
                b.IsDailyArchive);
        }
        return buckets.Count;
    }

    /// <summary>Returns the earliest recorded timestamp using OctetLedger.Core v0.17.0 indexed bounds probe.</summary>
    public DateTimeOffset? ReadEarliestBucketUtc() =>
        inner.GetFirstAvailableDateUtc(includeDailyArchives: true);

    /// <summary>Returns detailed storage statistics via OctetLedger.Core v0.17.0.</summary>
    public TrafficStorageStatistics GetStorageStatistics() =>
        inner.GetStorageStatistics();

    /// <summary>Runs lightweight non-blocking maintenance (passive WAL checkpoint if WAL, PRAGMA optimize). No VACUUM.</summary>
    public MaintenanceResult RunMaintenance(bool checkpointWal = true, bool optimize = true) =>
        inner.RunMaintenance(checkpointWal, optimize);

    /// <summary>Compacts unused SQLite pages explicitly (caller must ensure collector/writers are stopped).</summary>
    public void Vacuum() => inner.Vacuum();

    /// <summary>Reads database status purely read-only (never triggers migration or schema writes).</summary>
    public static TrafficStoreSnapshot? ReadQuickStatus(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
            return null;
        var fullPath = Path.GetFullPath(databasePath);
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM adapter_state),
                (SELECT COUNT(*) FROM traffic_minute),
                COALESCE((SELECT last_success_utc FROM collection_state WHERE id = 1),
                         (SELECT MAX(last_seen_utc) FROM adapter_state));
            """;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        DateTimeOffset? lastCollection = reader.IsDBNull(2)
            ? null
            : DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var bytes = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
        return new TrafficStoreSnapshot(fullPath, bytes, reader.GetInt32(0), reader.GetInt64(1), lastCollection);
    }

    public CollectionHistoryInfo ReadCollectionHistory(DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeZoneInfo? timeZone = null)
    {
        _ = timeZone; // OctetLedger.Core public API uses local timezone; internal overload is internal.
        var h = inner.ReadCollectionHistory(fromUtc, toUtc);
        return new CollectionHistoryInfo(
            h.LastSuccessUtc,
            h.Gaps.Select(g => new CollectionGapInfo(g.StartUtc, g.EndUtc, g.Reason, g.InterfaceId, g.InterfaceName)).ToArray(),
            h.TrackingStartedUtc,
            h.RawHistoryFromUtc);
    }

    public RetentionSummary ApplyRetention(int rawDays, DateTimeOffset nowUtc)
    {
        var r = inner.ApplyRetention(Math.Clamp(rawDays, 1, 3660), nowUtc);
        return new RetentionSummary(r.RawMinutesArchived, r.DailyRowsWritten);
    }

    public IReadOnlyList<TrafficSummaryRow> ReadDailyReport(
        DateTimeOffset fromUtc,
        string? interfaceSelector = null,
        string? preferredInterfaceId = null,
        bool includeAllInterfaces = false)
    {
        var allBuckets = inner.ReadBuckets(fromUtc);
        var buckets = includeAllInterfaces
            ? allBuckets
            : TrafficReport.SelectInterface(allBuckets, interfaceSelector, preferredInterfaceId);
        return TrafficReport.Daily(buckets)
            .Select(row => new TrafficSummaryRow(
                row.Period,
                row.InterfaceId,
                row.InterfaceName,
                row.BytesReceived,
                row.BytesSent,
                row.AverageBytesPerSecond,
                row.PeakBytesPerSecond,
                row.LongestIntervalSeconds,
                row.InterfaceDescription,
                row.InterfaceType,
                row.Precision))
            .ToArray();
    }

    public TrafficStoreSnapshot GetStatus()
    {
        var status = inner.GetStatus();
        return new TrafficStoreSnapshot(
            status.DatabasePath,
            status.DatabaseBytes,
            status.TrackedInterfaces,
            status.StoredMinutes,
            status.LastCollectionUtc);
    }

    public IntegrityCheckInfo CheckIntegrity()
    {
        var result = inner.CheckIntegrity();
        return new IntegrityCheckInfo(result.IsHealthy, result.Messages);
    }

    public string Backup(string destinationPath) => inner.Backup(destinationPath);

    /// <summary>Clears global traffic history rows while keeping the Octelyo schema and identity intact.</summary>
    public static void ClearAllGlobalHistory(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (!File.Exists(databasePath)) return;
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(databasePath),
            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
            Cache = Microsoft.Data.Sqlite.SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        conn.Open();

        var existingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var probe = conn.CreateCommand())
        {
            probe.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%';";
            using var r = probe.ExecuteReader();
            while (r.Read()) existingTables.Add(r.GetString(0));
        }

        string[] knownDataTables =
        [
            "traffic_minute",
            "traffic_zero_span",
            "traffic_archive_day",
            "application_traffic_hour",
            "collection_sample",
            "collection_gap",
            "collection_archive_day",
            "collection_state",
            "adapter_state"
        ];

        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        foreach (var table in knownDataTables)
        {
            if (existingTables.Contains(table))
            {
                cmd.CommandText = $"DELETE FROM {table};";
                cmd.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    public void Dispose() => inner.Dispose();
}
