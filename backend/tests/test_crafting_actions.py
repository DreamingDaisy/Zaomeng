from collections import Counter
import unittest

import official_game_backend as backend
from crafting_actions import MAKE, COMPOSE, DISMANTLE, RECIPES
from inventory_actions import InventoryActions
from test_official_game_backend import FakeConnection, fixture_entry_version


class CraftChecks(unittest.TestCase):
    def setUp(self):
        FakeConnection.created = []
        FakeConnection.scene_id = "object-for-slot-2"
        FakeConnection.reject = None
        self.session = backend.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        self.session.connect({"uid": "123", "userName": "synthetic", "displayName": "测试",
                              "token": "TEST-ONLY", "userAgent": "test-agent"})
        self.session.select(1)
        self.gear = [{"id": 231001002, "entityId": "old", "atk": 999}]
        self.items = [{"id": i, "count": n} for i, n in [(119310001, 2), (102000001, 80), (104000001, 80)]]
        self.souls = 10000
        self.calls = []
        self.mode = ""
        self.addCleanup(self.session.disconnect)
        original = self.session.connection.request

        def receive(route, body):
            if route == backend.ROUTE_SCENE:
                return {"code": 200, "user": {"isPassword": 0, "gem": 11},
                        "curRecord": {"_id": FakeConnection.scene_id, "spirit": self.souls,
                                      "itemsBag": {"itemCount": 40, "items": self.items},
                                      "equipsBag": {"itemCount": 30, "items": self.gear}}}
            if route not in (MAKE, COMPOSE, DISMANTLE):
                return original(route, body)
            self.calls.append((route, body))
            if self.mode == "timeout":
                raise backend.RequestTimeout("timeout")
            if route == MAKE:
                self.souls -= 2000 if self.mode != "wrong-cost" else 2001
                for row, count in zip(self.items, (1, 40, 40)):
                    row["count"] -= count
                self.items = [r for r in self.items if r["count"]]
                self.gear.insert(0, {"id": 231001002, "entityId": f"new-{len(self.calls)}", "atk": 19})
                if self.mode == "ambiguous":
                    self.gear.append({"id": 231001002, "entityId": "extra"})
            elif route == COMPOSE:
                self.souls -= 100
                self.gear = [r for r in self.gear if r["entityId"] not in body["material"]]
                self.gear.append({"id": 419000001, "entityId": "new-magic", "growthRate": 1.3, "fiveElements": "1,3"})
            else:
                self.gear = [r for r in self.gear if r["entityId"] != body["entityId"]]
            return {"code": 200}
        self.session.connection.request = receive

    def read(self):
        return self.session.command({"id": 4, "command": "inventory"})["inventory"]

    def apply(self, key):
        return self.session.command({"id": 5, "command": "inventory-action", "actionKey": key})

    def test_catalog_issues_all_534_variants_with_exact_materials(self):
        count = 0
        for recipe in RECIPES:
            for index, variant in enumerate(recipe["variants"]):
                props, gear = Counter(), []
                for r in variant["requirements"]:
                    if r["bag"] == "items":
                        props[r["itemId"]] += r["quantity"]
                    else:
                        gear.extend({"id": r["itemId"], "entityId": f"g{len(gear)}", "level": 0} for _ in range(r["quantity"]))
                record = {"spirit": variant["soulCost"], "itemsBag": {"items": [{"id": k, "count": v} for k,v in props.items()]},
                          "equipsBag": {"itemCount": 20, "items": gear}}
                actions = InventoryActions()
                bag = actions.snapshot(1, record, {"isPassword": 0})
                key = bag["craftKeys"][f"{recipe['id']}-{index}"]["key"]
                target = actions.take(key, 1, record)
                self.assertTrue(target.available(record))
                self.assertEqual(target.selected, tuple(r["entityId"] for r in gear))
                count += 1
        self.assertEqual(count, 534)

    def test_scroll_craft_identifies_only_the_new_item_and_rotates_key(self):
        key = self.read()["craftKeys"]["119310001-0"]["key"]
        first = self.apply(key)
        self.assertEqual(first["status"], "completed")
        self.assertEqual(self.calls, [(MAKE, {"makeId": 119310001})])
        self.assertEqual([r["attributes"]["atk"] for r in first["inventory"]["equipment"]["rows"] if r.get("crafted")], [19])
        self.assertEqual(self.apply(key)["status"], "stale")
        second = self.apply(first["inventory"]["craftKeys"]["119310001-0"]["key"])
        self.assertEqual(second["status"], "completed")
        self.assertNotIn("119310001-0", second["inventory"]["craftKeys"])

    def test_compose_exact_unlocked_instances_then_dismantle_only_new_product(self):
        self.gear += [{"id": 210001001, "entityId": "locked", "lock": 1}, {"id": 210001001, "entityId": "leveled", "level": 4}]
        self.gear += [{"id": i, "entityId": "part"+str(j), "level": 0} for j,i in enumerate((210001001,211001001,215000001))]
        view = self.read()
        self.assertNotIn("part0", repr(view))
        result = self.apply(view["craftKeys"]["419000001-0"]["key"])
        self.assertEqual(result["status"], "completed")
        self.assertEqual(self.calls, [(COMPOSE, {"itemId": 419000001, "material": ["part0","part1","part2"],
                                                 "pNum": 1, "useProbabilityItem": 0})])
        product, = [r for r in result["inventory"]["equipment"]["rows"] if "dismantleKey" in r]
        self.assertEqual(product["fiveElements"], [1,3])
        self.assertEqual(self.apply(product["dismantleKey"])["status"], "completed")
        self.assertEqual(self.calls[-1], (DISMANTLE, {"entityId": "new-magic", "type": 0}))
        self.assertEqual([r["entityId"] for r in self.gear], ["old","locked","leveled"])

    def test_changed_inventory_and_timeout_stop_without_replay(self):
        key = self.read()["craftKeys"]["119310001-0"]["key"]
        self.items[1]["count"] -= 1
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertFalse(self.calls)
        self.mode = "timeout"
        key = self.read()["craftKeys"]["119310001-0"]["key"]
        self.assertEqual(self.apply(key)["status"], "uncertain")
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual(len(self.calls), 1)

    def test_multiple_new_outputs_or_wrong_cost_never_marked(self):
        for mode in ("ambiguous", "wrong-cost"):
            self.mode = mode
            reply = self.apply(self.read()["craftKeys"]["119310001-0"]["key"])
            self.assertEqual(reply["status"], "accepted")
            self.assertFalse(any(r.get("crafted") for r in reply["inventory"]["equipment"]["rows"]))
