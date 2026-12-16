import copy,json,sys,unittest,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
from daily_tasks import DailyTasks,FLOWS,rewards
import official_game_backend as b

def request(flow='grid-dice',step=0,execution=None):
    return dict(id=1,command='daily-step',workflow=flow,step=step,executionId=execution or str(uuid.uuid4()),runId=str(uuid.uuid4()))

class DailyTests(unittest.TestCase):
    def test_all_seven_bindings_and_exact_original_payloads(self):
        self.assertEqual(sum(len(f['bindings']) for f in FLOWS.values()),7)
        expected={'time-gift':('scene.playerThirdHandler.timeGift',{'isGem':0}),
          'vip-daily':('scene.vipHandler.getDailyReward',{}),
          'weekend-buff':('scene.playerHandler.rewardGiftByFree',dict(type=19,pNum=1,activeId=451,cdkey='')),
          'grid-dice':('scene.holidayHandler.getGridActiveItemNew',{'isAll':0})}
        for key,(route,body) in expected.items():
            with self.subTest(key=key):
                calls=[];result=DailyTasks().execute(request(key),lambda r,p:(calls.append((r,p)) or {'code':200}))
                self.assertEqual(calls,[(route,body)]);self.assertEqual(result['status'],'confirmed')
        self.assertEqual((Path(__file__).resolve().parents[2] / 'backend/daily-workflows.json').read_bytes(),(Path(__file__).resolve().parents[2] / 'src/DreamAssistant.Core/Data/daily-workflows.json').read_bytes())

    def test_both_liveness_orders_keep_source_difference(self):
        for key,ids in [('liveness-recipe',list(range(1,16))),('liveness-shortcut',list(range(1,16))+[17,16])]:
            calls=[];worker=DailyTasks();execution=str(uuid.uuid4())
            for i in range(len(FLOWS[key]['steps'])):worker.execute(request(key,i,execution),lambda r,p:(calls.append((r,p)) or {'code':200}))
            self.assertEqual([p['id'] for r,p in calls if r.endswith('getLivenessPoint')],ids)
            self.assertEqual([p['id'] for r,p in calls if r.endswith('getReward')],[30,60,90,120,150,450,1050])
            self.assertTrue(all(p['type']==(1 if r.endswith('getReward') and p['id']>300 else 0) for r,p in calls))

    def test_duplicate_rpc_and_cached_reply_are_not_mutable(self):
        worker=DailyTasks();r=request();calls=[]
        def send(*args):calls.append(args);return {'code':200,'itemId':102000015,'itemNum':3}
        first=worker.execute(r,send);first['rewards'][0]['quantity']=999
        self.assertEqual(worker.execute(r,send)['rewards'][0]['quantity'],3);self.assertEqual(len(calls),1)
        with self.assertRaises(ValueError):worker.execute({**r,'workflow':'time-gift'},send)

    def test_same_execution_cannot_restart_with_new_request_id(self):
        worker=DailyTasks();r=request();worker.execute(r,lambda *_:{'code':200})
        with self.assertRaises(ValueError):worker.execute({**r,'runId':str(uuid.uuid4())},lambda *_:self.fail('replayed'))

    def test_unknown_reply_stops_and_caches_without_replay(self):
        for raw in [None,{}, {'code':True},{'code':'200'},{'code':-1}]:
            worker=DailyTasks();r=request();calls=[]
            self.assertEqual(worker.execute(r,lambda *args:(calls.append(args) or raw))['status'],'uncertain')
            self.assertEqual(worker.execute(r,lambda *_:self.fail('replay'))['status'],'uncertain')
            with self.assertRaises(ValueError):worker.execute(request('vip-daily'),lambda *_:self.fail('continued'))
            self.assertEqual(len(calls),1)

    def test_lost_response_stays_uncertain(self):
        worker=DailyTasks();r=request()
        def lost(*_):raise TimeoutError()
        self.assertEqual(worker.execute(r,lost)['status'],'uncertain')
        self.assertEqual(worker.execute(r,lambda *_:self.fail('replayed'))['status'],'uncertain')

    def test_explicit_rejection_can_continue_but_is_not_success(self):
        worker=DailyTasks();eid=str(uuid.uuid4());raw={'code':500,'error':'private server text','items':[{'id':1,'count':999}]}
        result=worker.execute(request('liveness-recipe',0,eid),lambda *_:raw)
        self.assertEqual(result['status'],'rejected');self.assertEqual(result['code'],500);self.assertIsNone(result['rewards']);self.assertNotIn('error',result)
        self.assertEqual(worker.execute(request('liveness-recipe',1,eid),lambda *_:{'code':200})['status'],'confirmed')

    def test_order_and_arbitrary_route_or_payment_fields_rejected_before_send(self):
        for changed in [dict(step=1),dict(step=True),dict(workflow='unknown'),dict(route='scene.any'),dict(body={}),dict(allowPointCurrency=True),dict(runId='invalid')]:
            with self.assertRaises((ValueError,TypeError)):DailyTasks().execute({**request(),**changed},lambda *_:self.fail('sent'))

    def test_reward_projection_known_unknown_and_final_totals(self):
        self.assertEqual(rewards({'itemId':102000015,'itemNum':2},'dice')[0]['quantity'],2)
        rows=rewards({'items':[{'id':102000015,'count':2},{'id':102000015,'count':3}],'gem':999,'totalSpirit':12345},'reward')
        self.assertEqual(rows[0]['quantity'],5)
        self.assertEqual(rewards({'items':[]},'reward'),[])
        for raw in [{},{'items':None},{'items':[{'id':1,'count':True}]},{'items':[{'id':1,'count':10001}]},{'items':[],'addItems':[{'id':1,'count':100}]}]:self.assertIsNone(rewards(raw,'reward'))
        self.assertIsNone(rewards({'items':[],'equips':[{'id':1}]},'reward'))

    def test_fixed_route_allowlist_and_actual_codec(self):
        client,_=b.load_schemas();codec=b.RequestCodec(client)
        for flow in FLOWS.values():
            for step in flow['steps']:
                self.assertIn(step['route'],b.ALLOWED_ROUTES)
                encoded=codec.encode_body(step['route'],step['body'])
                if step['route'] not in client: self.assertEqual(json.loads(encoded),step['body'])
        self.assertNotIn('scene.playerHandler.buyItem',b.ALLOWED_ROUTES)
        self.assertIn('scene.playerFourthHandler.petTrainReward',b.ALLOWED_ROUTES)
        self.assertIn('scene.copyHandler.getGuCangRewards',b.ALLOWED_ROUTES)

    def test_session_guards_selected_save_and_active_dungeon(self):
        session=b.OfficialGameSession()
        with self.assertRaises(b.BackendError):session.command(request())
        session.material_trial.status='entered'
        with self.assertRaises(b.BackendError):session.command(request())
        session.daily_tasks.uncertain=True
        with self.assertRaises(b.BackendError):session.command({'command':'material-begin'})
        session.disconnect();self.assertFalse(session.daily_tasks.uncertain)

    def test_bound_cache_limits_and_no_raw_identity_output(self):
        worker=DailyTasks();r=request();raw={'code':200,'items':[],'token':'secret','user':{'uid':123}}
        result=worker.execute(r,lambda *_:raw)
        self.assertEqual(set(result),{'runId','workflow','step','status','code','rewards'})
        self.assertNotIn('secret',json.dumps(result))
        worker.cache={str(i):((),{}) for i in range(10000)}
        with self.assertRaises(ValueError):worker.execute(request(),lambda *_:self.fail('sent'))
