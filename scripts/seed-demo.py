#!/usr/bin/env python3
"""Seed a repeatable demo through the real local blob trigger and worker."""

from hashlib import sha256
import json
import os
import time
from urllib.error import HTTPError
from urllib.request import Request, urlopen

URL = os.environ["RECON_URL"]
BASE = URL + "/api"
DATE = "2026-11-30"
SETTLEMENT = "2026-12-01"
HEADER = "kind,id,account,security,date,quantity,price,settlement\n"


def call(path, data=None, user="alex", accept_conflict=False):
    headers = {"X-Demo-User": user}
    if data is not None and not isinstance(data, bytes):
        headers["Content-Type"] = "application/json"
        data = json.dumps(data).encode()
    request = Request(BASE + path, data=data, headers=headers)
    try:
        with urlopen(request, timeout=330) as response:
            return json.load(response)
    except HTTPError as exc:
        if accept_conflict and exc.code == 409:
            return None
        raise RuntimeError(f"{path}: {exc.code} {exc.read().decode()}") from exc


def add_alias(side, kind, code, canonical):
    call(
        "/aliases",
        dict(
            side=side,
            kind=kind,
            code=code,
            canonical=canonical,
            **{"from": "2020-01-01"},
        ),
        user="casey",
        accept_conflict=True,
    )


def fixed(security, quantity, price):
    return f"P{'':16}{'IB-402':12}{security:16}{DATE:10}{quantity:16}{price:16}{SETTLEMENT:10}"


def json_row(kind, security, quantity, price, trade_id=""):
    return dict(
        kind=kind,
        id=trade_id,
        account="CUST-070",
        security=security,
        date=DATE,
        quantity=quantity,
        price=price,
        settlement=SETTLEMENT,
    )


def main():
    add_alias("Internal", "Account", "IB-402", "PORT-402")
    add_alias("External", "Account", "CUST-070", "PORT-402")
    for code in ("UST10", "SPY", "BND", "CASH"):
        for side in ("Internal", "External"):
            add_alias(side, "Security", code, code)

    internal = HEADER + "\n".join(
        [
            f"trade,TR-2401,IB-402,UST10,{DATE},1000,98.45,{SETTLEMENT}",
            f"trade,TR-2402,IB-402,SPY,{DATE},250,610.25,{SETTLEMENT}",
            f"trade,TR-2403,IB-402,UST10,{DATE},125,98.47,{SETTLEMENT}",
            f"trade,TR-2405,IB-402,SPY,{DATE},25,611,{SETTLEMENT}",
            f"trade,TR-2406,IB-402,UNKNOWN,{DATE},10,10,{SETTLEMENT}",
        ]
    )
    external = json.dumps(
        [
            json_row("trade", "UST10", 1000, 98.45, "TR-2401"),
            json_row("trade", "SPY", 225, 610.25, "TR-2402"),
            json_row("trade", "UST10", 45, 98.44, "TR-2404"),
            json_row("position", "BND", 625, 72.12),
            json_row("position", "SPY", 70, 611),
        ]
    )
    files = {
        "internal-blotter.csv": internal,
        "internal-positions.fw": "\n".join(
            [fixed("BND", 640, 72.15), fixed("CASH", 15000, 1)]
        ),
        "external-statement.json": external,
        "external-executions.fix": "35=8|150=F|17=TR-2405|1=CUST-070|48=SPY|75=20261130|32=25|31=611|64=20261201|",
    }
    hashes = set()
    for name, text in files.items():
        data = text.encode()
        call(f"/files?name={name}", data)
        hashes.add(sha256(data).hexdigest().upper())

    deadline = time.monotonic() + 120
    while time.monotonic() < deadline:
        receipts = [
            receipt for receipt in call("/receipts") if receipt["hash"] in hashes
        ]
        if len(receipts) == len(files):
            run = call("/runs", {"businessDate": DATE})
            print(
                f"Run #{run['id']} for {DATE}: {run['matched']} matched keys, {run['breaks']} breaks."
            )
            print(f"Open {URL} and choose TR-2402.")
            return
        time.sleep(2)
    raise RuntimeError(
        "Timed out waiting for inbox receipts. See .local/logs/functions.log and api.log."
    )


if __name__ == "__main__":
    main()
