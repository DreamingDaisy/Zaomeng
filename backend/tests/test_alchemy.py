from copy import deepcopy
import unittest
from unittest.mock import patch

import alchemy as a
import official_game_backend as backend
from test_official_game_backend import FakeConnection, fixture_entry_version


class AlchemyTests(unittest.TestCase):
    def setUp(self):
        self.game = a.AlchemySession()
        self.record = {"_id": "fixture", "jiuZhuanAct": {"count": 0}}
        self.current = {"ballPool": [[0]*6 for _ in range(7)], "ut": 300000, "nextId": 1,
                        "jingDanNum": 0, "isTest": 0}
        self.reply = {"code": 200, "jiuZhuanAct": {"curEliminate": self.current}, "score": 0}
        self.calls = []

    def send(self, route, body):
        self.calls.append((route, body))
        return deepcopy(self.reply)

    def play(self, op, pos=None):
        return self.game.play(self.record, op, pos, self.send)

    def test_free_guard_for_unknown_paid_or_existing_game(self):
        for value in (None, {}, {"count": 1}, {"count": -1}, {"count": False}):
            self.record["jiuZhuanAct"] = value
            self.assertEqual(self.play("free")["status"], "no-free")
        self.record["jiuZhuanAct"] = {"count":0, "curEliminate": self.current}
        self.assertEqual(self.play("free")["status"], "resume-required")
        self.assertEqual(self.play("practice")["status"], "resume-required")
        self.assertFalse(self.calls)

    def test_place_clean_and_collect_only_confirmed_reward(self):
        self.current["ballPool"][3][2] = -1
        self.current["ballPool"][1][2] = 3
        self.assertEqual(self.play("free")["water"], 3)
        for bad in (0, 1, 8, 35, -1, 42, None, True):
            self.assertEqual(self.play("move", bad)["status"], "illegal")
        self.current["ballPool"][3][2] = 0
        self.current["jingDanNum"] = 1
        self.assertEqual(self.play("move", 20)["water"], 2)
        self.current["ballPool"][3][2] = 2
        self.assertEqual(self.play("move", 20)["cells"][20], 2)
        self.reply.update(isEnd=1, reward={"id":105200006,"count":28}, score=5100)
        end = self.play("finish")
        self.assertEqual((end["status"],end["score"],end["reward"]), ("ended",5100,28))
        self.assertEqual(self.play("finish")["status"], "no-game")
        self.assertEqual(self.calls, [(a.START, {}), (a.STEP,{"pos":{"x":2,"y":3}}),
                                      (a.STEP,{"pos":{"x":2,"y":3}}), (a.STEP,{})])

    def test_practice_no_reward_and_expiry_sends_no_position(self):
        self.current["isTest"] = 1
        with patch.object(a, "monotonic", return_value=10):
            self.assertEqual(self.play("practice")["status"], "playing")
        self.reply.update(isEnd=True, reward={"id":105200006,"count":40})
        with patch.object(a, "monotonic", return_value=320):
            self.assertIsNone(self.play("move", 14)["reward"])
        self.assertEqual(self.calls, [(a.START, {"isTest":1}), (a.STEP,{})])

    def test_resume_does_not_deduct_an_entry_and_never_crosses_saves(self):
        self.record["jiuZhuanAct"] = {"count":1, "curEliminate":self.current}
        self.reply = {"code":200, "ut":51700}
        self.assertEqual(self.play("resume")["remainingMs"],51700)
        self.record["_id"] = "new"
        self.assertEqual(self.play("move", 14)["status"], "no-game")
        self.assertEqual(self.calls, [(a.SYNC,{})])

    def test_resume_never_uses_an_unrelated_record_score(self):
        self.record.update(score=45000,jiuZhuanAct={"count":1,"curEliminate":self.current})
        self.reply={"code":200,"ut":25000}
        result=self.play("resume")
        self.assertEqual((result["score"],result["scoreKnown"]),(0,False))
        self.current["score"]=3700
        self.assertEqual(self.play("resume")["score"],3700)
        self.reply.update(score=5500)
        self.assertEqual(self.play("resume")["score"],5500)
        self.assertEqual(self.calls,[(a.SYNC,{})]*3)

    def test_count_resume_and_unknown_entry_flags(self):
        for activity,status in [(None,"unknown"),({"count":False},"unknown"),({"count":0},"free"),
                                ({"count":1},"used"),({"count":1,"curEliminate":self.current},"resume"),
                                ({"count":0,"curEliminate":{"isTest":"0"}},"unknown")]:
            self.record["jiuZhuanAct"]=activity
            self.assertEqual(a.entry_status(self.record),status)
        self.assertEqual(self.play("free")["status"],"unknown")
        self.assertFalse(self.calls)

    def test_countdown_cannot_reset_from_stale_turn_and_records_reward_baseline(self):
        self.record["itemsBag"]={"items":[{"id":105200006,"count":5},{"id":105200006,"count":7}]}
        with patch.object(a,"monotonic",return_value=100):
            start=self.play("free")
            self.assertEqual(start["rewardBefore"],12)
        with patch.object(a,"monotonic",return_value=110):
            self.assertEqual(self.play("move",14)["remainingMs"],290000)
        with patch.object(a,"monotonic",return_value=401):
            self.reply.update(isEnd=1,score=10200,reward={"id":105200006,"count":32})
            result=self.play("move",14)
            self.assertEqual((result["status"],result["reward"]),("ended",32))
            self.assertEqual(self.calls[-1],(a.STEP,{}))

    def test_unknown_end_state_does_not_continue(self):
        self.reply["isEnd"]="false"
        self.assertEqual(self.play("free")["status"],"unknown")
        self.assertIsNone(self.game.active)

    def test_invalid_reply_no_automatic_retry(self):
        self.play("free")
        self.current["ballPool"].pop()
        self.assertEqual(self.play("move", 14)["status"],"unknown")
        self.assertEqual(self.play("move", 14)["status"],"no-game")
        self.assertEqual(len(self.calls),2)

    def test_timeout_invalidates_turn(self):
        self.play("free")
        def timeout(route, body):
            raise TimeoutError()
        with self.assertRaises(TimeoutError):
            self.game.play(self.record, "move", 14, timeout)
        self.assertEqual(self.play("move", 14)["status"],"no-game")

    def test_worker_reads_selected_scene_before_start(self):
        FakeConnection.created = []
        FakeConnection.scene_id = "object-for-slot-2"
        FakeConnection.reject = None
        session = backend.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        self.addCleanup(session.disconnect)
        session.connect({"uid":"123","userName":"synthetic","displayName":"测试","token":"TEST-ONLY","userAgent":"test-agent"})
        session.select(1)
        original = session.connection.request
        def receive(route, body):
            if route in (a.START,a.STEP,a.SYNC):
                return self.send(route, body)
            reply = original(route, body)
            if route == backend.ROUTE_SCENE:
                reply["curRecord"]["jiuZhuanAct"] = {"count":0}
            return reply
        session.connection.request = receive
        view=session.command({"id":3,"command":"inventory"})["inventory"]
        self.assertEqual(view["alchemyEntry"],"free")
        self.assertFalse(self.calls)
        command = {"id":4,"command":"alchemy","operation":"free"}
        with self.assertRaises(backend.BackendError):
            session.command(dict(command, ticket=300))
        self.assertEqual(session.command(command)["status"],"playing")
        self.assertEqual(self.calls, [(a.START,{})])
        session.disconnect()
        self.assertIsNone(session.alchemy.active)
