import copy,sys,time,unittest,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import material_trial as m
import point_costs as c
import resource_projection as p

def resources(history=None,balance=2000):
    return p.project_resources({'curRecord':{'copyHistory':history or []},'user':{'gem':balance}},1,int(time.time()*1000))
def req(mid,expected=0,budget=1000,enabled=True):
    value={'command':'material-begin','id':1,'runId':str(uuid.uuid4()),'mapId':mid,'doNotClear':True,'allowPointCurrency':enabled,'pointBudget':budget,'expectedPointCost':expected}
    entrance=next((e for e in m.SPECIAL_ENTRANCES.values() if mid in e['phases']),None)
    if entrance:value['entranceId']=entrance['controlId']
    return value
def peer(calls,balance=2000,cost=200,omit_wallet=False,fail=None,delta=None):
    wallet=balance
    def send(route,body):
        nonlocal wallet
        calls.append((route,copy.deepcopy(body)))
        if route==fail:raise TimeoutError('synthetic')
        if route==m.CREATE:
            wallet-=(cost if delta is None else delta) if body['costGem'] else 0
            value={'code':200,'drops':{'id':body['mid'],'copyId':7,'newDrops':[{'monsterId':2,'index':0,'item':{'102000015':['a'],'143100005':['recipe']}}]}}
            if not omit_wallet:value['gem']=wallet
            return value
        if route==m.SETTLE:return {'code':200,'add':{'newEquips':[]}}
        if route=='scene.holidayHandler.getPanTaoActInfo':return {'code':200,'panTaoAct':{'event':['2140;2141' if cost==200 else '2174;2175']}}
        if route==m.SPECIAL_REWARD:return {'code':200,'add':{'items':[]}}
        return {'code':200,'items':[]}
    return send

class PointExecutionTests(unittest.TestCase):
    def test_all_79_verified_prices_paid_route_and_actual_wallet_difference(self):
        self.assertEqual(len(c.RULES),79)
        for mid,price in c.RULES.items():
            calls=[];trial=m.MaterialTrial();send=peer(calls,cost=price['cost'])
            if m.MAP_RULES[mid].get('dynamicActivity'):
                pair='2140;2141' if mid<2174 else '2174;2175'
                trial.resolve_activity({'entranceId':371149055,'variant':'normal' if mid%2==0 else 'nightmare'},lambda *_:{'code':200,'panTaoAct':{'event':[pair]}})
            data=resources([{'id':mid,'num':price['limit']}]);r=req(mid,price['cost'])
            entered=trial.begin(r,send,data)
            self.assertEqual(entered['status'],'entered',mid);self.assertEqual(entered['pointStatus'],'confirmed');self.assertEqual(entered['pointsSpent'],price['cost'])
            self.assertEqual(calls[0],(m.CREATE,{'mid':mid,'costGem':1}))
            self.assertEqual(data['values']['points'],2000-price['cost'])
            settled=trial.settle(r['runId'],send);self.assertEqual(settled['status'],'confirmed',mid)
            self.assertEqual(settled['pointsSpent'],price['cost']);self.assertEqual({d['itemId']:d['quantity'] for d in settled['drops']},{102000015:1,143100005:1})
            trial.begin(r,lambda *_:self.fail('repeated charge'),data);trial.settle(r['runId'],lambda *_:self.fail('repeated settlement'))

    def test_enable_does_not_spend_before_free_shared_quota_exhaustion(self):
        for mid in (2083,2068,6021,90001,2166):
            calls=[];trial=m.MaterialTrial();data=resources();r=req(mid,0,budget=0);send=peer(calls)
            entered=trial.begin(r,send,data)
            self.assertEqual(entered['status'],'entered');self.assertEqual(entered['pointsSpent'],0);self.assertEqual(entered['pointStatus'],'free')
            self.assertEqual(calls[0][1]['costGem'],0)

    def test_shared_pool_usage_selects_paid_branch_for_other_map(self):
        calls=[];trial=m.MaterialTrial();r=req(2084,100)
        result=trial.begin(r,peer(calls,cost=100),resources([{'id':2083,'num':3}]))
        self.assertEqual(result['pointsSpent'],100);self.assertEqual(calls[0][1],{'mid':2084,'costGem':1})

    def test_switch_budget_balance_quote_and_resource_limits_block_before_any_rpc(self):
        base=resources([{'id':2083,'num':3}]);cases=[(req(2083,0,enabled=False),base,'QuotaExhausted'),(req(2083,100,budget=99),base,'PointBudgetExceeded'),(req(2083,100),resources([{'id':2083,'num':3}],99),'InsufficientPoints'),(req(2083,200),base,'PointQuoteChanged'),(req(2083,0),base,'PointQuoteChanged'),(req(2083,100),base|{'observedAt':0},'ResourceUnverified'),(req(2083,100),resources([{'id':2083,'num':3}],None),'ResourceUnverified')]
        for request,data,error in cases:
            result=m.MaterialTrial().begin(request,lambda *_:self.fail('blocked request reached server'),data)
            self.assertEqual(result['status'],'rejected');self.assertEqual(result['error'],error);self.assertEqual(result['pointsSpent'],0)

    def test_incorrect_or_missing_quota_never_enables_points(self):
        for data in (resources()|{'quotas':[]},resources()|{'quotas':[{'id':2083,'poolId':'wrong','limit':3,'period':'daily','used':3,'remaining':0}]}):
            self.assertEqual(m.MaterialTrial().begin(req(2083,100),lambda *_:self.fail('unknown quota'),data)['error'],'ResourceUnverified')

    def test_ticket_without_explicit_repeat_flag_is_not_permission_to_pay(self):
        for mid,quota,limit in [(2034,2034,1),(6002,6001,3),(2001,2001,3)]:
            data=resources([{'id':quota,'num':limit}]);result=m.MaterialTrial().begin(req(mid,0),lambda *_:self.fail('unsupported paid entry'),data)
            self.assertEqual(result['error'],'QuotaExhausted')

    def test_no_point_for_stamina_conversion_or_sweep(self):
        data=resources();data['values']['stamina']=0
        self.assertEqual(m.MaterialTrial().begin(req(300,0),lambda *_:self.fail('paid stamina substitution'),data)['error'],'InsufficientStamina')
        r=req(60,100);self.assertEqual(m.MaterialTrial().begin(r,lambda *_:self.fail('unsupported fee'),resources())['error'],'PointQuoteChanged')
        with self.assertRaises(ValueError):m.MaterialTrial().begin(req(0),lambda *_:self.fail('unsupported challenge payment'),resources())

    def test_paid_entry_wallet_zero_is_valid_and_missing_is_unknown(self):
        for missing in (False,True):
            calls=[];trial=m.MaterialTrial();data=resources([{'id':2083,'num':3}],100);r=req(2083,100);send=peer(calls,balance=100,cost=100,omit_wallet=missing)
            entered=trial.begin(r,send,data);self.assertEqual(entered['status'],'entered')
            self.assertEqual(entered['pointsSpent'],None if missing else 100);self.assertEqual(entered['pointStatus'],'unknown' if missing else 'confirmed')
            settled=trial.settle(r['runId'],send);self.assertEqual(settled['status'],'confirmed');self.assertEqual(settled['pointStatus'],entered['pointStatus'])

    def test_changed_fee_is_actual_difference_not_expected_and_round_can_settle_once(self):
        for actual in (50,300):
            calls=[];trial=m.MaterialTrial();r=req(2083,100);send=peer(calls,cost=100,delta=actual)
            entered=trial.begin(r,send,resources([{'id':2083,'num':3}]));self.assertEqual(entered['pointsSpent'],actual);self.assertEqual(entered['pointStatus'],'mismatch')
            result=trial.settle(r['runId'],send);self.assertEqual(result['status'],'confirmed');self.assertEqual(result['pointsSpent'],actual)
            trial.settle(r['runId'],lambda *_:self.fail('replayed'))

    def test_zero_actual_charge_and_bad_wallet_forms(self):
        self.assertEqual(c.observe_charge({'gem':2000},2000,100),(0,'confirmed',2000))
        for bad in (-1,True,'1900',None,2000.5):self.assertEqual(c.observe_charge({'gem':bad},2000,100)[1],'unknown')
        self.assertEqual(c.observe_charge({'gem':2100},2000,100)[1],'unknown')

    def test_lost_create_reply_leaves_unknown_fee_without_replay(self):
        trial=m.MaterialTrial();r=req(2083,100);calls=[]
        result=trial.begin(r,peer(calls,fail=m.CREATE),resources([{'id':2083,'num':3}]))
        self.assertEqual(result['status'],'uncertain');self.assertEqual(result['pointStatus'],'unknown');self.assertIsNone(result['pointsSpent'])
        trial.begin(r,lambda *_:self.fail('duplicate charge'));trial.settle(r['runId'],lambda *_:self.fail('unconfirmed entry'))
        with self.assertRaises(ValueError):trial.begin(req(2083,100),lambda *_:self.fail('next charge'),resources())

    def test_settlement_failure_preserves_already_observed_charge(self):
        calls=[];trial=m.MaterialTrial();r=req(2083,100);send=peer(calls,cost=100,fail=m.SETTLE)
        trial.begin(r,send,resources([{'id':2083,'num':3}]))
        result=trial.settle(r['runId'],send);self.assertEqual(result['status'],'uncertain');self.assertEqual(result['pointsSpent'],100);self.assertIsNone(result['drops'])

    def test_spiral_preparation_consumes_points_once_and_target_keeps_independent_limit(self):
        for mid in (2008,2009,2010,2011,2012,2023):
            calls=[];trial=m.MaterialTrial();send=peer(calls,cost=200);data=resources([{'id':2007,'num':5}])
            front=req(2007,200);self.assertEqual(trial.begin(front,send,data)['pointsSpent'],200);self.assertEqual(trial.settle(front['runId'],send)['status'],'confirmed')
            child=req(mid);result=trial.begin(child,send,data)
            self.assertEqual(result['status'],'entered',mid);self.assertEqual(result['pointsSpent'],0)
            self.assertEqual(trial.settle(child['runId'],send)['status'],'confirmed')
            self.assertEqual([body['costGem'] for route,body in calls if route==m.CREATE],[1,0])

    def test_forged_budget_and_expected_fee_fields_rejected(self):
        for extra in ({'pointBudget':True},{'pointBudget':-1},{'expectedPointCost':False},{'expectedPointCost':10001},{'allowPointCurrency':False,'expectedPointCost':100}):
            r=req(2083,100);r.update(extra)
            with self.assertRaises(ValueError):m.MaterialTrial().begin(r,lambda *_:self.fail('invalid allowance'),resources())

if __name__=='__main__':unittest.main()
