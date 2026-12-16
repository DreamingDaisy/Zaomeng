import unittest
from unittest.mock import patch
import official_game_backend as b
import west_reward as west
from test_official_game_backend import FakeConnection, fixture_entry_version


class WestTests(unittest.TestCase):
    def setUp(self):
        FakeConnection.created = []
        FakeConnection.scene_id = "object-for-slot-2"
        FakeConnection.reject = None
        self.session = b.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        self.addCleanup(self.session.disconnect)
        self.session.connect({"uid":"123", "userName":"synthetic", "displayName":"测试",
                              "token":"TEST-ONLY","userAgent":"test-agent"})
        self.session.select(1)
        self.points = 900
        self.used = 1
        self.level = 80
        self.passed = 1
        self.space = 3
        self.protection = 0
        self.calls = []
        self.key = FakeConnection.scene_id + "_DungeonTreasure_2127"
        self.mode = ""
        original = self.session.connection.request

        def receive(route, body):
            if route == b.ROUTE_SCENE:
                return {"code":200, "user":{"gem":self.points, "isPassword":self.protection},
                        "curRecord":{"_id": FakeConnection.scene_id, "p1":{"level":self.level},
                                     "copyHistory":[{"id":46, "num":self.passed}],
                                     "itemsBag":{"itemCount":self.space, "items":[]},
                                     "everyWeekSetting":{self.key:self.used}}}
            if route != west.BUY:
                return original(route, body)
            self.calls.append(body)
            if self.mode == "timeout":
                raise b.RequestTimeout("timeout")
            if self.mode == "reject":
                return {"code":500}
            self.points -= 300 if self.mode == "wrong-price" else 400
            if self.mode != "no-credit":
                self.used = 0
            return {"code":200, "gem":self.points if self.mode!="conflict" else 0,
                    "everyWeekSetting":{self.key:self.used}}
        self.session.connection.request = receive

    def read(self):
        return self.session.command({"id":4,"command":"inventory"})["inventory"]["westReward"]

    def buy(self, key, amount=400):
        return self.session.command({"id":5,"command":"west-reward","confirmedPoints":amount,"actionKey":key})

    def test_single_charge_and_credit_exactly_once(self):
        quote = self.read()
        self.assertEqual((quote["remaining"],quote["price"],quote["points"]), (0,400,900))
        self.assertNotIn(FakeConnection.scene_id,repr(quote))
        result = self.buy(quote["key"])
        self.assertEqual(result["status"], "completed")
        fresh = result["inventory"]["westReward"]
        self.assertEqual((fresh["remaining"],fresh["points"]),(1,500))
        self.assertNotIn("key",fresh)
        self.assertEqual(self.buy(quote["key"])["status"],"stale")
        self.assertEqual(self.calls,[{"id":2127}])

    def test_no_implicit_charge_or_wrong_amount(self):
        key = self.read()["key"]
        for invalid in (300,401,400.0,True):
            with self.assertRaises(b.BackendError):
                self.buy(key, invalid)
        self.assertEqual(self.session.command({"id":9,"command":"inventory-action","actionKey":key})["status"],"stale")
        self.assertFalse(self.calls)

    def test_eligibility_rechecked_before_spending(self):
        for field, bad in [("protection",2),("points",399),("used",None),("used",0),("used",2),
                           ("space",2),("level",79),("passed",0)]:
            saved = getattr(self,field)
            quote = self.read()
            setattr(self,field,bad)
            self.assertEqual(self.buy(quote["key"])["status"],"stale")
            self.assertNotIn("key",self.read())
            setattr(self,field,saved)
        quote = self.read()
        self.points += 1
        self.assertEqual(self.buy(quote["key"])["status"],"stale")
        self.assertFalse(self.calls)

    def test_expired_confirmation(self):
        with patch.object(west.time,"monotonic",return_value=1):
            key = self.read()["key"]
        with patch.object(west.time,"monotonic",return_value=62):
            self.assertEqual(self.buy(key)["status"],"stale")
        self.assertFalse(self.calls)

    def test_rejected_or_unconfirmed_never_replayed(self):
        for mode,status in [("reject","rejected"),("timeout","uncertain"),("no-credit","accepted"),
                            ("wrong-price","accepted"),("conflict","accepted")]:
            self.mode = mode
            self.points, self.used = 900,1
            key = self.read()["key"]
            self.assertEqual(self.buy(key)["status"],status)
            self.assertEqual(self.buy(key)["status"],"stale")
        self.assertEqual(len(self.calls),5)

    def test_only_current_weekly_projection_retained(self):
        record = {"_id": FakeConnection.scene_id}
        cache = west.WeeklyObservation(record["_id"])
        cache.accept({"everyWeekSetting":{"elsewhere_DungeonTreasure_2127":1}})
        self.assertIsNone(west.weekly_used(cache.merge(record,0)))
        cache.accept({"everyWeekSetting":{self.key:1, "other":99}})
        result = cache.merge(record,0)
        self.assertEqual(west.weekly_used(result),1)
        self.assertNotIn("other",repr(result))
        self.assertIsNone(west.weekly_used(cache.merge({"_id":"another"},0)))
        self.assertIsNone(west.weekly_used(record))
