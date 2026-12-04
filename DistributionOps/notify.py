"""Deliver monitoring state changes to an HTTPS webhook with persistent deduplication."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import sqlite3
from tempfile import TemporaryDirectory
from urllib.parse import urlsplit
from urllib.request import Request, build_opener

from release import NoRedirect, monitor


def send(url, payload, event_id):
    parts = urlsplit(url)
    if parts.scheme != "https" or not parts.hostname or parts.username or parts.fragment:
        raise ValueError("The monitoring webhook must be an HTTPS URL")
    headers = {"Content-Type": "application/json", "Idempotency-Key": event_id}
    if credentials := os.environ.get("CREDENTIALS_DIRECTORY"):
        token = (Path(credentials) / "webhook-token").read_text(encoding="utf-8").strip()
        headers["Authorization"] = f"Bearer {token}"
    request = Request(url, data=payload, headers=headers, method="POST")
    with build_opener(NoRedirect()).open(request, timeout=15) as response:
        if not 200 <= response.status < 300:
            raise OSError(f"Webhook status {response.status}")


def deliver(database, url, results):
    with sqlite3.connect(database, isolation_level="IMMEDIATE", timeout=30) as db:
        db.execute("CREATE TABLE IF NOT EXISTS alert (component TEXT PRIMARY KEY, kind TEXT NOT NULL, generation INTEGER NOT NULL)")
        for component, kind, message in results:
            # Commit each accepted event independently so a later failure cannot replay the whole batch.
            with db:
                db.execute("BEGIN IMMEDIATE")
                prior = db.execute("SELECT kind, generation FROM alert WHERE component = ?", (component,)).fetchone()
                if prior and prior[0] == kind:
                    continue
                generation = prior[1] + 1 if prior else 1
                event = "recovered" if kind == "ok" else kind
                if prior or kind != "ok":
                    payload = json.dumps({"component": component, "event": event, "message": message},
                                         ensure_ascii=False).encode("utf-8")
                    event_id = hashlib.sha256(f"rucm:{component}:{generation}:{event}".encode()).hexdigest()
                    send(url, payload, event_id)
                db.execute("INSERT INTO alert VALUES (?, ?, ?) ON CONFLICT(component) DO UPDATE SET kind=excluded.kind, generation=excluded.generation",
                           (component, kind, generation))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--state", required=True, type=Path)
    args = parser.parse_args()
    results = []
    with TemporaryDirectory(prefix="rucm-monitor-") as work:
        status = monitor(Path(work), lambda *event: results.append(event))
    deliver(args.state, os.environ["RUCM_ALERT_URL"], results)
    return status


if __name__ == "__main__":
    raise SystemExit(main())
