"""Single-entry backpack actions bound to the latest confirmed save view."""
import json
from pathlib import Path
from collections import Counter
from copy import deepcopy
from dataclasses import dataclass
from uuid import uuid4
from shop_exchange import Exchange, issue_exchanges
from crafting_actions import Craft, Dismantle, issue_crafts
import west_reward
import alchemy

from inventory_projection import CATALOG, bag_rows, project_bag, project_inventory, project_feather_bag, uint


USE_ITEM = "scene.playerHandler.useItem1"
SELL_EQUIPMENT = "scene.playerHandler.sellItem"
DIRECT_USE = frozenset(CATALOG["directUse"])
FEATHER_GROUP = (1, 2, 3)
DISASSEMBLE_FEATHERS = "scene.equipSecondHandler.oneKeyDisassembledFeather"


@dataclass(frozen=True)
class FeatherGroup:
    original: dict

    def request(self):
        return DISASSEMBLE_FEATHERS, {"qualitys": list(FEATHER_GROUP)}


def feather_candidates(bag):
    if bag is None or any(not r["qualityCode"] for r in bag["rows"]):
        return None
    rows = [r for r in bag["rows"] if r["qualityCode"] in FEATHER_GROUP]
    return rows if all(r["locked"] is False for r in rows) else None


@dataclass(frozen=True)
class InventoryTarget:
    equipment: bool
    item_id: int
    quantity: int
    entity: str | None = None
    original: dict | None = None
    player: int = 1
    roles: tuple = (None, None)

    def request(self):
        # Both role and item are fixed when the single-use inventory entry is issued.
        if self.equipment:
            return SELL_EQUIPMENT, {"itemId": self.item_id, "entityId": self.entity, "bagType": 0}
        if self.player not in (1, 2) or (self.player == 2 and not all(self.roles)):
            raise ValueError("Unverified role")
        return USE_ITEM, {"itemId": self.item_id, "pNum": self.player}


def item_roles(record):
    def role(player):
        if not isinstance(player, dict):
            return None
        name = player.get("kindName")
        level = uint(player.get("level"), 100000)
        if not isinstance(name, str) or not name.strip() or not name.isprintable() or len(name) > 64 or not level:
            return None
        return f"{name.strip()} Lv.{level}"
    return role(record.get("p1")), role(record.get("p2"))


def sale_protected(user):
    # Official BackpackMediator 30472 invokes the second-password flow for
    # isPassword == 2. This tool leaves protected sales to the official client.
    return not isinstance(user, dict) or uint(user.get("isPassword", 0)) not in (0, 1)


def entity_key(row):
    value = row.get("entityId") if isinstance(row, dict) else None
    return value if isinstance(value, str) and 0 < len(value) <= 128 and value.isprintable() else None


def matching_quantity(record, item_id):
    bag = project_bag(record.get("itemsBag"), equipment=False)
    if bag is None:
        return None
    return sum(row["quantity"] for row in bag["rows"] if row["itemId"] == item_id)


def can_sell(row, user):
    return (not sale_protected(user) and row.get("lock", 0) in (0, "0", False)
            and str(uint(row.get("id"))) in CATALOG["equipment"])


def companion_rows(record, mount):
    group = record.get("horseList" if mount else "petList")
    rows = group.get("horses" if mount else "pets") if isinstance(group, dict) else None
    if isinstance(rows, dict):
        rows = list(rows.values())
    return rows if isinstance(rows, list) and all(isinstance(r, dict) for r in rows) else []


def companion_id(row):
    raw = row.get("entityId")
    if not isinstance(raw, str) or raw.count(";") > 1:
        return None
    value = raw.partition(";")[0]
    return value if value and value.strip() == value and value.isprintable() and len(value) <= 96 else None


def releasable(row):
    # An equipped or active individual must be handled in the game first.
    lock = row.get("lock", 0)
    return (uint(row.get("status", 0)) == 0 and (lock is False or uint(lock) == 0)
            and row.get("equipments") in (None, {}, []) and row.get("petCrystal") in (None, {}, []))


@dataclass(frozen=True)
class CompanionTarget:
    mount: bool
    entity: str
    player: int
    original: dict
    roles: tuple
    previous: frozenset

    def request(self):
        if self.player:
            verb = "rideHorse" if self.mount else "fightPet"
            return "scene.animalHandler." + verb, {"entityId": self.entity, "pNum": self.player}
        verb = "freeHorse" if self.mount else "freePet"
        return "scene.animalHandler." + verb, {"entityId": self.entity}

    def available(self, record, user):
        rows = companion_rows(record, self.mount)
        matches = [r for r in rows if companion_id(r) == self.entity]
        if len(matches) != 1 or matches[0] != self.original or self.roles != item_roles(record):
            return False
        if len(rows) != len(self.previous) or frozenset(map(companion_id, rows)) != self.previous:
            return False
        if self.player:
            return bool(self.roles[self.player-1]) and uint(matches[0].get("status", 0)) == 0
        return not sale_protected(user) and releasable(matches[0])

    def confirmed(self, record):
        group = record.get("horseList" if self.mount else "petList")
        name = "horses" if self.mount else "pets"
        if not isinstance(group, dict) or not isinstance(group.get(name), (list, dict)):
            return False
        rows = companion_rows(record, self.mount)
        ids = [companion_id(r) for r in rows]
        if len(rows) != len(group[name]) or None in ids or len(ids) != len(set(ids)):
            return False
        if not self.player:
            return set(ids) == self.previous - {self.entity}
        return (set(ids) == self.previous and
                [companion_id(r) for r in rows if uint(r.get("status")) == self.player] == [self.entity])


def issue_companions(record, view, targets):
    roles = item_roles(record)
    for mount, name in ((False, "pets"), (True, "mounts")):
        bag = view.get(name)
        if not bag or not bag.get("comparisonScope"):
            continue
        rows = companion_rows(record, mount)
        identities = frozenset(map(companion_id, rows))
        if len(rows) != len(identities) or None in identities or len(rows) != bag["used"]:
            continue
        actions = {}
        for row, raw in zip(bag["rows"], rows, strict=True):
            entity = companion_id(raw)
            status = uint(raw.get("status", 0), 2)
            info = {"player": status}
            if status == 0:
                for player, field in enumerate(("release", "first", "second")):
                    if player and not roles[player-1]:
                        continue
                    if not player and (view["saleProtected"] or not releasable(raw)):
                        continue
                    key = uuid4().hex
                    targets[key] = CompanionTarget(mount, entity, player, deepcopy(raw), roles, identities)
                    info[field] = key
            actions[row["comparisonTag"]] = info
        bag["actions"] = actions


SALE_PRICES = json.loads(Path(__file__).with_name("item-sale-prices.json").read_text(encoding="utf8"))


def soul_balance(record):
    value = record.get("spirit")
    if isinstance(value, str) and value.isascii() and value.isdecimal() and len(value) <= 16:
        value = int(value)
    return value if type(value) is int and 0 <= value <= 9007199254740991 else None


def sale_row(raw):
    lock = raw.get("lock", 0)
    return (lock is False or uint(lock) == 0) and not raw.get("entityId")


@dataclass(frozen=True)
class PropSale:
    item_id: int
    quantity: int
    price: int
    souls: int
    original: dict

    def request(self):
        return SELL_EQUIPMENT, {"bagType": 1, "itemId": self.item_id}

    def available(self, record, user):
        rows = bag_rows(record.get("itemsBag"))
        if sale_protected(user) or not rows or soul_balance(record) != self.souls:
            return False
        if matching_quantity(record, self.item_id) != self.quantity:
            return False
        matches = [r for r in rows if uint(r.get("id")) == self.item_id]
        return (len(matches)==1 and matches[0]==self.original and sale_row(matches[0])
                and SALE_PRICES.get(str(self.item_id))==self.price)

    def confirmed(self, record):
        return (matching_quantity(record, self.item_id)==0
                and soul_balance(record)==self.souls+self.quantity*self.price)


def issue_prop_sales(record, view, targets):
    souls = soul_balance(record)
    if view["saleProtected"] or souls is None:
        return
    rows = view["items"]["rows"]
    counts = Counter(r["itemId"] for r in rows)
    for row, raw in zip(rows, bag_rows(record["itemsBag"]), strict=True):
        item_id = row["itemId"]
        price = SALE_PRICES.get(str(item_id))
        if not price or counts[item_id]!=1 or not sale_row(raw) or souls+price*row["quantity"]>9007199254740991:
            continue
        token = uuid4().hex
        row.update(saleKey=token, salePrice=price)
        targets[token] = PropSale(item_id, row["quantity"], price, souls, deepcopy(raw))


class InventoryActions:
    def __init__(self):
        self.targets = {}
        self.scope = None
        self.instances = {}

    def snapshot(self, rid, record, user):
        self.targets.clear()
        scope = (rid, record.get("_id"))
        previous = self.instances if self.scope == scope else {}
        self.scope = scope
        self.instances = {}
        view = project_inventory(record)
        view["alchemyEntry"] = alchemy.entry_status(record)
        view["saleProtected"] = sale_protected(user)
        issue_companions(record, view, self.targets)
        view["westReward"] = west_reward.issue(record, user if isinstance(user,dict) else {}, view["saleProtected"], self.targets)
        if not view["saleProtected"]:
            issue_exchanges(record, view, self.targets)
        feathers = feather_candidates(view["feathers"])
        if feathers and not view["saleProtected"]:
            key = uuid4().hex
            self.targets[key] = FeatherGroup(deepcopy(record["featherBag"]))
            for row in feathers:
                row["actionKey"] = key
        if view["items"] is not None:
            issue_prop_sales(record, view, self.targets)
            roles = item_roles(record)
            quantities = Counter()
            for row in view["items"]["rows"]:
                quantities[row["itemId"]] += row["quantity"]
            for row in view["items"]["rows"]:
                if row["itemId"] in DIRECT_USE:
                    key = uuid4().hex
                    row["actionKey"] = key
                    self.targets[key] = InventoryTarget(False, row["itemId"], quantities[row["itemId"]], roles=roles)
                    if roles[0]:
                        row["primaryRole"] = roles[0]
                    if all(roles):
                        second = uuid4().hex
                        row.update(secondRole=roles[1], secondActionKey=second)
                        self.targets[second] = InventoryTarget(False, row["itemId"], quantities[row["itemId"]],
                                                               player=2, roles=roles)
        if view["equipment"] is not None:
            rows = bag_rows(record["equipsBag"])
            keys = Counter(entity_key(row) for row in rows)
            for row, raw in zip(view["equipment"]["rows"], rows, strict=True):
                entity = entity_key(raw)
                if entity and keys[entity] == 1 and can_sell(raw, user):
                    key = uuid4().hex
                    row["actionKey"] = key
                    target = InventoryTarget(True, row["itemId"], 1, entity, deepcopy(raw))
                    self.targets[key] = target
                    # Only the one-use action key can authorize a sale. Match unchanged
                    # instances between consecutive views without exporting entity IDs.
                    old, token = previous.get(entity, (None, None))
                    row["instanceToken"] = token if old == target else uuid4().hex
                    self.instances[entity] = (target, row["instanceToken"])
        if not view["saleProtected"]:
            issue_crafts(record, view, self.targets)
        return view

    def take(self, key, rid, record):
        target = self.targets.get(key) if self.scope == (rid, record.get("_id")) else None
        if target is not None:
            self.targets.clear()
        return target


def still_available(target, record, user):
    if isinstance(target, (CompanionTarget, PropSale)):
        return target.available(record, user)
    if isinstance(target, west_reward.Purchase):
        return target.available(record, user, sale_protected(user))
    if isinstance(target, (Exchange, Craft, Dismantle)):
        return not sale_protected(user) and target.available(record)
    if isinstance(target, FeatherGroup):
        return (not sale_protected(user) and record.get("featherBag") == target.original
                and bool(feather_candidates(project_feather_bag(record.get("featherBag")))))
    if not target.equipment:
        return (item_roles(record) == target.roles and
                matching_quantity(record, target.item_id) == target.quantity)
    rows = bag_rows(record.get("equipsBag"))
    if rows is None or sale_protected(user):
        return False
    matches = [row for row in rows if entity_key(row) == target.entity]
    return len(matches) == 1 and matches[0] == target.original and can_sell(matches[0], user)


def change_observed(target, record):
    if isinstance(target, (CompanionTarget, PropSale)):
        return target.confirmed(record)
    if isinstance(target, (Exchange, Dismantle)):
        return target.confirmed(record)
    if isinstance(target, FeatherGroup):
        bag = project_feather_bag(record.get("featherBag"))
        if feather_candidates(bag) != []:
            return False
        original = project_feather_bag(target.original)
        return [r for r in original["rows"] if r["qualityCode"] not in FEATHER_GROUP] == bag["rows"]
    if not target.equipment:
        return matching_quantity(record, target.item_id) == target.quantity - 1
    bag = record.get("equipsBag")
    return (project_bag(bag, equipment=True) is not None
            and all(entity_key(row) != target.entity for row in bag_rows(bag)))
