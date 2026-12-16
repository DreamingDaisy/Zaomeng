"""Project the three legacy storefront views from local official config tables."""

import argparse
from datetime import date, datetime, timedelta, timezone
import hashlib
import json
from pathlib import Path
import xml.etree.ElementTree as ET


EXCHANGE_CURRENCIES = {"143200001": "mid-autumn", "143200009": "theme"}
GAME_TIME = timezone(timedelta(hours=8))


def read_rows(data):
    return [{field.tag: field.text for field in row} for row in ET.fromstring(data)]


def optional_number(row, key):
    value = int(row[key])
    return value if value > 0 else None


def window_time(value):
    if value == "-1":
        return None
    return datetime.strptime(value, "%Y/%m/%d-%H:%M:%S").replace(tzinfo=GAME_TIME).isoformat()


def dungeon_names(value, names):
    ids = (int(part) for part in value.split(";"))
    return [names.get(dungeon_id, f"副本 #{dungeon_id}") for dungeon_id in ids if dungeon_id > 0]


def project(shop_data, dungeon_data):
    names = {int(row["id"]): row["name"] for row in read_rows(dungeon_data) if row.get("name")}
    offers = []
    for row in read_rows(shop_data):
        shop = EXCHANGE_CURRENCIES.get(row["changeID"])
        if shop is not None:
            price = int(row["purchaseNum"])
        elif int(row["consumeSpirit"]) > 0:
            shop, price = "souls", int(row["consumeSpirit"])
        else:
            continue
        if price <= 0 or int(row["num"]) <= 0 or not row["name"]:
            raise ValueError(f"Incomplete offer {row['id']}")
        offers.append({
            "id": int(row["id"]), "itemId": int(row["itemId"]), "name": row["name"].strip(),
            "shop": shop, "quantity": int(row["num"]), "price": price,
            "purchaseLimit": optional_number(row, "purchaseMaxNum"),
            "weeklyLimit": optional_number(row, "weekPurchaseMaxNum"),
            "startsAt": window_time(row["shelfTime"]), "endsAt": window_time(row["underTime"]),
            "visibleAfter": dungeon_names(row["visibleAfterDungeonId"], names),
            "hiddenAfter": dungeon_names(row["hideAfterDungeonId"], names),
            "shopLocations": dungeon_names(row["dungeonId"], names),
            "configuredClosed": int(row["isClose"]) == 1,
            "yiPanFlag": int(row["openYiPan"]) == 1,
        })
    return offers


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--shop", type=Path, required=True)
    parser.add_argument("--dungeon", type=Path, required=True)
    parser.add_argument("--source-date", type=date.fromisoformat, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--exchange", type=Path)
    args = parser.parse_args()
    shop_data = args.shop.read_bytes()
    offers = project(shop_data, args.dungeon.read_bytes())
    if len({offer["id"] for offer in offers}) != len(offers):
        raise ValueError("Duplicate shop offer IDs")
    header = {"sourceDate": args.source_date.isoformat(), "shopSha256": hashlib.sha256(shop_data).hexdigest()}
    lines = ["    " + json.dumps(offer, ensure_ascii=False, separators=(",", ":")) for offer in offers]
    args.output.write_text(json.dumps(header)[:-1] + ',\n  "offers": [\n' + ",\n".join(lines) + "\n  ]\n}\n", encoding="utf-8")
    if args.exchange:
        source = {int(r["id"]): r for r in read_rows(shop_data)}
        entries = []
        for offer in offers:
            raw = source[offer["id"]]
            if (raw["itemType"] != "1" or any(int(raw[key]) > 0 for key in
                    ("consumeYB", "yuanxiaoMoney", "jjcMoney", "petjjcMoney", "baoQuan", "needDevote",
                     "integral", "xinYuanBi", "beiKe", "bonusPoints", "plantPoints", "extGem"))):
                raise ValueError("Unexpected currency or item type")
            entries.append({k: v for k, v in offer.items() if k not in
                            ("name", "visibleAfter", "hiddenAfter", "shopLocations", "yiPanFlag")} |
                           {"type": int(raw["type"]), "currency": optional_number(raw, "changeID")})
        args.exchange.write_text(json.dumps(header | {"offers": entries}, separators=(",", ":")), encoding="utf8")


if __name__ == "__main__":
    main()
