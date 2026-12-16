import copy
import unittest
from unittest.mock import patch
import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import resource_projection as p
import official_game_backend as b
from test_official_game_backend import FakeConnection, fixture_entry_version

class ResourceTests(unittest.TestCase):
    def test_zero_large_balances_and_separate_stamina(self):
        scene={'curRecord':{'spirit':3200000000,'collectPower':125,'sweepEnergy':10},'user':{'gem':0,'vipLevel':0}}
        result=p.project_resources(scene,3,1234)
        self.assertEqual(result['values']['souls'],3200000000)
        self.assertEqual(result['values']['points'],0)
        self.assertEqual(result['values']['stamina'],125)
        self.assertNotEqual(result['values'].get('sweep-stamina'),125)
        self.assertEqual(result['rid'],3)
        self.assertEqual(result['observedAt'],1234)
    def test_missing_invalid_values_are_unknown_not_zero(self):
        for value in (None,True,-1,1.5,float('nan'),float('inf'),'100'):
            result=p.project_resources({'curRecord':{'spirit':value},'user':{'gem':value}},0,1)
            self.assertNotIn('souls',result['values'])
            self.assertNotIn('points',result['values'])
        self.assertEqual(p.project_resources({},0,1)['quotas'],[])
    def test_shared_quota_uses_one_pool_and_tracks_period(self):
        rules={'vipSweepMaximum':{},'quotas':[
            {'id':10,'name':'A','family':'F','limit':5,'period':'daily','sharedIds':[10,11]},
            {'id':11,'name':'B','family':'F','limit':5,'period':'daily','sharedIds':[10,11]}]}
        with patch.object(p,'RULES',rules):
            result=p.project_resources({'curRecord':{'copyHistory':[{'id':10,'num':1},{'id':11,'num':2}]}},1,1)
        self.assertEqual([q['remaining'] for q in result['quotas']],[2,2])
        self.assertEqual(result['quotas'][0]['poolId'],result['quotas'][1]['poolId'])
    def test_unknown_or_duplicate_history_does_not_invent_allowances(self):
        for history in (None,False,[{'id':1,'num':2},{'id':1,'num':3}],[{'id':1,'num':-1}]):
            self.assertEqual(p.project_resources({'curRecord':{'copyHistory':history}},0,1)['quotas'],[])
    def test_config_references_are_distinct_from_observed_zero_usage(self):
        rules={'vipSweepMaximum':{},'quotas':[
            {'id':10,'name':'A','family':'F','limit':5,'period':'daily','sharedIds':[]},
            {'id':11,'name':'B','family':'F','limit':5,'period':'daily','sharedIds':[]}]}
        with patch.object(p,'RULES',rules):
            result=p.project_resources({'curRecord':{'copyHistory':[{'id':10,'num':0}]}},1,1)
        self.assertEqual([q['usageRecorded'] for q in result['quotas']],[True,False])
    def test_rohan_and_spiral_front_counters_and_turn_wheel_own_limit_are_projected(self):
        result=p.project_resources({'curRecord':{'copyHistory':[{'id':6001,'num':1},{'id':2007,'num':2},{'id':2023,'num':1}]}},0,1)
        byid={q['id']:q for q in result['quotas']}
        self.assertEqual(byid[6001]['remaining'],2)
        self.assertEqual(byid[2007]['remaining'],3)
        self.assertEqual(byid[2023]['remaining'],0)
        self.assertNotEqual(byid[2007]['poolId'],byid[2023]['poolId'])
    def test_internal_maps_and_999_never_become_daily_allowances(self):
        result=p.project_resources({'curRecord':{'copyHistory':[]}},1,1)
        excluded={r['id'] for r in p.RULES['quotas'] if r['limit']==999 or not r.get('displayQuota',True)}
        self.assertTrue({2004,2005,2006,2028,2031,2032,2080,2127}.issubset(excluded))
        self.assertFalse(excluded.intersection(q['id'] for q in result['quotas']))
        self.assertFalse(any(q['family']=='主线副本' for q in result['quotas']))
    def test_sync_requires_leave_before_enter_scene_on_same_connector(self):
        class EntryOnlyConnection(FakeConnection):
            scene_allowed=True
            def request(self,route,body=None,timeout=20):
                if route==b.ROUTE_LEAVE:self.scene_allowed=True
                if route==b.ROUTE_SCENE:
                    if not self.scene_allowed:raise AssertionError('enterScene repeated without recordLeave')
                    self.scene_allowed=False
                return super().request(route,body,timeout)
        EntryOnlyConnection.created=[];EntryOnlyConnection.scene_id='object-for-slot-2';EntryOnlyConnection.reject=None
        session=b.OfficialGameSession(EntryOnlyConnection, version_resolver=fixture_entry_version)
        try:
            session.connect({'uid':'123','userName':'synthetic','displayName':'x','token':'synthetic','userAgent':'test'})
            session.select(1);connection=session.connection;created=len(EntryOnlyConnection.created)
            for _ in range(2):
                result=session.read_resources(True)
                self.assertTrue(connection.connected);self.assertIs(session.connection,connection)
                self.assertEqual(len(EntryOnlyConnection.created),created)
                self.assertEqual(result['selectedRid'],1);self.assertEqual(result['resources']['rid'],1)
                self.assertEqual([r for r,_ in connection.calls[-3:]],[b.ROUTE_LEAVE,b.ROUTE_ENTRY,b.ROUTE_SCENE])
        finally:session.disconnect()

    def test_sync_rejects_changed_identity_in_fresh_scene_without_new_auth(self):
        FakeConnection.created=[];FakeConnection.scene_id='object-for-slot-2';FakeConnection.reject=None
        session=b.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        try:
            session.connect({'uid':'123','userName':'synthetic','displayName':'x','token':'synthetic','userAgent':'test'})
            session.select(1);connection=session.connection;created=len(FakeConnection.created)
            FakeConnection.scene_id='different-record'
            with self.assertRaisesRegex(b.BackendError,'SceneIdentityUnverified'):session.read_resources(True)
            self.assertFalse(session.snapshot()['connected']);self.assertIsNone(session.snapshot()['resources'])
            self.assertEqual(len(FakeConnection.created),created)
            self.assertEqual([r for r,_ in connection.calls[-3:]],[b.ROUTE_LEAVE,b.ROUTE_ENTRY,b.ROUTE_SCENE])
        finally:FakeConnection.scene_id='object-for-slot-2';session.disconnect()

    def test_rejected_scene_sync_keeps_authenticated_account_without_auth_retry(self):
        FakeConnection.created=[];FakeConnection.scene_id='object-for-slot-2';FakeConnection.reject=None
        session=b.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        session.connect({'uid':'123','userName':'synthetic','displayName':'x','token':'synthetic','userAgent':'test'})
        session.select(1);connection=session.connection;created=len(FakeConnection.created);FakeConnection.reject=b.ROUTE_SCENE
        try:
            with self.assertRaisesRegex(b.BackendError,'SceneRejected'):session.read_resources(True)
            self.assertTrue(session.snapshot()['connected']);self.assertIsNotNone(session._token)
            self.assertIsNone(session.snapshot()['selectedRid']);self.assertEqual(len(FakeConnection.created),created)
            self.assertEqual([r for r,_ in connection.calls[-3:]],[b.ROUTE_LEAVE,b.ROUTE_ENTRY,b.ROUTE_SCENE])
        finally:FakeConnection.reject=None;session.disconnect()

    def test_session_scope_and_passive_age_are_preserved(self):
        FakeConnection.created=[];FakeConnection.scene_id='object-for-slot-2';FakeConnection.reject=None
        session=b.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        session.connect({'uid':'123','userName':'synthetic','displayName':'x','token':'synthetic','userAgent':'test'})
        with self.assertRaises(b.BackendError): session.read_resources()
        session.select(1)
        first=copy.deepcopy(session.read_resources()['resources'])
        self.assertEqual(session.command({'command':'state'})['resources'],first)
        self.assertEqual(session.read_resources()['resources']['observedAt'],first['observedAt'])
        session.disconnect()
        self.assertIsNone(session.snapshot()['resources'])

    def test_refresh_checks_scene_identity(self):
        FakeConnection.created=[];FakeConnection.scene_id='object-for-slot-2';FakeConnection.reject=None
        session=b.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        session.connect({'uid':'123','userName':'synthetic','displayName':'x','token':'synthetic','userAgent':'test'})
        session.select(1)
        FakeConnection.scene_id='wrong-role'
        with self.assertRaises(b.BackendError): session.read_resources(True)
        self.assertFalse(session.snapshot()['connected'])
        self.assertIsNone(session.snapshot()['resources'])
