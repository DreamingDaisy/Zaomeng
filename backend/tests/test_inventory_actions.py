import unittest

import official_game_backend as backend
from inventory_actions import SELL_EQUIPMENT, USE_ITEM, DISASSEMBLE_FEATHERS
from test_official_game_backend import FakeConnection, fixture_entry_version


class InventoryActionTests(unittest.TestCase):
    def setUp(self):
        FakeConnection.created = []
        FakeConnection.scene_id = "object-for-slot-2"
        FakeConnection.reject = None
        self.session = backend.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        self.session.connect({"uid": "123", "userName": "synthetic", "displayName": "测试",
                              "token": "TEST-ONLY", "userAgent": "test-agent"})
        self.session.select(1)
        self.players = {}
        self.items = [{"id": 149000001, "count": 2}, {"id": 119310001, "count": 3}]
        self.equipment = [{"id": 200001002, "entityId": "gear-A", "atk": 17},
                          {"id": 200001002, "entityId": "gear-B", "atk": 23}]
        self.protection = 0
        self.feathers = [{"itemId": 691000001}, {"itemId": 692000001}, {"itemId": 693000001}]
        self.sent = []
        self.timeout = False
        self.souls = 10000000
        self.weekly = []
        self.deliver = True
        original = self.session.connection.request

        def receive(route, body):
            if route == backend.ROUTE_LEAVE:
                return {"code": 200}
            if route == "scene.itemHandler.generalShop":
                self.sent.append((route, body))
                if self.timeout:
                    raise backend.RequestTimeout("TimedOut")
                if body["goodsId"] == 45:
                    self.souls -= 5000000
                    product = 105700004
                elif body["goodsId"] in (13008, 13009):
                    product = 197100012
                    currency = next(r for r in self.items if r["id"] == 143200009)
                    currency["count"] -= 30 if body["goodsId"] == 13008 else 45
                    if body["goodsId"] == 13008:
                        self.weekly.append({"itemId": product, "num": 1})
                else:
                    self.fail("Unexpected goods")
                if self.deliver:
                    self.items.append({"id": product, "count": 1})
                return {"code": 200, "goodsId": body["goodsId"], "goodsNum": 1}
            if route in (USE_ITEM, SELL_EQUIPMENT, DISASSEMBLE_FEATHERS):
                self.sent.append((route, body))
                if self.timeout:
                    raise backend.RequestTimeout("TimedOut")
                if route == DISASSEMBLE_FEATHERS:
                    self.feathers.clear()
                elif route == USE_ITEM:
                    self.items[0]["count"] -= 1
                else:
                    if body.get("bagType")==1:
                        self.items[:]=[r for r in self.items if r["id"]!=body["itemId"]]
                        self.souls+=getattr(self,"sale_income",10)
                    else:
                        self.equipment[:] = [row for row in self.equipment if row["entityId"] != body["entityId"]]
                return {"code": 200}
            reply = original(route, body)
            if route == backend.ROUTE_SCENE:
                reply["user"] = {"isPassword": self.protection}
                reply["curRecord"].update(self.players)
                reply["curRecord"].update(spirit=self.souls, weekBuyGoodsNum=self.weekly,
                                          featherBag={"itemCount": 60, "items": self.feathers},
                                          itemsBag={"itemCount": 10, "items": self.items},
                                          equipsBag={"itemCount": 10, "items": self.equipment})
            return reply

        self.session.connection.request = receive

    def tearDown(self):
        self.session.disconnect()

    def read(self):
        return self.session.command({"id": 4, "command": "inventory"})["inventory"]

    def apply(self, key):
        return self.session.command({"id": 5, "command": "inventory-action", "actionKey": key})

    def test_dual_player_item_choice_is_bound_to_one_refresh(self):
        self.players = dict(p1=dict(kindName="悟空",level=35),p2=dict(kindName="唐僧",level=42))
        a,b = self.read()["items"]["rows"]
        self.assertNotIn("secondActionKey",b)
        self.assertEqual((a["primaryRole"],a["secondRole"]),("悟空 Lv.35","唐僧 Lv.42"))
        self.assertNotEqual(a["actionKey"],a["secondActionKey"])
        result=self.apply(a["secondActionKey"])
        self.assertEqual(result["status"],"completed")
        self.assertEqual(self.apply(a["actionKey"])["status"],"stale")
        self.assertEqual(self.sent,[(USE_ITEM,{"itemId":149000001,"pNum":2})])

    def test_prop_sale_distinct_from_use_and_exact_income(self):
        row=self.read()["items"]["rows"][0]
        self.assertEqual(row["salePrice"],5)
        self.assertNotEqual(row["actionKey"],row["saleKey"])
        self.assertEqual(self.apply(row["saleKey"])["status"],"completed")
        self.assertEqual(self.sent,[(SELL_EQUIPMENT,{"bagType":1,"itemId":149000001})])
        self.assertEqual(self.apply(row["saleKey"])["status"],"stale")
        self.assertEqual(len(self.items),1)

    def test_prop_sale_blocked_or_stale(self):
        for bad in ({"lock":1},{"lock":"?"},{"id":143200009},{"id":123},{"entityId":"unclear"}):
            self.items=[{"id":149000001,"count":2,**bad}]
            self.assertNotIn("saleKey",self.read()["items"]["rows"][0])
        self.items=[{"id":149000001,"count":1}]*2
        self.assertNotIn("saleKey",self.read()["items"]["rows"][0])
        self.items=self.items[:1]
        for action in ("count","lock","balance","protected"):
            self.items=[{"id":149000001,"count":2}]
            key=self.read()["items"]["rows"][0]["saleKey"]
            if action=="protected":self.protection=2
            elif action=="balance":self.souls+=1
            else:self.items[0][action]=1
            self.assertEqual(self.apply(key)["status"],"stale")
        self.assertNotIn("saleKey",self.read()["items"]["rows"][0])
        self.assertFalse(self.sent)

    def test_prop_sale_unexpected_credit_never_retries(self):
        self.sale_income=1
        key=self.read()["items"]["rows"][0]["saleKey"]
        self.assertEqual(self.apply(key)["status"],"accepted")
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertEqual(len(self.sent),1)

    def test_role_or_quantity_change_invalidates_second_player(self):
        self.players = dict(p1=dict(kindName="悟空",level=35),p2=dict(kindName="唐僧",level=42))
        key=self.read()["items"]["rows"][0]["secondActionKey"]
        self.players["p2"]["kindName"]="八戒"
        self.assertEqual(self.apply(key)["status"],"stale")
        key=self.read()["items"]["rows"][0]["secondActionKey"]
        self.items[0]["count"]=3
        self.assertEqual(self.apply(key)["status"],"stale")
        self.assertFalse(self.sent)

    def test_unverified_second_player_never_gets_an_action(self):
        for player in [None,{},dict(kindName="悟空",level=False),dict(kindName=" ",level=20)]:
            self.players=dict(p1=dict(kindName="唐僧",level=42),p2=player)
            self.assertNotIn("secondActionKey",self.read()["items"]["rows"][0])

    def test_uses_one_supported_item_and_returns_fresh_inventory(self):
        view = self.read()
        rows = view["items"]["rows"]
        self.assertNotIn("actionKey", rows[1])
        result = self.apply(rows[0]["actionKey"])
        self.assertEqual(self.sent, [(USE_ITEM, {"itemId": 149000001, "pNum": 1})])
        self.assertEqual(result["status"], "completed")
        self.assertEqual(result["inventory"]["items"]["rows"][0]["quantity"], 1)

    def test_shop_soul_two_bundles_require_fresh_keys_and_exact_debits(self):
        key = self.read()["shopKeys"][45]
        first = self.apply(key)
        self.assertEqual(first["status"], "completed")
        self.assertEqual(self.apply(key)["status"], "stale")
        second = self.apply(first["inventory"]["shopKeys"][45])
        self.assertEqual(second["status"], "completed")
        self.assertNotIn(45, second["inventory"]["shopKeys"])
        self.assertEqual(self.souls, 0)
        self.assertEqual([b for _, b in self.sent], [{"goodsId": 45, "type": 0, "num": 1}] * 2)

    def test_shop_two_prices_one_item_different_limits(self):
        self.items.append({"id": 143200009, "count": 80})
        keys = self.read()["shopKeys"]
        result = self.apply(keys[13008])
        self.assertEqual(result["status"], "completed")
        self.assertNotIn(13008, result["inventory"]["shopKeys"])
        self.assertEqual(self.apply(result["inventory"]["shopKeys"][13009])["status"], "completed")
        self.assertEqual(self.items[2]["count"], 5)
        self.assertEqual([b for _, b in self.sent], [{"goodsId": n, "type": 13, "num": 1} for n in (13008, 13009)])

    def test_shop_missing_weekly_record_changed_funds_and_protection(self):
        self.items.append({"id": 143200009, "count": 80})
        self.weekly = None
        keys = self.read()["shopKeys"]
        self.assertNotIn(13008, keys)
        self.souls -= 1
        self.assertEqual(self.apply(keys[45])["status"], "stale")
        key = self.read()["shopKeys"][45]
        self.protection = 2
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertNotIn("shopKeys", self.read())
        self.assertFalse(self.sent)

    def test_shop_missing_delivery_and_timeout_never_replay(self):
        self.deliver = False
        key = self.read()["shopKeys"][45]
        self.assertEqual(self.apply(key)["status"], "accepted")
        self.assertEqual(self.apply(key)["status"], "stale")
        self.timeout = True
        key = self.read()["shopKeys"][45]
        self.assertEqual(self.apply(key)["status"], "uncertain")
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual(len(self.sent), 2)

    def test_shop_expired_or_early_offer_never_issued(self):
        from shop_exchange import OFFERS, quote, stock
        from datetime import datetime, timezone
        self.items.append({"id": 143200001, "count": 200})
        bag = self.read()
        for year in (2019, 2027):
            self.assertIsNone(quote(OFFERS[4101], {}, bag, stock(bag), datetime(year, 1, 1, tzinfo=timezone.utc)))
        self.assertEqual(quote(OFFERS[4101], {}, bag, stock(bag), datetime(2025, 1, 1, tzinfo=timezone.utc)).request()[1],
                         {"goodsId": 4101, "type": 4, "num": 1})

    def test_feathers_confirmed_as_a_group_and_one_use_only(self):
        keys = {r["actionKey"] for r in self.read()["feathers"]["rows"]}
        key, = keys
        result = self.apply(key)
        self.assertEqual(result["status"], "completed")
        self.assertEqual(result["inventory"]["feathers"]["used"], 0)
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual(self.sent, [(DISASSEMBLE_FEATHERS, {"qualitys": [1, 2, 3]})])

    def test_feather_group_rejects_changed_locked_and_unknown(self):
        key = self.read()["feathers"]["rows"][0]["actionKey"]
        self.feathers[0]["lock"] = 1
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertNotIn("actionKey", repr(self.read()["feathers"]))
        self.feathers[0] = {"itemId": 99}
        self.assertNotIn("actionKey", repr(self.read()["feathers"]))
        self.assertFalse(self.sent)

    def test_sells_the_selected_instance_without_exposing_entity_id(self):
        view = self.read()
        rows = view["equipment"]["rows"]
        self.assertNotIn("gear-B", repr(view))
        result = self.apply(rows[1]["actionKey"])
        self.assertEqual(result["status"], "completed")
        self.assertEqual(self.sent, [(SELL_EQUIPMENT, {"itemId": 200001002, "entityId": "gear-B", "bagType": 0})])
        self.assertEqual(result["inventory"]["equipment"]["rows"][0]["attributes"]["atk"], 17)

    def test_stale_or_protected_items_do_not_send_an_operation(self):
        key = self.read()["equipment"]["rows"][1]["actionKey"]
        self.equipment[1]["atk"] = 28
        self.assertEqual(self.apply(key)["status"], "stale")
        key = self.read()["equipment"]["rows"][0]["actionKey"]
        self.protection = 2
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertTrue(self.read()["saleProtected"])
        self.assertNotIn("actionKey", self.read()["equipment"]["rows"][0])
        self.assertEqual(self.sent, [])

    def test_timed_out_mutation_is_never_replayed_by_the_old_key(self):
        key = self.read()["items"]["rows"][0]["actionKey"]
        self.timeout = True
        self.assertEqual(self.apply(key)["status"], "uncertain")
        self.assertEqual(self.apply(key)["status"], "stale")
        self.assertEqual(len(self.sent), 1)

    def test_batch_tracks_identical_equipment_after_reordering(self):
        self.equipment[1]["atk"] = 17
        first, second = self.read()["equipment"]["rows"]
        self.assertNotEqual(first["instanceToken"], second["instanceToken"])
        self.equipment.reverse()
        fresh, = self.apply(first["actionKey"])["inventory"]["equipment"]["rows"]
        self.assertEqual(fresh["instanceToken"], second["instanceToken"])
        self.assertNotEqual(fresh["actionKey"], second["actionKey"])
        self.assertEqual(self.apply(second["actionKey"])["status"], "stale")
        self.assertEqual(self.apply(fresh["actionKey"])["status"], "completed")
        self.assertEqual([body["entityId"] for _, body in self.sent], ["gear-A", "gear-B"])

    def test_changed_or_locked_equipment_loses_batch_identity(self):
        first, second = self.read()["equipment"]["rows"]
        self.equipment[0]["atk"] += 1
        self.equipment[1]["lock"] = 1
        changed, locked = self.read()["equipment"]["rows"]
        self.assertNotEqual(first["instanceToken"], changed["instanceToken"])
        self.assertNotIn("instanceToken", locked)
        self.assertEqual(self.apply(second["actionKey"])["status"], "stale")
        self.assertFalse(self.sent)
