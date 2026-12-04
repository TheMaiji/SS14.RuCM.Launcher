"""Deliver monitoring state changes to an HTTPS webhook with persistent deduplication."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import sqlite3
import sys
from tempfile import TemporaryDirectory
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import Request, build_opener

from release import NoRedirect, monitor


def send(url, payload, event_id):
    parts = urlsplit(url)
    if parts.scheme != "https" or not parts.hostname or parts.username or parts.fragment:
        raise ValueError("The monitoring webhook must be an HTTPS URL")
    headers = {"Content-Type": "application/json", "Idempotency-Key": event_id}
    if credentials := os.environ.get("CREDENTIALS_DIRECTORY"):
        token_file = Path(credentials) / "webhook-token"
        if token_file.is_file():
            headers["Authorization"] = f"Bearer {token_file.read_text(encoding='utf-8').strip()}"
    request = Request(url, data=payload, headers=headers, method="POST")
    with build_opener(NoRedirect()).open(request, timeout=15) as response:
        if not 200 <= response.status < 300:
            raise OSError(f"Webhook status {response.status}")


def discord_url():
    credential = Path(os.environ["CREDENTIALS_DIRECTORY"]) / "discord-webhook"
    url = credential.read_text(encoding="utf-8").strip()
    parts = urlsplit(url)
    if (parts.scheme != "https" or parts.netloc != "discord.com" or parts.query or parts.fragment
            or not re.fullmatch(r"/api(?:/v[0-9]+)?/webhooks/[0-9]+/[A-Za-z0-9._-]+", parts.path)):
        raise ValueError("Invalid Discord webhook credential")
    return url


def discord_request(url, payload=None):
    request = Request(url, data=payload, headers={"Content-Type": "application/json",
                                                  "User-Agent": "RuCM-Distribution/1.0"})
    try:
        with build_opener(NoRedirect()).open(request, timeout=15) as response:
            body = response.read(65537)
        if len(body) > 65536:
            raise ValueError("Discord returned an oversized response")
        return json.loads(body)
    except HTTPError as error:
        raise ValueError(f"Discord webhook returned HTTP {error.code}") from None
    except (URLError, TimeoutError, OSError, json.JSONDecodeError):
        raise ValueError("Discord webhook request or response failed") from None


def send_discord(url, payload, event_id):
    details = json.loads(payload)
    prefix = f"RuCM · {details['component']} · {details['event']}\n"
    text = prefix + details["message"][:max(0, 1800 - len(prefix))] + f"\nID {event_id[:12]}"
    data = json.dumps({"content": text, "allowed_mentions": {"parse": []}},
                      ensure_ascii=False).encode("utf-8")
    reply = discord_request(url + "?wait=true", data)
    if not isinstance(reply, dict) or not str(reply.get("id", "")).isdigit():
        raise ValueError("Discord did not confirm the message ID")


def deliver(database, url, results, sender=send):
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
                    sender(url, payload, event_id)
                db.execute("INSERT INTO alert VALUES (?, ?, ?) ON CONFLICT(component) DO UPDATE SET kind=excluded.kind, generation=excluded.generation",
                           (component, kind, generation))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--state", type=Path)
    parser.add_argument("--check-discord", metavar="CHANNEL_ID")
    args = parser.parse_args()
    if args.check_discord:
        identity = discord_request(discord_url())
        if str(identity.get("channel_id")) != args.check_discord:
            raise ValueError("Discord webhook does not belong to the approved channel")
        print("Discord webhook identity matches the approved channel")
        return 0
    if args.state is None:
        parser.error("--state is required for scheduled monitoring")
    results = []
    with TemporaryDirectory(prefix="rucm-monitor-") as work:
        status = monitor(Path(work), lambda *event: results.append(event))
    if os.environ.get("RUCM_ALERT_FORMAT") == "discord":
        deliver(args.state, discord_url(), results, sender=send_discord)
    else:
        deliver(args.state, os.environ["RUCM_ALERT_URL"], results)
    return status


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (KeyError, OSError, ValueError) as error:
        sys.exit(f"Monitoring delivery failed: {error}")
