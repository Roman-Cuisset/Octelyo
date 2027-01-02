"""Read-only snapshot of the collection transaction and optional storage statistics."""

from contextlib import closing
import json
from pathlib import Path
import sqlite3
import sys


def snapshot(path, after_id, after_epoch, cadence_ms, detailed, integrity):
    uri = Path(path).resolve().as_uri() + "?mode=ro"
    with closing(sqlite3.connect(uri, uri=True, timeout=2)) as connection:
        connection.row_factory = sqlite3.Row
        connection.execute("BEGIN")
        if connection.execute("PRAGMA user_version").fetchone()[0] != 7:
            raise ValueError("Unsupported collection schema")
        latest = connection.execute("""
            SELECT id, captured_epoch_ms AS epochMs, measured_intervals AS measured,
                   zero_intervals AS zero, no_active_interfaces AS noActive
            FROM collection_sample ORDER BY id DESC LIMIT 1
            """).fetchone()
        result = {"observation": dict(latest) if latest else None, "effectiveSeconds": 0}
        if after_id and after_epoch and latest and latest["id"] > after_id:
            previous = after_epoch
            for row in connection.execute("""
                SELECT captured_epoch_ms FROM collection_sample WHERE id > ? ORDER BY id
                """, (after_id,)):
                elapsed = row[0] - previous
                if 0 < elapsed <= cadence_ms * 1.5:
                    result["effectiveSeconds"] += min(elapsed, cadence_ms) / 1000
                previous = row[0]
        if detailed:
            result["userVersion"] = 7
            for key, pragma in (("pageCount", "page_count"), ("freelistCount", "freelist_count"),
                                ("pageSize", "page_size")):
                result[key] = connection.execute(f"PRAGMA {pragma}").fetchone()[0]
            result["trafficMinuteRows"], result["lastMinuteEpoch"] = connection.execute(
                "SELECT COUNT(*), MAX(minute_epoch) FROM traffic_minute").fetchone()
            result["zeroSpanRows"], result["zeroIntervalsCovered"], result["lastZeroEndEpoch"] = connection.execute(
                "SELECT COUNT(*), COALESCE(SUM(interval_count), 0), MAX(end_minute_epoch) FROM traffic_zero_span"
            ).fetchone()
            result["archiveDayRows"] = connection.execute("SELECT COUNT(*) FROM traffic_archive_day").fetchone()[0]
        if integrity:
            result["integrity"] = connection.execute("PRAGMA integrity_check").fetchone()[0]
        return result


if __name__ == "__main__":
    db, after_id, after_epoch, cadence_ms, detailed, integrity = sys.argv[1:]
    print(json.dumps(snapshot(db, int(after_id), int(after_epoch), int(cadence_ms), detailed == "1", integrity == "1")))
