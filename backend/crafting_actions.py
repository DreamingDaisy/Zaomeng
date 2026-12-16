"""Bind a single crafting attempt and its ingredients to one inventory snapshot."""
from collections import Counter, defaultdict
from copy import deepcopy
from dataclasses import dataclass
from pathlib import Path
from uuid import uuid4
import json

from inventory_projection import bag_rows, project_bag, uint
from resource_projection import number

MAKE = "scene.equipHandler.makingItem"
COMPOSE = "scene.equipHandler.composite2"
DISMANTLE = "scene.equipHandler.dismantleEquip"
path = Path(__file__).with_name("crafting-recipes.json")
if not path.is_file():
    path = path.parent.parent / "src/DreamAssistant.Core/Data/crafting-recipes.json"
RECIPES = json.loads(path.read_text(encoding="utf8"))["recipes"]


def items(record):
    bag = project_bag(record.get("itemsBag"), False)
    if bag is None:
        return None
    counts = Counter()
    for row in bag["rows"]:
        counts[row["itemId"]] += row["quantity"]
    return counts


def equipment(record):
    rows = bag_rows(record.get("equipsBag"))
    if rows is None:
        return None
    index = {}
    for row in rows:
        key = row.get("entityId") if isinstance(row, dict) else None
        if not isinstance(key, str) or not key or key in index:
            return None
        index[key] = row
    return index


@dataclass(frozen=True)
class Craft:
    recipe: dict
    variant: dict
    selected: tuple
    gear: dict
    stock: Counter
    souls: int

    def request(self):
        if self.recipe["kind"] == "equipment":
            return MAKE, {"makeId": self.recipe["id"]}
        return COMPOSE, {"itemId": self.recipe["resultItemId"], "material": list(self.selected),
                         "pNum": 1, "useProbabilityItem": 0}

    def available(self, record):
        gear = equipment(record)
        if (gear is None or gear != self.gear or number(record.get("spirit")) != self.souls
                or items(record) != self.stock):
            return False
        cap = uint(record["equipsBag"].get("itemCount"))
        return cap is not None and cap >= len(gear) + (0 if self.selected else 1)

    def result(self, record):
        gear = equipment(record)
        if gear is None or number(record.get("spirit")) != self.souls - self.variant["soulCost"]:
            return None
        fresh = gear.keys() - self.gear.keys()
        if len(fresh) != 1 or self.gear.keys() - gear.keys() != set(self.selected):
            return None
        product, = fresh
        if uint(gear[product].get("id")) != self.recipe["resultItemId"]:
            return None
        expected = self.stock.copy()
        for row in self.variant["requirements"]:
            if row["bag"] == "items":
                expected[row["itemId"]] -= row["quantity"]
        if items(record) != expected:
            return None
        return product


@dataclass(frozen=True)
class Dismantle:
    entity: str
    original: dict

    def request(self):
        return DISMANTLE, {"entityId": self.entity, "type": 0}

    def available(self, record):
        return (equipment(record) or {}).get(self.entity) == self.original

    def confirmed(self, record):
        gear = equipment(record)
        return gear is not None and self.entity not in gear and project_bag(record.get("equipsBag"), True) is not None


def issue_crafts(record, view, targets):
    souls = number(record.get("spirit"))
    gear = equipment(record)
    stock = items(record)
    if gear is None or stock is None or souls is None or view["equipment"] is None:
        return
    cap = view["equipment"]["capacity"]
    if cap is None:
        return
    gear = deepcopy(gear)
    pool = defaultdict(list)
    for (key, raw), row in zip(gear.items(), view["equipment"]["rows"], strict=True):
        if row.get("instanceToken") and row["locked"] is False and row["quantity"] == 1 and row["level"] == 0:
            pool[row["itemId"]].append((key, row["instanceToken"]))
    tickets = {}
    for recipe in RECIPES:
        treasure = recipe["kind"] == "treasure"
        if not treasure and (len(gear) >= cap or not stock[recipe["id"]]):
            continue
        for index, variant in enumerate(recipe["variants"]):
            if variant["soulCost"] > souls or variant.get("probability", 1) != 1:
                continue
            needed = Counter()
            for req in variant["requirements"]:
                needed[req["itemId"]] += req["quantity"]
            if any(q > (len(pool[i]) if treasure else stock[i]) for i, q in needed.items()):
                continue
            chosen = [pair for i, q in needed.items() for pair in pool[i][:q]] if treasure else []
            action = uuid4().hex
            targets[action] = Craft(recipe, variant, tuple(e for e, _ in chosen), gear, stock, souls)
            tickets[f"{recipe['id']}-{index}"] = {"key": action, "tokens": [t for _, t in chosen]}
    view["craftKeys"] = tickets


def mark_product(target, record, view, targets):
    key = target.result(record)
    if key is None or view["equipment"] is None:
        return False
    for raw, row in zip(bag_rows(record["equipsBag"]), view["equipment"]["rows"], strict=True):
        if raw["entityId"] == key:
            row["crafted"] = True
            if target.selected and row.get("instanceToken") and row["locked"] is False:
                action = uuid4().hex
                targets[action] = Dismantle(key, deepcopy(raw))
                row["dismantleKey"] = action
            return True
    return False
