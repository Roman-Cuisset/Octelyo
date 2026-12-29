using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;
using OctetLedger.Core;

namespace Octelyo.Engine;

/// <summary>
/// Thin adapter over the shared <c>OctetLedger.Core</c> engine (pinned commit v0.13.0).
/// Avoids duplicating counter reading, physical/virtual filtering, rate math, and SQLite storage.
/// </summary>
public sealed class OctetLedgerEngineInfo
{
    public const string SourceRepository = "https://github.com/Roman-Cuisset/octet-ledger";
    public const string PinnedTag = "v0.13.0";
    public const string PinnedCommit = "0670772ed9b70cbbe076fef65366a7efd21f3bc3";
    public const int SchemaVersion = TrafficStore.CurrentSchemaVersion;

    public static string ProductVersion { get; } = ResolveProductVersion();

    private static string ResolveProductVersion()
    {
        var attr = typeof(OctetLedgerEngineInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(attr)) return "1.0.0-rc.2";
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

    private SqliteConnection OpenReadOnlyConnection()
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        conn.Open();
        return conn;
    }

    public IReadOnlyList<StoredAdapterMetadata> ReadAdapters()
    {
        using var conn = OpenReadOnlyConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT interface_id, name, description, type FROM adapter_state;";
        using var reader = cmd.ExecuteReader();
        var list = new List<StoredAdapterMetadata>();
        while (reader.Read())
        {
            list.Add(new StoredAdapterMetadata(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3)));
        }
        return list;
    }

    public IReadOnlyList<TrafficBucketInfo> ReadBuckets(DateTimeOffset fromUtc) =>
        ReadBucketsInRange(fromUtc, toUtcExclusive: null, interfaceIds: null);

    public IReadOnlyList<TrafficBucketInfo> ReadBucketsInRange(
        DateTimeOffset fromUtc,
        DateTimeOffset? toUtcExclusive = null,
        IReadOnlyCollection<string>? interfaceIds = null)
    {
        using var conn = OpenReadOnlyConnection();
        var adapters = ReadAdaptersFromConnection(conn);
        if (adapters.Count == 0) return [];

        var targetAdapters = ResolveTargetAdapters(adapters, interfaceIds);
        if (targetAdapters.Count == 0) return [];

        var fromStr = fromUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        var toStr = toUtcExclusive?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        var results = new List<TrafficBucketInfo>();
        using var minuteCmd = conn.CreateCommand();
        minuteCmd.CommandText = toStr is not null
            ? """
              SELECT minute_utc, bytes_received, bytes_sent, interval_seconds,
                     peak_bytes_per_second, longest_interval_seconds
              FROM traffic_minute
              WHERE interface_id = $id AND minute_utc >= $from AND minute_utc < $to;
              """
            : """
              SELECT minute_utc, bytes_received, bytes_sent, interval_seconds,
                     peak_bytes_per_second, longest_interval_seconds
              FROM traffic_minute
              WHERE interface_id = $id AND minute_utc >= $from;
              """;
        var mIdParam = minuteCmd.Parameters.Add("$id", SqliteType.Text);
        minuteCmd.Parameters.AddWithValue("$from", fromStr);
        if (toStr is not null) minuteCmd.Parameters.AddWithValue("$to", toStr);

        using var archiveCmd = conn.CreateCommand();
        archiveCmd.CommandText = toStr is not null
            ? """
              SELECT day_utc, bytes_received, bytes_sent, interval_seconds,
                     peak_bytes_per_second, longest_interval_seconds
              FROM traffic_archive_day
              WHERE interface_id = $id AND day_utc >= $from AND day_utc < $to;
              """
            : """
              SELECT day_utc, bytes_received, bytes_sent, interval_seconds,
                     peak_bytes_per_second, longest_interval_seconds
              FROM traffic_archive_day
              WHERE interface_id = $id AND day_utc >= $from;
              """;
        var aIdParam = archiveCmd.Parameters.Add("$id", SqliteType.Text);
        archiveCmd.Parameters.AddWithValue("$from", fromStr);
        if (toStr is not null) archiveCmd.Parameters.AddWithValue("$to", toStr);

        foreach (var adapter in targetAdapters)
        {
            mIdParam.Value = adapter.InterfaceId;
            using (var reader = minuteCmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    results.Add(new TrafficBucketInfo(
                        adapter.InterfaceId,
                        adapter.Name,
                        DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                        reader.GetInt64(1),
                        reader.GetInt64(2),
                        reader.GetDouble(3),
                        reader.GetDouble(4),
                        reader.GetDouble(5),
                        adapter.Description,
                        adapter.Type,
                        IsDailyArchive: false));
                }
            }

            aIdParam.Value = adapter.InterfaceId;
            using (var reader = archiveCmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    results.Add(new TrafficBucketInfo(
                        adapter.InterfaceId,
                        adapter.Name,
                        DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                        reader.GetInt64(1),
                        reader.GetInt64(2),
                        reader.GetDouble(3),
                        reader.GetDouble(4),
                        reader.GetDouble(5),
                        adapter.Description,
                        adapter.Type,
                        IsDailyArchive: true));
                }
            }
        }

        return results;
    }

    /// <summary>
    /// Streams traffic rows for the selected interfaces directly from the PRIMARY KEY index
    /// <c>(interface_id, minute_utc)</c> and <c>(interface_id, day_utc)</c> without allocating per-row records.
    /// </summary>
    public int StreamBucketsInRange(
        DateTimeOffset fromUtc,
        DateTimeOffset? toUtcExclusive,
        IReadOnlyCollection<string> interfaceIds,
        Action<string, DateTimeOffset, long, long, double, double, bool> onRow)
    {
        ArgumentNullException.ThrowIfNull(interfaceIds);
        ArgumentNullException.ThrowIfNull(onRow);
        if (interfaceIds.Count == 0) return 0;

        using var conn = OpenReadOnlyConnection();
        var fromStr = fromUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        var toStr = toUtcExclusive?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        var count = 0;
        using var minuteCmd = conn.CreateCommand();
        minuteCmd.CommandText = toStr is not null
            ? """
              SELECT minute_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second
              FROM traffic_minute
              WHERE interface_id = $id AND minute_utc >= $from AND minute_utc < $to;
              """
            : """
              SELECT minute_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second
              FROM traffic_minute
              WHERE interface_id = $id AND minute_utc >= $from;
              """;
        var mIdParam = minuteCmd.Parameters.Add("$id", SqliteType.Text);
        minuteCmd.Parameters.AddWithValue("$from", fromStr);
        if (toStr is not null) minuteCmd.Parameters.AddWithValue("$to", toStr);

        using var archiveCmd = conn.CreateCommand();
        archiveCmd.CommandText = toStr is not null
            ? """
              SELECT day_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second
              FROM traffic_archive_day
              WHERE interface_id = $id AND day_utc >= $from AND day_utc < $to;
              """
            : """
              SELECT day_utc, bytes_received, bytes_sent, interval_seconds, peak_bytes_per_second
              FROM traffic_archive_day
              WHERE interface_id = $id AND day_utc >= $from;
              """;
        var aIdParam = archiveCmd.Parameters.Add("$id", SqliteType.Text);
        archiveCmd.Parameters.AddWithValue("$from", fromStr);
        if (toStr is not null) archiveCmd.Parameters.AddWithValue("$to", toStr);

        foreach (var id in interfaceIds)
        {
            mIdParam.Value = id;
            using (var reader = minuteCmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    var ts = DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                    onRow(id, ts, reader.GetInt64(1), reader.GetInt64(2), reader.GetDouble(3), reader.GetDouble(4), false);
                    count++;
                }
            }

            aIdParam.Value = id;
            using (var reader = archiveCmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    var ts = DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                    onRow(id, ts, reader.GetInt64(1), reader.GetInt64(2), reader.GetDouble(3), reader.GetDouble(4), true);
                    count++;
                }
            }
        }

        return count;
    }

    public DateTimeOffset? ReadEarliestBucketUtc()
    {
        using var conn = OpenReadOnlyConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT MIN(ts) FROM (
                SELECT MIN(minute_utc) AS ts FROM traffic_minute
                UNION ALL
                SELECT MIN(day_utc) AS ts FROM traffic_archive_day
            ) WHERE ts IS NOT NULL;
            """;
        var scalar = cmd.ExecuteScalar();
        if (scalar is string s && !string.IsNullOrWhiteSpace(s))
        {
            return DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        }
        return null;
    }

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

    private static List<StoredAdapterMetadata> ReadAdaptersFromConnection(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT interface_id, name, description, type FROM adapter_state;";
        using var reader = cmd.ExecuteReader();
        var list = new List<StoredAdapterMetadata>();
        while (reader.Read())
        {
            list.Add(new StoredAdapterMetadata(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3)));
        }
        return list;
    }

    private static List<StoredAdapterMetadata> ResolveTargetAdapters(
        List<StoredAdapterMetadata> adapters,
        IReadOnlyCollection<string>? interfaceIds)
    {
        if (interfaceIds is null) return adapters;
        if (interfaceIds.Count == 0) return [];
        var set = new HashSet<string>(interfaceIds, StringComparer.OrdinalIgnoreCase);
        return adapters.Where(a => set.Contains(a.InterfaceId)).ToList();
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
