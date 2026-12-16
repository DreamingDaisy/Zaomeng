import unittest
import time,uuid,copy
from unittest.mock import patch
import material_trial as m
from test_official_game_backend import FakeConnection, fixture_entry_version
import official_game_backend as b
from daily_runtime import Context,rejection_reason

class DailyRecordReentryTests(unittest.TestCase):
    def setUp(self):
        FakeConnection.created=[];FakeConnection.scene_id='object-for-slot-2';FakeConnection.reject=None
        self.session=b.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        self.session.connect({'uid':'123','userName':'synthetic','displayName':'测试','token':'SYNTHETIC','userAgent':'test-agent'})
        self.session.select(1)
        self.connection=self.session.connection;self.original=self.connection.request
        def request(route,body):
            if route==b.ROUTE_LEAVE:
                self.connection.calls.append((route,body));return {'code':200}
            return self.original(route,body)
        self.connection.request=request
    def tearDown(self):self.session.disconnect()
    def test_native_phase_reentry_uses_same_socket_and_exact_leave_entry_scene_order(self):
        context=Context(self.session);before=len(self.connection.calls);created=len(FakeConnection.created)
        context.reenter_phase()
        self.assertIs(self.session.connection,self.connection)
        self.assertEqual(len(FakeConnection.created),created)
        self.assertEqual([r for r,_ in self.connection.calls[before:]],[b.ROUTE_LEAVE,b.ROUTE_ENTRY,b.ROUTE_SCENE])
        self.assertEqual(self.connection.calls[before+1][1]['rid'],1)
        self.assertEqual(self.session.selected,1);self.assertTrue(self.session.snapshot()['connected'])
    def test_rejected_leave_does_not_send_entry_or_fallback_to_authentication(self):
        calls=[]
        self.connection.request=lambda r,body:(calls.append(r) or {'code':500})
        with self.assertRaises(b.BackendError):self.session.reenter_daily_phase()
        self.assertEqual(calls,[b.ROUTE_LEAVE]);self.assertTrue(self.session.snapshot()['connected']);self.assertEqual(self.session.selected,1)
    def test_changed_record_identity_is_not_accepted_after_same_connection_entry(self):
        FakeConnection.scene_id='wrong-record'
        with self.assertRaises(b.BackendError):self.session.reenter_daily_phase()
        self.assertFalse(self.session.snapshot()['connected'])
    def test_rejection_diagnostics_classify_without_copying_raw_server_values(self):
        self.assertEqual(rejection_reason({'error':'未通关前置关 abc-private-id'}),'前置关通关条件未满足')
        self.assertEqual(rejection_reason({'error':'secret-account-token'}),'服务器未提供可识别的拒绝原因')
        client,_=b.load_schemas();self.assertEqual(b.RequestCodec(client).encode_body(b.ROUTE_LEAVE,{}),b'{}')
        self.assertIn(b.ROUTE_LEAVE,b.ALLOWED_ROUTES)
    def test_standalone_command_preserves_record_scene_and_special_reward_for_all_six_targets(self):
        original=self.connection.request
        for mid in (2008,2009,2010,2011,2012,2023):
            for non_clear in (True,False):
                resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[dict(id=2007,remaining=5,used=0,limit=5,period='daily',poolId='quota:2007'),dict(id=2023,remaining=1,used=0,limit=1,period='daily',poolId='quota:2023')]}
                self.session.resources=resources;self.session.material_trial=m.MaterialTrial();calls=[]
                def request(route,body):
                    calls.append((route,copy.deepcopy(body)))
                    if route==m.CREATE:return {'code':200,'drops':{'id':int(body['mid']),'copyId':123,'newDrops':[]}}
                    if route==m.SPECIAL_REWARD:return {'code':200,'add':{'items':[{'id':102000015,'count':2}]}}
                    if route in (m.SETTLE,m.FINISH,m.BOSS):return {'code':200}
                    return original(route,body)
                self.connection.request=request;before=len(FakeConnection.created)
                with patch('official_game_backend.project_resources',return_value=resources),patch('material_trial.time.sleep') as sleeps:
                    for target in (2007,mid):
                        rid=str(uuid.uuid4());command=dict(command='material-begin',id=1,runId=rid,mapId=target,doNotClear=non_clear,allowPointCurrency=False)
                        entered=self.session.command(command)
                        self.assertEqual(entered['trial']['status'],'entered',entered)
                        if target==mid:self.session.command(command)
                        result=self.session.command(dict(command='material-settle',id=2,runId=rid))
                        self.assertEqual(result['trial']['status'],'confirmed')
                    sleeps.assert_not_called()
                self.assertEqual(len(FakeConnection.created),before);self.assertIs(self.session.connection,self.connection)
                self.assertEqual([r for r,body in calls],[m.CREATE,m.FINISH,m.SETTLE,m.CREATE]+[m.BOSS]*m.MAP_RULES[mid]['bossNotices']+[m.FINISH,m.SETTLE,m.SPECIAL_REWARD])
                settlements=[body for r,body in calls if r==m.SETTLE]
                self.assertEqual(settlements[0]['completed'],0 if non_clear else 16777217);self.assertNotIn('completed',settlements[1])
                self.assertEqual(result['trial']['drops'][0]['quantity'],2)
