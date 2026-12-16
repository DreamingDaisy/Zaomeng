"""Single-bundle exchanges bound to the last inventory view."""
from collections import Counter
from dataclasses import dataclass
from datetime import datetime, timezone
import json
from pathlib import Path
from uuid import uuid4

from inventory_projection import project_inventory, uint

CATALOG = json.loads(Path(__file__).with_name("shop-exchange.json").read_text(encoding="utf8"))
OFFERS = {o["id"]: o for o in CATALOG["offers"]}
SHOPS = {"souls": (None, (0, 6, 8, 24)), "theme": (143200009, (13,)), "mid-autumn": (143200001, (4,))}


def stock(view):
    if view["items"] is None:
        return None
    result = Counter()
    for item in view["items"]["rows"]:
        result[item["itemId"]] += item["quantity"]
    return result


def quote(offer, record, view, counts, now):
    currency, types = SHOPS[offer["shop"]]
    if (counts is None or offer["configuredClosed"] or offer["currency"] != currency
            or offer["type"] not in types or offer["price"] <= 0 or offer["quantity"] <= 0
            or offer["startsAt"] and now < datetime.fromisoformat(offer["startsAt"])
            or offer["endsAt"] and now > datetime.fromisoformat(offer["endsAt"])):
        return None
    balance = counts[currency] if currency else uint(record.get("spirit"), 2**53 - 1)
    item = offer["itemId"]
    if balance is None or balance < offer["price"] or item == currency:
        return None
    used = None
    if offer["weeklyLimit"] is not None:
        weekly = view["weeklyShopPurchases"]
        if weekly is None or weekly.get(item, 0) >= offer["weeklyLimit"]:
            return None
        used = weekly.get(item, 0)
    return Exchange(offer["id"], balance, counts[item], used)


@dataclass(frozen=True)
class Exchange:
    goods: int
    balance: int
    owned: int
    weekly_used: int | None

    def request(self):
        return "scene.itemHandler.generalShop", {"goodsId": self.goods, "type": OFFERS[self.goods]["type"], "num": 1}

    def available(self, record):
        view = project_inventory(record)
        return self == quote(OFFERS[self.goods], record, view, stock(view), datetime.now(timezone.utc))

    def confirmed(self, record):
        offer = OFFERS[self.goods]
        view = project_inventory(record)
        counts = stock(view)
        if counts is None or counts[offer["itemId"]] != self.owned + offer["quantity"]:
            return False
        currency = offer["currency"]
        remaining = counts[currency] if currency else uint(record.get("spirit"), 2**53 - 1)
        weekly = view["weeklyShopPurchases"]
        return remaining == self.balance - offer["price"] and (self.weekly_used is None or
            weekly is not None and weekly.get(offer["itemId"]) == self.weekly_used + 1)


def issue_exchanges(record, view, targets):
    counts = stock(view)
    now = datetime.now(timezone.utc)
    keys = {}
    for offer in OFFERS.values():
        target = quote(offer, record, view, counts, now)
        if target is not None:
            key = uuid4().hex
            targets[key] = target
            keys[offer["id"]] = key
    view["shopKeys"] = keys
    view["shopHash"] = CATALOG["shopSha256"]
