"""Single additional weekly City West reward. Never part of a dungeon run."""
from dataclasses import dataclass
from pathlib import Path
import json
import time
from threading import Event
from uuid import uuid4

from resource_projection import number
from inventory_projection import project_bag

BUY = "scene.copyHandler.buyDungeonTreasureCount"
RULE = next(r for r in json.loads(Path(__file__).with_name("daily-config-dungeontreasure.json").read_text(
    encoding="utf8")) if r["id"] == "2127")
PRICE = int(RULE["challengeAgainPointTicket"])
VALID_RULE = (PRICE == 400 and RULE["dungeonId"] == "2126" and RULE["activityId"] == "1081" and
              RULE["resetType"] == "2" and RULE["resetNum"] == "1" and RULE["roleLevel"] == "80"
              and RULE["openDungeonId"] == "46" and RULE["emptyBagNum"] == "3")


def weekly_used(record):
    identity = record.get("_id")
    if not isinstance(identity, str) or not identity:
        return None
    key = f"{identity}_DungeonTreasure_2127"
    ledger = record.get("everyWeekSetting")
    if not isinstance(ledger, dict):
        return None
    return number(ledger.get(key, 0))


class WeeklyObservation:
    """Retain one counter only during the current scene, never an entire push."""
    def __init__(self, identity):
        self.identity = identity
        self.received = Event()
        self.used = None

    def accept(self, payload):
        if not isinstance(payload, dict):
            return
        if payload.get("type") == "onSendRecord":
            payload = payload.get("message")
        if not isinstance(payload, dict) or not isinstance(self.identity, str):
            return
        key = f"{self.identity}_DungeonTreasure_2127"
        ledger = payload.get("everyWeekSetting")
        if not isinstance(ledger, dict) or (key not in ledger and payload.get("rid") != self.identity):
            return
        self.used = number(ledger.get(key, 0))
        self.received.set()

    def merge(self, record, wait):
        if record.get("_id") != self.identity or "everyWeekSetting" in record:
            return record
        if self.received.wait(wait) and self.used is not None:
            return dict(record, everyWeekSetting={f"{self.identity}_DungeonTreasure_2127": self.used})
        return record


def inspect(record, user, protected):
    level = record.get("p1")
    level = number(level.get("level")) if isinstance(level, dict) else None
    history = record.get("copyHistory")
    passed = None
    if isinstance(history, list) and all(isinstance(r,dict) and type(r.get("id")) is int for r in history):
        rows = [r for r in history if r["id"] == 46]
        if not rows:
            passed = False
        elif len(rows) == 1 and number(rows[0].get("num")) is not None:
            passed = rows[0]["num"] > 0
    items = project_bag(record.get("itemsBag"), False)
    empty = items["capacity"] - items["used"] if items and items["capacity"] is not None else None
    used = weekly_used(record)
    points = number(user.get("gem"))
    remaining = None if used is None else max(0, 1-used)
    return dict(price=PRICE, remaining=remaining, used=used, points=points, level=level,
                passed=passed, empty=empty, protected=protected, valid=VALID_RULE)


def allowed(info):
    return (info["valid"] and not info["protected"] and info["used"] == 1 and info["passed"] is True
            and (info["level"] or 0) >= 80 and (info["empty"] or 0) >= 3 and (info["points"] or 0) >= PRICE)


@dataclass(frozen=True)
class Purchase:
    info: dict
    expires: float

    def available(self, record, user, protected):
        return time.monotonic() <= self.expires and self.info == inspect(record, user, protected) and allowed(self.info)

    def request(self):
        return BUY, {"id": 2127}

    def confirmed(self, reply, record, user):
        expected = self.info["points"] - PRICE
        return (number(reply.get("gem")) == expected and number(user.get("gem")) == expected and
                weekly_used(record) == 0 and ("everyWeekSetting" not in reply or
                weekly_used({"_id": record.get("_id"),"everyWeekSetting": reply["everyWeekSetting"]}) == 0))


def issue(record, user, protected, targets):
    info = inspect(record, user, protected)
    if not allowed(info):
        return info
    token = uuid4().hex
    targets[token] = Purchase(info, time.monotonic()+60)
    return dict(info, key=token)
