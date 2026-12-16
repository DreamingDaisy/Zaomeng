"""Read-only projection of the selected record's inventory models."""
import hashlib
import json
import math
from pathlib import Path


CATALOG = json.loads(Path(__file__).with_name("inventory-catalog.json").read_text(encoding="utf-8"))
ITEM_NAMES = json.loads(Path(__file__).with_name("drop-item-names.json").read_text(encoding="utf-8"))["items"]
PET_NAMES = {str(row["id"]): row["name"] for row in json.loads(
    Path(__file__).with_name("daily-config-pet.json").read_text(encoding="utf-8"))}
MOUNT_NAMES = json.loads(Path(__file__).with_name("mount-names.json").read_text(encoding="utf-8"))
PET_QUALITY = json.loads(Path(__file__).with_name("pet-quality.json").read_text(encoding="utf-8"))["isBaby"]
MAX_ROWS = 2048
ATTRIBUTES = (
    "hpMax", "mpMax", "atk", "phyDef", "magRes", "reduceMagDef", "hit",
    "dodge", "critical", "toughness", "lucky", "guardian", "reHP", "reMP",
    "suckBlood", "backLash", "soulCritical", "soulToughness", "soulAtk",
    "soulPhydef", "growthRate", "xMove", "fatigueMax", "reFatigue",
)
ROUNDED_ATTRIBUTES = frozenset((
    "hpMax", "mpMax", "atk", "phyDef", "lucky", "guardian", "reHP", "reMP",
    "suckBlood", "backLash", "xMove", "fatigueMax", "reFatigue",
))


def uint(value, maximum=0xffffffff):
    if isinstance(value, str) and value.isascii() and value.isdecimal() and len(value) <= 10:
        value = int(value)
    return value if type(value) is int and 0 <= value <= maximum else None


def stat(value):
    if isinstance(value, str) and len(value) <= 32:
        try:
            value = float(value)
        except ValueError:
            return None
    return value if type(value) in (int, float) and abs(value) <= 1e15 and math.isfinite(value) else None


def bag_rows(bag):
    if not isinstance(bag, dict):
        return None
    raw_rows = bag.get("items")
    # The client accepts an omitted repeated field when it only has the
    # capacity. JSON scene replies can also provide a keyed object.
    if raw_rows is None and uint(bag.get("itemCount"), MAX_ROWS) is not None:
        raw_rows = []
    elif isinstance(raw_rows, dict):
        raw_rows = list(raw_rows.values())
    if not isinstance(raw_rows, list) or len(raw_rows) > MAX_ROWS:
        return None
    return raw_rows


def project_bag(bag, equipment):
    raw_rows = bag_rows(bag)
    if raw_rows is None:
        return None
    capacity = uint(bag.get("itemCount"), MAX_ROWS)
    config = CATALOG["equipment" if equipment else "items"]
    rows = []
    for raw in raw_rows:
        if not isinstance(raw, dict) or not (item_id := uint(raw.get("id"))):
            return None
        quantity = (uint(raw.get("count")) or 1) if equipment else uint(raw.get("count"))
        if not quantity:
            return None
        item_key = str(item_id)
        name, category, description = config.get(item_key, (f"未知物品 #{item_id}", "未分类", ""))
        name = ITEM_NAMES.get(item_key, name)
        attributes = {}
        if equipment:
            for key in ATTRIBUTES:
                if (value := stat(raw.get(key))) is not None:
                    # ItemVo.buildFromObject calls Unify.roundFdInt for these fields.
                    attributes[key] = math.floor(value + 1e-7 + 0.5) if key in ROUNDED_ATTRIBUTES else value
        row = {
            "itemId": item_id,
            "name": name,
            "category": category,
            "quantity": quantity,
            "description": description,
            "level": uint(raw.get("level"), 100000) if equipment else None,
            "attributes": attributes,
        }
        if equipment:
            quality, part = CATALOG.get("equipmentDetails", {}).get(item_key, (None, None))
            # ItemVo initializes lock to 0 when a scene omits the field.
            lock = raw.get("lock", 0)
            if type(lock) is not bool:
                value = uint(lock)
                lock = value != 0 if value is not None else None
            row.update(qualityCode=quality, equipmentPart=part, locked=lock)
            elements = raw.get("fiveElements")
            if isinstance(elements, str) and len(elements) <= 16:
                elements = elements.split(",")
            if isinstance(elements, list) and 1 <= len(elements) <= 5:
                parsed = [uint(element, 5) for element in elements]
                if all(parsed) and len(set(parsed)) == len(parsed):
                    row["fiveElements"] = parsed
        rows.append(row)
    used = len(rows)
    # The official BagVO computes remaining slots as itemCount - row count.
    # Keep the actual rows if the capacity is missing or inconsistent.
    return {"capacity": capacity if capacity is not None and capacity >= used else None,
            "used": used, "rows": rows}


def comparison_tag(*values):
    data = json.dumps(values, ensure_ascii=True, separators=(",", ":")).encode("ascii")
    return hashlib.sha256(data).hexdigest()


def project_companion_bag(bag, row_key, names, label, *, require_unique_entity=True, scope=None):
    # The selected-record schema uses horseListModel for pets and horses.
    if not isinstance(bag, dict):
        return None
    raw_rows = bag.get(row_key)
    if not isinstance(raw_rows, (list, dict)) or len(raw_rows) > MAX_ROWS:
        # No explicit rows: do not infer an empty bag from capacity alone.
        return None
    values = raw_rows.values() if isinstance(raw_rows, dict) else raw_rows
    rows = []
    seen = set()
    for raw in values:
        if not isinstance(raw, dict) or not (species_id := uint(raw.get("id"))):
            return None
        encoded_name = raw.get("entityId")
        if not isinstance(encoded_name, str) or not 0 < len(encoded_name) <= 256:
            return None
        parts = encoded_name.split(";", 2)
        entity = parts[0]
        if not entity or not entity.isprintable():
            return None
        if require_unique_entity:
            if entity in seen:
                return None
            seen.add(entity)
        species_name = names.get(str(species_id)) or f"{label} #{species_id}"
        nickname = parts[1].strip() if len(parts) == 2 else ""
        if not nickname.isprintable() or len(nickname.encode("utf-16-le")) > 192:
            nickname = ""
        rows.append({
            "speciesId": species_id,
            "name": nickname or species_name,
            "speciesName": species_name,
            "level": uint(raw.get("level"), 10000),
            "healthAptitude": uint(raw.get("hpQualification")),
            "attackAptitude": uint(raw.get("atkQualification")),
            "defenseAptitude": uint(raw.get("defQualification")),
        })
        if scope:
            # Never use nickname or mutable stats as identity. Duplicate mount
            # prefixes remain grouped so comparison can flag uncertain matches.
            rows[-1]["comparisonTag"] = comparison_tag(scope, row_key, entity)
        if row_key == "pets":
            rows[-1].update(potential=uint(raw.get("capacity")), bone=uint(raw.get("bone")), spirit=uint(raw.get("wakan")),
                            isBaby=PET_QUALITY.get(str(species_id)))

    used = len(rows)
    capacity = uint(bag.get("itemCount"), MAX_ROWS)
    result = {"capacity": capacity if capacity is not None and capacity >= used else None,
              "used": used, "rows": rows}
    if scope:
        result["comparisonScope"] = scope
    return result


def project_feather_bag(bag):
    rows = bag_rows(bag)
    if rows is None:
        return None
    details = CATALOG.get("featherDetails", {})
    normalized = []
    for raw in rows:
        if not isinstance(raw, dict):
            return None
        item_id = uint(raw.get("itemId"))
        legacy_id = uint(raw.get("id"))
        if not item_id or str(legacy_id) in details and str(item_id) not in details:
            item_id = legacy_id
        elif item_id != legacy_id and str(item_id) in details and str(legacy_id) in details:
            return None
        if not item_id:
            return None
        normalized.append(dict(raw, id=item_id))
    projected = project_bag(dict(bag, items=normalized), equipment=True)
    if projected is None:
        return None
    for row in projected["rows"]:
        quality, description = details.get(str(row["itemId"]), (None, ""))
        row.update(category="羽毛", qualityCode=quality, description=description, equipmentPart=None)
    return projected


def project_weekly_shop_purchases(rows):
    if not isinstance(rows, list) or len(rows) > MAX_ROWS:
        return None
    purchases = {}
    for row in rows:
        if not isinstance(row, dict):
            return None
        item_id = uint(row.get("itemId"))
        quantity = uint(row.get("num"))
        if not item_id or quantity is None or item_id in purchases:
            return None
        purchases[item_id] = quantity
    return purchases


def project_inventory(record):
    record_id = record.get("_id")
    scope = comparison_tag("capture",record_id) if isinstance(record_id,str) and record_id.strip() else None
    return {
        "items": project_bag(record.get("itemsBag"), equipment=False),
        "equipment": project_bag(record.get("equipsBag"), equipment=True),
        "pets": project_companion_bag(record.get("petList"), "pets", PET_NAMES, "宠物", scope=scope),
        # Mount rows count as occupied slots even when the game repeats an entity prefix.
        "mounts": project_companion_bag(record.get("horseList"), "horses", MOUNT_NAMES, "坐骑",
                                        require_unique_entity=False, scope=scope),
        "feathers": project_feather_bag(record.get("featherBag")),
        "weeklyShopPurchases": project_weekly_shop_purchases(record.get("weekBuyGoodsNum")),
    }
