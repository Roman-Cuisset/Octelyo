using System.Globalization;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

/// <summary>
/// Dedicated SQLite store (<c>octelyo-apps.db</c>) for per-application traffic history.
/// Kept intentionally separate from <c>octelyo.db</c> because <c>OctetLedger.Core</c> v0.12.0
/// strictly rejects unknown tables inside <c>octelyo.db</c>.
/// Supports transactional migrations with automatic pre-migration backup, memory-batched upserts,
/// retention rollup (minute -> daily), hidden-app display flags without altering historical totals,
/// and permanent retention of uninstalled app identities.
/// </summary>
public sealed class AppTrafficHistoryStore : IDisposable
{
    public const int CurrentSchemaVersion = 1;
    public const int ApplicationId = 0x4F435441; // "OCTA"
    public const int DefaultRawMinuteRetentionDays = 30;
    public const int DefaultDailyRetentionDays = 730;
    public const int DefaultIntervalRetentionDays = 90;

    private readonly SqliteConnection connection;

    public AppTrafficHistoryStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);

        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // If an existing database requires migration, create a collision-free safety backup first.
        BackupIfMigrationNeeded(DatabasePath);

        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());

        try
        {
            connection.Open();
            InitializeAndMigrate();
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public string DatabasePath { get; }

    public void SaveBatch(AppFlushBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Buckets.Count == 0 && batch.Intervals.Count == 0) return;

        using var tx = connection.BeginTransaction(deferred: false);

        if (batch.Buckets.Count > 0)
        {
            using var upsertApp = connection.CreateCommand();
            upsertApp.Transaction = tx;
            upsertApp.CommandText = """
                INSERT INTO app_identity(
                    app_key, display_name, executable_name, executable_path, publisher, category,
                    package_family_name, is_system, is_vpn, is_unidentified, is_hidden,
                    first_seen_utc, last_seen_utc)
                VALUES ($key, $name, $exe, $path, $pub, $cat, $pkg, $sys, $vpn, $unid, 0, $seen, $seen)
                ON CONFLICT(app_key) DO UPDATE SET
                    display_name = excluded.display_name,
                    executable_name = excluded.executable_name,
                    executable_path = COALESCE(excluded.executable_path, app_identity.executable_path),
                    publisher = COALESCE(excluded.publisher, app_identity.publisher),
                    category = excluded.category,
                    package_family_name = COALESCE(excluded.package_family_name, app_identity.package_family_name),
                    is_system = MAX(app_identity.is_system, excluded.is_system),
                    is_vpn = MAX(app_identity.is_vpn, excluded.is_vpn),
                    is_unidentified = excluded.is_unidentified,
                    last_seen_utc = CASE WHEN excluded.last_seen_utc > app_identity.last_seen_utc THEN excluded.last_seen_utc ELSE app_identity.last_seen_utc END;
                """;
            var pKey = upsertApp.Parameters.Add("$key", SqliteType.Text);
            var pName = upsertApp.Parameters.Add("$name", SqliteType.Text);
            var pExe = upsertApp.Parameters.Add("$exe", SqliteType.Text);
            var pPath = upsertApp.Parameters.Add("$path", SqliteType.Text);
            var pPub = upsertApp.Parameters.Add("$pub", SqliteType.Text);
            var pCat = upsertApp.Parameters.Add("$cat", SqliteType.Text);
            var pPkg = upsertApp.Parameters.Add("$pkg", SqliteType.Text);
            var pSys = upsertApp.Parameters.Add("$sys", SqliteType.Integer);
            var pVpn = upsertApp.Parameters.Add("$vpn", SqliteType.Integer);
            var pUnid = upsertApp.Parameters.Add("$unid", SqliteType.Integer);
            var pSeen = upsertApp.Parameters.Add("$seen", SqliteType.Text);

            using var upsertBucket = connection.CreateCommand();
            upsertBucket.Transaction = tx;
            upsertBucket.CommandText = """
                INSERT INTO app_traffic_minute(
                    app_key, minute_utc, bytes_received, bytes_sent,
                    tcp_received, tcp_sent, udp_received, udp_sent, is_partial)
                VALUES ($key, $min, $rx, $tx, $tcpRx, $tcpTx, $udpRx, $udpTx, $partial)
                ON CONFLICT(app_key, minute_utc) DO UPDATE SET
                    bytes_received = bytes_received + excluded.bytes_received,
                    bytes_sent = bytes_sent + excluded.bytes_sent,
                    tcp_received = tcp_received + excluded.tcp_received,
                    tcp_sent = tcp_sent + excluded.tcp_sent,
                    udp_received = udp_received + excluded.udp_received,
                    udp_sent = udp_sent + excluded.udp_sent,
                    is_partial = MAX(is_partial, excluded.is_partial);
                """;
            var bKey = upsertBucket.Parameters.Add("$key", SqliteType.Text);
            var bMin = upsertBucket.Parameters.Add("$min", SqliteType.Text);
            var bRx = upsertBucket.Parameters.Add("$rx", SqliteType.Integer);
            var bTx = upsertBucket.Parameters.Add("$tx", SqliteType.Integer);
            var bTcpRx = upsertBucket.Parameters.Add("$tcpRx", SqliteType.Integer);
            var bTcpTx = upsertBucket.Parameters.Add("$tcpTx", SqliteType.Integer);
            var bUdpRx = upsertBucket.Parameters.Add("$udpRx", SqliteType.Integer);
            var bUdpTx = upsertBucket.Parameters.Add("$udpTx", SqliteType.Integer);
            var bPartial = upsertBucket.Parameters.Add("$partial", SqliteType.Integer);

            foreach (var bucket in batch.Buckets)
            {
                var id = bucket.Identity;
                var minText = FormatUtc(bucket.MinuteUtc);

                pKey.Value = id.AppKey;
                pName.Value = id.DisplayName;
                pExe.Value = id.ExecutableName;
                pPath.Value = (object?)id.ExecutablePath ?? DBNull.Value;
                pPub.Value = (object?)id.Publisher ?? DBNull.Value;
                pCat.Value = id.Category;
                pPkg.Value = (object?)id.PackageFamilyName ?? DBNull.Value;
                pSys.Value = id.IsSystemProcess ? 1 : 0;
                pVpn.Value = id.IsVpnProcess ? 1 : 0;
                pUnid.Value = id.IsUnidentified ? 1 : 0;
                pSeen.Value = minText;
                upsertApp.ExecuteNonQuery();

                bKey.Value = id.AppKey;
                bMin.Value = minText;
                bRx.Value = bucket.BytesReceived;
                bTx.Value = bucket.BytesSent;
                bTcpRx.Value = bucket.TcpBytesReceived;
                bTcpTx.Value = bucket.TcpBytesSent;
                bUdpRx.Value = bucket.UdpBytesReceived;
                bUdpTx.Value = bucket.UdpBytesSent;
                bPartial.Value = bucket.IsPartial ? 1 : 0;
                upsertBucket.ExecuteNonQuery();
            }
        }

        if (batch.Intervals.Count > 0)
        {
            using var upsertIv = connection.CreateCommand();
            upsertIv.Transaction = tx;
            upsertIv.CommandText = """
                INSERT INTO app_monitoring_interval(
                    minute_utc, state, events_lost, buffers_lost,
                    vpn_bytes_received, vpn_bytes_sent,
                    unidentified_bytes_received, unidentified_bytes_sent, note_code)
                VALUES ($min, $state, $lost, $bufLost, $vpnRx, $vpnTx, $unidRx, $unidTx, $note)
                ON CONFLICT(minute_utc) DO UPDATE SET
                    state = CASE WHEN excluded.state = 'Partial' OR app_monitoring_interval.state = 'Partial' THEN 'Partial' ELSE excluded.state END,
                    events_lost = events_lost + excluded.events_lost,
                    buffers_lost = buffers_lost + excluded.buffers_lost,
                    vpn_bytes_received = vpn_bytes_received + excluded.vpn_bytes_received,
                    vpn_bytes_sent = vpn_bytes_sent + excluded.vpn_bytes_sent,
                    unidentified_bytes_received = unidentified_bytes_received + excluded.unidentified_bytes_received,
                    unidentified_bytes_sent = unidentified_bytes_sent + excluded.unidentified_bytes_sent,
                    note_code = COALESCE(excluded.note_code, app_monitoring_interval.note_code);
                """;
            var iMin = upsertIv.Parameters.Add("$min", SqliteType.Text);
            var iState = upsertIv.Parameters.Add("$state", SqliteType.Text);
            var iLost = upsertIv.Parameters.Add("$lost", SqliteType.Integer);
            var iBuf = upsertIv.Parameters.Add("$bufLost", SqliteType.Integer);
            var iVpnRx = upsertIv.Parameters.Add("$vpnRx", SqliteType.Integer);
            var iVpnTx = upsertIv.Parameters.Add("$vpnTx", SqliteType.Integer);
            var iUnidRx = upsertIv.Parameters.Add("$unidRx", SqliteType.Integer);
            var iUnidTx = upsertIv.Parameters.Add("$unidTx", SqliteType.Integer);
            var iNote = upsertIv.Parameters.Add("$note", SqliteType.Text);

            foreach (var iv in batch.Intervals)
            {
                iMin.Value = FormatUtc(iv.MinuteUtc);
                iState.Value = iv.State.ToString();
                iLost.Value = iv.EventsLost;
                iBuf.Value = iv.BuffersLost;
                iVpnRx.Value = iv.VpnBytesReceived;
                iVpnTx.Value = iv.VpnBytesSent;
                iUnidRx.Value = iv.UnidentifiedBytesReceived;
                iUnidTx.Value = iv.UnidentifiedBytesSent;
                iNote.Value = (object?)iv.NoteCode ?? DBNull.Value;
                upsertIv.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    public void SetApplicationHidden(string appKey, bool hidden)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appKey);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE app_identity SET is_hidden = $hidden WHERE app_key = $key;";
        cmd.Parameters.AddWithValue("$hidden", hidden ? 1 : 0);
        cmd.Parameters.AddWithValue("$key", appKey);
        cmd.ExecuteNonQuery();
    }

    public AppRetentionSummary ApplyRetention(
        DateTimeOffset nowUtc,
        int rawMinuteDays = DefaultRawMinuteRetentionDays,
        int dailyDays = DefaultDailyRetentionDays,
        int intervalDays = DefaultIntervalRetentionDays,
        TimeZoneInfo? timeZone = null)
    {
        var tz = timeZone ?? TimeZoneInfo.Local;
        var rawCutoffLocal = TimeZoneInfo.ConvertTime(nowUtc, tz).Date.AddDays(-Math.Clamp(rawMinuteDays, 1, 365));
        var rawCutoffUtc = FormatUtc(StartOfLocalDayUtc(rawCutoffLocal, tz));
        var dailyCutoffLocal = TimeZoneInfo.ConvertTime(nowUtc, tz).Date.AddDays(-Math.Clamp(dailyDays, 30, 3650));
        var dailyCutoffUtc = FormatUtc(StartOfLocalDayUtc(dailyCutoffLocal, tz));
        var intervalCutoffUtc = FormatUtc(nowUtc.AddDays(-Math.Clamp(intervalDays, 7, 730)));

        using var tx = connection.BeginTransaction(deferred: false);

        connection.CreateFunction("app_retention_day", (string ts) =>
        {
            var utc = DateTimeOffset.Parse(ts, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            var localDay = TimeZoneInfo.ConvertTime(utc, tz).Date;
            return FormatUtc(StartOfLocalDayUtc(localDay, tz));
        }, isDeterministic: true);

        int dailyWritten;
        using (var archive = connection.CreateCommand())
        {
            archive.Transaction = tx;
            archive.CommandText = """
                INSERT INTO app_traffic_day(
                    app_key, day_utc, bytes_received, bytes_sent,
                    tcp_received, tcp_sent, udp_received, udp_sent, is_partial)
                SELECT app_key, app_retention_day(minute_utc),
                       SUM(bytes_received), SUM(bytes_sent),
                       SUM(tcp_received), SUM(tcp_sent),
                       SUM(udp_received), SUM(udp_sent),
                       MAX(is_partial)
                FROM app_traffic_minute
                WHERE minute_utc < $cutoff
                GROUP BY app_key, app_retention_day(minute_utc)
                ON CONFLICT(app_key, day_utc) DO UPDATE SET
                    bytes_received = bytes_received + excluded.bytes_received,
                    bytes_sent = bytes_sent + excluded.bytes_sent,
                    tcp_received = tcp_received + excluded.tcp_received,
                    tcp_sent = tcp_sent + excluded.tcp_sent,
                    udp_received = udp_received + excluded.udp_received,
                    udp_sent = udp_sent + excluded.udp_sent,
                    is_partial = MAX(is_partial, excluded.is_partial);
                """;
            archive.Parameters.AddWithValue("$cutoff", rawCutoffUtc);
            dailyWritten = archive.ExecuteNonQuery();
        }

        int rawDeleted;
        using (var delRaw = connection.CreateCommand())
        {
            delRaw.Transaction = tx;
            delRaw.CommandText = "DELETE FROM app_traffic_minute WHERE minute_utc < $cutoff;";
            delRaw.Parameters.AddWithValue("$cutoff", rawCutoffUtc);
            rawDeleted = delRaw.ExecuteNonQuery();
        }

        int dailyPurged;
        using (var delDaily = connection.CreateCommand())
        {
            delDaily.Transaction = tx;
            delDaily.CommandText = "DELETE FROM app_traffic_day WHERE day_utc < $cutoff;";
            delDaily.Parameters.AddWithValue("$cutoff", dailyCutoffUtc);
            dailyPurged = delDaily.ExecuteNonQuery();
        }

        int ivPurged;
        using (var delIv = connection.CreateCommand())
        {
            delIv.Transaction = tx;
            delIv.CommandText = "DELETE FROM app_monitoring_interval WHERE minute_utc < $cutoff;";
            delIv.Parameters.AddWithValue("$cutoff", intervalCutoffUtc);
            ivPurged = delIv.ExecuteNonQuery();
        }

        tx.Commit();
        return new AppRetentionSummary(rawDeleted, dailyWritten, dailyPurged, ivPurged);
    }

    public AppTrafficQueryResult Query(
        StatsPeriod period,
        DateTimeOffset nowUtc,
        AppMonitoringState currentMonitoringState,
        long? globalPhysicalTotalBytes = null,
        IReadOnlyDictionary<string, AppLiveRateSnapshot>? liveRates = null,
        TimeZoneInfo? timeZone = null)
    {
        var tz = timeZone ?? TimeZoneInfo.Local;
        var (startLocal, endLocal) = ResolvePeriodBounds(period, nowUtc, tz);
        var startUtc = FormatUtc(startLocal.ToUniversalTime());
        var endUtc = FormatUtc(endLocal.ToUniversalTime());

        var rows = new List<(AppIdentityInfo Identity, DateTimeOffset Utc, long Rx, long Tx, long TcpRx, long TcpTx, long UdpRx, long UdpTx, bool IsPartial)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT a.app_key, a.display_name, a.executable_name, a.executable_path, a.publisher,
                       a.category, a.package_family_name, a.is_system, a.is_vpn, a.is_unidentified, a.is_hidden,
                       t.ts_utc, t.bytes_received, t.bytes_sent,
                       t.tcp_received, t.tcp_sent, t.udp_received, t.udp_sent, t.is_partial
                FROM (
                    SELECT app_key, minute_utc AS ts_utc, bytes_received, bytes_sent,
                           tcp_received, tcp_sent, udp_received, udp_sent, is_partial
                    FROM app_traffic_minute
                    WHERE minute_utc >= $start AND minute_utc < $end
                    UNION ALL
                    SELECT app_key, day_utc AS ts_utc, bytes_received, bytes_sent,
                           tcp_received, tcp_sent, udp_received, udp_sent, is_partial
                    FROM app_traffic_day
                    WHERE day_utc >= $start AND day_utc < $end
                ) t
                JOIN app_identity a ON a.app_key = t.app_key;
                """;
            cmd.Parameters.AddWithValue("$start", startUtc);
            cmd.Parameters.AddWithValue("$end", endUtc);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var identity = new AppIdentityInfo(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.GetInt64(7) != 0,
                    reader.GetInt64(8) != 0,
                    reader.GetInt64(9) != 0,
                    reader.GetInt64(10) != 0);
                var ts = DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                rows.Add((identity, ts, reader.GetInt64(12), reader.GetInt64(13),
                    reader.GetInt64(14), reader.GetInt64(15), reader.GetInt64(16), reader.GetInt64(17),
                    reader.GetInt64(18) != 0));
            }
        }

        var intervals = new List<AppMonitoringIntervalInfo>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT minute_utc, state, events_lost, buffers_lost,
                       vpn_bytes_received, vpn_bytes_sent,
                       unidentified_bytes_received, unidentified_bytes_sent, note_code
                FROM app_monitoring_interval
                WHERE minute_utc >= $start AND minute_utc < $end
                ORDER BY minute_utc ASC;
                """;
            cmd.Parameters.AddWithValue("$start", startUtc);
            cmd.Parameters.AddWithValue("$end", endUtc);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var ts = DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                var st = Enum.TryParse<AppMonitoringState>(reader.GetString(1), ignoreCase: true, out var parsed)
                    ? parsed
                    : AppMonitoringState.Partial;
                intervals.Add(new AppMonitoringIntervalInfo(
                    ts, st, reader.GetInt64(2), reader.GetInt64(3),
                    reader.GetInt64(4), reader.GetInt64(5),
                    reader.GetInt64(6), reader.GetInt64(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8)));
            }
        }

        // Separate attributed application traffic (non-VPN, non-unidentified), VPN process traffic,
        // and unidentified traffic so encapsulated VPN traffic is NEVER double-counted with apps.
        long attrRx = 0, attrTx = 0, vpnRx = 0, vpnTx = 0, unidRx = 0, unidTx = 0;
        var byApp = new Dictionary<string, AppAccumulator>(StringComparer.Ordinal);
        var byTrendSlot = new SortedDictionary<DateTimeOffset, (double Dl, double Ul, bool Partial)>();
        var useHourly = (endLocal - startLocal).TotalDays <= 2.1;

        foreach (var r in rows)
        {
            if (r.Identity.IsVpnProcess)
            {
                vpnRx += r.Rx;
                vpnTx += r.Tx;
            }
            else if (r.Identity.IsUnidentified)
            {
                unidRx += r.Rx;
                unidTx += r.Tx;
            }
            else
            {
                attrRx += r.Rx;
                attrTx += r.Tx;
            }

            if (!byApp.TryGetValue(r.Identity.AppKey, out var acc))
            {
                acc = new AppAccumulator(r.Identity);
                byApp[r.Identity.AppKey] = acc;
            }

            acc.Rx += r.Rx;
            acc.Tx += r.Tx;
            acc.TcpRx += r.TcpRx;
            acc.TcpTx += r.TcpTx;
            acc.UdpRx += r.UdpRx;
            acc.UdpTx += r.UdpTx;
            acc.IsPartial |= r.IsPartial;

            var local = TimeZoneInfo.ConvertTime(r.Utc, tz);
            var slot = useHourly
                ? new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset)
                : new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, local.Offset);

            var appTotal = r.Rx + r.Tx;
            acc.SparkBuckets[slot] = acc.SparkBuckets.GetValueOrDefault(slot) + appTotal;

            // Trend chart excludes VPN tunnel wrapper traffic to avoid double counting.
            if (!r.Identity.IsVpnProcess)
            {
                var prev = byTrendSlot.GetValueOrDefault(slot);
                byTrendSlot[slot] = (prev.Dl + r.Rx, prev.Ul + r.Tx, prev.Partial || r.IsPartial);
            }
        }

        var attributedTotal = attrRx + attrTx;
        var items = byApp.Values
            .Select(acc =>
            {
                var total = acc.Rx + acc.Tx;
                // Denominator for ShareOfAttributedPercent is strictly attributed non-VPN application traffic.
                var share = (!acc.Identity.IsVpnProcess && !acc.Identity.IsUnidentified && attributedTotal > 0)
                    ? (total / (double)attributedTotal) * 100.0
                    : 0.0;

                double dlRate = 0, ulRate = 0;
                bool ratesAvail = false;
                if (liveRates is not null && liveRates.TryGetValue(acc.Identity.AppKey, out var live))
                {
                    dlRate = live.DownloadBytesPerSecond;
                    ulRate = live.UploadBytesPerSecond;
                    ratesAvail = live.IsAvailable;
                }

                var spark = BuildSparkline(acc.SparkBuckets, startLocal, endLocal, useHourly, maxPoints: 12);
                return new AppTrafficSummaryItem(
                    acc.Identity.AppKey,
                    acc.Identity.DisplayName,
                    acc.Identity.ExecutableName,
                    acc.Identity.ExecutablePath,
                    acc.Identity.Publisher,
                    acc.Identity.Category,
                    acc.Rx,
                    acc.Tx,
                    acc.TcpRx,
                    acc.TcpTx,
                    acc.UdpRx,
                    acc.UdpTx,
                    share,
                    dlRate,
                    ulRate,
                    ratesAvail,
                    acc.Identity.IsSystemProcess,
                    acc.Identity.IsVpnProcess,
                    acc.Identity.IsUnidentified,
                    acc.Identity.IsHidden,
                    acc.IsPartial,
                    IsSyntheticDemo: false,
                    spark);
            })
            .OrderByDescending(i => i.TotalBytes)
            .ToArray();

        var trendPoints = byTrendSlot
            .Select(kvp => new TrafficChartPoint(
                kvp.Key,
                useHourly ? kvp.Key.ToString("HH:mm", CultureInfo.InvariantCulture) : kvp.Key.ToString("dd/MM", CultureInfo.InvariantCulture),
                kvp.Value.Dl,
                kvp.Value.Ul,
                IsSyntheticDemo: false,
                IsGap: false,
                Precision: kvp.Value.Partial ? "partial" : (useHourly ? "raw_intervals" : "daily_archives")))
            .ToArray();

        var partialCount = intervals.Count(iv => iv.State == AppMonitoringState.Partial || iv.EventsLost > 0 || iv.BuffersLost > 0);
        var hasPartial = partialCount > 0 || unidRx + unidTx > 0 || items.Any(i => i.IsPartial);
        var hasVpn = vpnRx + vpnTx > 0;

        var effectiveState = currentMonitoringState switch
        {
            AppMonitoringState.Active when rows.Count == 0 => AppMonitoringState.ActiveNoData,
            AppMonitoringState.Active or AppMonitoringState.ActiveNoData when hasPartial => AppMonitoringState.Partial,
            AppMonitoringState.ActiveNoData when rows.Count > 0 => AppMonitoringState.Active,
            _ => currentMonitoringState
        };

        return new AppTrafficQueryResult(
            period,
            startLocal,
            endLocal,
            effectiveState,
            IsSyntheticDemo: false,
            HasAnyData: rows.Count > 0,
            HasPartialData: hasPartial,
            HasVpnProcessTraffic: hasVpn,
            GlobalPhysicalTotalBytes: globalPhysicalTotalBytes,
            AttributedDownloadBytes: attrRx,
            AttributedUploadBytes: attrTx,
            VpnProcessDownloadBytes: vpnRx,
            VpnProcessUploadBytes: vpnTx,
            UnidentifiedDownloadBytes: unidRx,
            UnidentifiedUploadBytes: unidTx,
            ActiveIntervalCount: intervals.Count,
            PartialIntervalCount: partialCount,
            Items: items,
            TrendPoints: trendPoints,
            Intervals: intervals);
    }

    public IReadOnlyList<TrafficChartPoint> QueryAppHistory(
        string appKey,
        StatsPeriod period,
        DateTimeOffset nowUtc,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appKey);
        var tz = timeZone ?? TimeZoneInfo.Local;
        var (startLocal, endLocal) = ResolvePeriodBounds(period, nowUtc, tz);
        var startUtc = FormatUtc(startLocal.ToUniversalTime());
        var endUtc = FormatUtc(endLocal.ToUniversalTime());
        var useHourly = (endLocal - startLocal).TotalDays <= 2.1;

        var slots = new SortedDictionary<DateTimeOffset, (double Dl, double Ul, bool Partial)>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT ts_utc, bytes_received, bytes_sent, is_partial
            FROM (
                SELECT minute_utc AS ts_utc, bytes_received, bytes_sent, is_partial
                FROM app_traffic_minute
                WHERE app_key = $key AND minute_utc >= $start AND minute_utc < $end
                UNION ALL
                SELECT day_utc AS ts_utc, bytes_received, bytes_sent, is_partial
                FROM app_traffic_day
                WHERE app_key = $key AND day_utc >= $start AND day_utc < $end
            );
            """;
        cmd.Parameters.AddWithValue("$key", appKey);
        cmd.Parameters.AddWithValue("$start", startUtc);
        cmd.Parameters.AddWithValue("$end", endUtc);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var utc = DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            var local = TimeZoneInfo.ConvertTime(utc, tz);
            var slot = useHourly
                ? new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset)
                : new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, local.Offset);
            var prev = slots.GetValueOrDefault(slot);
            slots[slot] = (prev.Dl + reader.GetInt64(1), prev.Ul + reader.GetInt64(2), prev.Partial || reader.GetInt64(3) != 0);
        }

        return slots.Select(kvp => new TrafficChartPoint(
            kvp.Key,
            useHourly ? kvp.Key.ToString("HH:mm", CultureInfo.InvariantCulture) : kvp.Key.ToString("dd/MM", CultureInfo.InvariantCulture),
            kvp.Value.Dl,
            kvp.Value.Ul,
            IsSyntheticDemo: false,
            IsGap: false,
            Precision: kvp.Value.Partial ? "partial" : (useHourly ? "raw_intervals" : "daily_archives"))).ToArray();
    }

    public AppStorageStats GetStorageStats()
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM app_identity),
                (SELECT COUNT(*) FROM app_traffic_minute),
                (SELECT COUNT(*) FROM app_traffic_day),
                (SELECT COUNT(*) FROM app_monitoring_interval),
                (SELECT MIN(ts) FROM (SELECT MIN(minute_utc) AS ts FROM app_traffic_minute UNION ALL SELECT MIN(day_utc) FROM app_traffic_day)),
                (SELECT MAX(ts) FROM (SELECT MAX(minute_utc) AS ts FROM app_traffic_minute UNION ALL SELECT MAX(day_utc) FROM app_traffic_day));
            """;
        using var reader = cmd.ExecuteReader();
        reader.Read();
        DateTimeOffset? earliest = reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        DateTimeOffset? latest = reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var bytes = File.Exists(DatabasePath) ? new FileInfo(DatabasePath).Length : 0L;
        return new AppStorageStats(
            DatabasePath, bytes,
            reader.GetInt32(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
            earliest, latest);
    }

    public IntegrityCheckInfo CheckIntegrity()
    {
        var messages = new List<string>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) messages.Add(reader.GetString(0));
        return new IntegrityCheckInfo(
            messages.Count == 1 && string.Equals(messages[0], "ok", StringComparison.OrdinalIgnoreCase),
            messages);
    }

    public string Backup(string destinationPath)
    {
        var full = Path.GetFullPath(destinationPath);
        if (string.Equals(full, DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Backup destination must differ from the active apps database.", nameof(destinationPath));
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var dest = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = full,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        dest.Open();
        connection.BackupDatabase(dest);
        return full;
    }

    private void InitializeAndMigrate()
    {
        using (var pragmas = connection.CreateCommand())
        {
            pragmas.CommandText = """
                PRAGMA journal_mode = DELETE;
                PRAGMA synchronous = NORMAL;
                PRAGMA busy_timeout = 5000;
                PRAGMA foreign_keys = ON;
                """;
            pragmas.ExecuteNonQuery();
        }

        using var tx = connection.BeginTransaction(deferred: false);
        var appId = ReadPragma(tx, "application_id");
        var version = ReadPragma(tx, "user_version");
        if (appId != 0 && appId != ApplicationId)
            throw new InvalidDataException("The applications database belongs to another application.");
        if (version > CurrentSchemaVersion)
            throw new InvalidDataException($"Applications database schema v{version} is newer than supported v{CurrentSchemaVersion}.");

        if (version < 1)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                CREATE TABLE IF NOT EXISTS app_identity (
                    app_key TEXT PRIMARY KEY,
                    display_name TEXT NOT NULL,
                    executable_name TEXT NOT NULL,
                    executable_path TEXT,
                    publisher TEXT,
                    category TEXT NOT NULL,
                    package_family_name TEXT,
                    is_system INTEGER NOT NULL DEFAULT 0,
                    is_vpn INTEGER NOT NULL DEFAULT 0,
                    is_unidentified INTEGER NOT NULL DEFAULT 0,
                    is_hidden INTEGER NOT NULL DEFAULT 0,
                    first_seen_utc TEXT NOT NULL,
                    last_seen_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS app_traffic_minute (
                    app_key TEXT NOT NULL,
                    minute_utc TEXT NOT NULL,
                    bytes_received INTEGER NOT NULL,
                    bytes_sent INTEGER NOT NULL,
                    tcp_received INTEGER NOT NULL DEFAULT 0,
                    tcp_sent INTEGER NOT NULL DEFAULT 0,
                    udp_received INTEGER NOT NULL DEFAULT 0,
                    udp_sent INTEGER NOT NULL DEFAULT 0,
                    is_partial INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (app_key, minute_utc),
                    FOREIGN KEY (app_key) REFERENCES app_identity(app_key)
                );

                CREATE INDEX IF NOT EXISTS ix_app_traffic_minute_time
                    ON app_traffic_minute(minute_utc);

                CREATE TABLE IF NOT EXISTS app_traffic_day (
                    app_key TEXT NOT NULL,
                    day_utc TEXT NOT NULL,
                    bytes_received INTEGER NOT NULL,
                    bytes_sent INTEGER NOT NULL,
                    tcp_received INTEGER NOT NULL DEFAULT 0,
                    tcp_sent INTEGER NOT NULL DEFAULT 0,
                    udp_received INTEGER NOT NULL DEFAULT 0,
                    udp_sent INTEGER NOT NULL DEFAULT 0,
                    is_partial INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (app_key, day_utc),
                    FOREIGN KEY (app_key) REFERENCES app_identity(app_key)
                );

                CREATE INDEX IF NOT EXISTS ix_app_traffic_day_time
                    ON app_traffic_day(day_utc);

                CREATE TABLE IF NOT EXISTS app_monitoring_interval (
                    minute_utc TEXT PRIMARY KEY,
                    state TEXT NOT NULL,
                    events_lost INTEGER NOT NULL DEFAULT 0,
                    buffers_lost INTEGER NOT NULL DEFAULT 0,
                    vpn_bytes_received INTEGER NOT NULL DEFAULT 0,
                    vpn_bytes_sent INTEGER NOT NULL DEFAULT 0,
                    unidentified_bytes_received INTEGER NOT NULL DEFAULT 0,
                    unidentified_bytes_sent INTEGER NOT NULL DEFAULT 0,
                    note_code TEXT
                );

                PRAGMA application_id = {ApplicationId};
                PRAGMA user_version = {CurrentSchemaVersion};
                """;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private int ReadPragma(SqliteTransaction tx, string name)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA {name};";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void BackupIfMigrationNeeded(string dbPath)
    {
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0) return;
        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            var version = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (version > 0 && version < CurrentSchemaVersion)
            {
                var dir = Path.GetDirectoryName(dbPath) ?? ".";
                var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                var suffix = Guid.NewGuid().ToString("N")[..8];
                var backupPath = Path.Combine(dir, $"octelyo-apps.before-migrate-v{version}-{stamp}-{suffix}.db");
                using var dest = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = backupPath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false
                }.ToString());
                dest.Open();
                conn.BackupDatabase(dest);
            }
        }
        catch
        {
            // InitializeAndMigrate will report any real database error safely.
        }
    }

    private static (DateTimeOffset StartLocal, DateTimeOffset EndLocal) ResolvePeriodBounds(
        StatsPeriod period,
        DateTimeOffset nowUtc,
        TimeZoneInfo tz)
    {
        var nowLocal = TimeZoneInfo.ConvertTime(nowUtc, tz);
        var today = nowLocal.Date;
        DateTimeOffset DayStart(DateTime d) => StartOfLocalDayUtc(d, tz).ToOffset(tz.GetUtcOffset(d));

        return period switch
        {
            StatsPeriod.Today => (DayStart(today), DayStart(today.AddDays(1))),
            StatsPeriod.Yesterday => (DayStart(today.AddDays(-1)), DayStart(today)),
            StatsPeriod.Last7Days => (DayStart(today.AddDays(-6)), DayStart(today.AddDays(1))),
            StatsPeriod.Last30Days => (DayStart(today.AddDays(-29)), DayStart(today.AddDays(1))),
            StatsPeriod.CurrentMonth => (DayStart(new DateTime(today.Year, today.Month, 1)), DayStart(new DateTime(today.Year, today.Month, 1).AddMonths(1))),
            StatsPeriod.PreviousMonth => (DayStart(new DateTime(today.Year, today.Month, 1).AddMonths(-1)), DayStart(new DateTime(today.Year, today.Month, 1))),
            StatsPeriod.CurrentYear => (DayStart(new DateTime(today.Year, 1, 1)), DayStart(new DateTime(today.Year + 1, 1, 1))),
            StatsPeriod.PreviousYear => (DayStart(new DateTime(today.Year - 1, 1, 1)), DayStart(new DateTime(today.Year, 1, 1))),
            _ => (new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), DayStart(today.AddDays(1)))
        };
    }

    private static DateTimeOffset StartOfLocalDayUtc(DateTime localDate, TimeZoneInfo tz)
    {
        var unspecified = new DateTime(localDate.Year, localDate.Month, localDate.Day, 0, 0, 0, DateTimeKind.Unspecified);
        var offset = tz.IsInvalidTime(unspecified)
            ? tz.GetUtcOffset(unspecified.AddHours(1))
            : tz.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }

    private static double[] BuildSparkline(
        Dictionary<DateTimeOffset, double> buckets,
        DateTimeOffset startLocal,
        DateTimeOffset endLocal,
        bool useHourly,
        int maxPoints)
    {
        if (buckets.Count == 0) return [];
        var ordered = buckets.OrderBy(k => k.Key).Select(k => k.Value).ToArray();
        if (ordered.Length <= maxPoints) return ordered;
        var result = new double[maxPoints];
        for (var i = 0; i < maxPoints; i++)
        {
            var startIdx = (int)((long)i * ordered.Length / maxPoints);
            var endIdx = Math.Max(startIdx + 1, (int)((long)(i + 1) * ordered.Length / maxPoints));
            double sum = 0;
            for (var j = startIdx; j < endIdx && j < ordered.Length; j++) sum += ordered[j];
            result[i] = sum;
        }
        _ = startLocal; _ = endLocal; _ = useHourly;
        return result;
    }

    private static string FormatUtc(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public void BackupTo(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var dst = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fullDest,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString());
        dst.Open();
        connection.BackupDatabase(dst);
    }

    public void ClearAllHistory()
    {
        using var tx = connection.BeginTransaction(deferred: false);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM app_traffic_minute; DELETE FROM app_traffic_day; DELETE FROM app_monitoring_interval; DELETE FROM app_identity;";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    public void Dispose() => connection.Dispose();

    private sealed class AppAccumulator(AppIdentityInfo identity)
    {
        public AppIdentityInfo Identity { get; } = identity;
        public long Rx;
        public long Tx;
        public long TcpRx;
        public long TcpTx;
        public long UdpRx;
        public long UdpTx;
        public bool IsPartial;
        public Dictionary<DateTimeOffset, double> SparkBuckets { get; } = new();
    }
}
