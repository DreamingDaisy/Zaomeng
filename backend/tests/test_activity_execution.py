import copy,time,uuid,unittest,sys,json
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import material_trial as m
import resource_projection as p

def resources(history=None,progress=0):
    return p.project_resources({'curRecord':{'copyHistory':history or [],'zhuXie':{'cur':progress}}},1,int(time.time()*1000))
def request(control,mid,nonclear=True,**extra):
    return dict(command='material-begin',id=1,runId=str(uuid.uuid4()),entranceId=control,mapId=mid,doNotClear=nonclear,allowPointCurrency=False,**extra)
def peer(calls,reject=None,progress=1,pair='2140;2141'):
    def send(route,body):
        calls.append((route,copy.deepcopy(body)))
        if route==reject:return {'code':500}
        if route==m.CREATE:return {'code':200,'drops':{'id':body['mid'],'copyId':9,'newDrops':[{'monsterId':4178,'index':1,'item':{'143100005':['recipe'],'102000015':['a','b']}}]}}
        if route==m.SETTLE:return {'code':200,'add':{'newEquips':[{'entityId':'equip','id':181000001}],'newItem':[{'id':102000015,'count':7000}]}}
        if route=='scene.holidayHandler.getPanTaoActInfo':return {'code':200,'panTaoAct':{'event':[pair]}}
        if route=='scene.onlineCopyHandler.endZhuXieChallenge':return {'code':200,'zhuXie':{'cur':progress},'totalScore':100}
        if route in ('scene.copyHandler.getDumpActRewards','scene.copyHandler.getDungeonTreasure','scene.copyHandler.getGuCangRewards','scene.copyHandler.getXianJinDungeonRewards'):
            return {'code':200,'items':[{'id':103000015,'count':3}]}
        return {'code':200}
    return send

class ActivityTests(unittest.TestCase):
    def test_all_25_source_bindings_all_alternatives_and_both_modes(self):
        entries=[e for e in m.SPECIAL_ENTRANCES.values() if e['kind']=='activity']
        self.assertEqual(len(entries),25)
        self.assertEqual(len(m.SUPPORTED_MAPS-{0}),295)
        expected={369433508:[2090],370598923:[2089],371119356:[2033,2057],369540338:[2083,2084],371179537:[2035],371299709:[1014],369433509:[2121]}
        for c,ids in expected.items():self.assertEqual(m.SPECIAL_ENTRANCES[c]['phases'],ids)
        for e in entries:
            for mid in e['phases']:
                if mid==0 or e['dynamic']:continue
                for nonclear in (True,False):
                    calls=[];trial=m.MaterialTrial();send=peer(calls);req=request(e['controlId'],mid,nonclear)
                    self.assertEqual(trial.begin(req,send,resources())['status'],'entered',(mid,nonclear))
                    self.assertEqual(trial.public()['drops'],None)
                    result=trial.settle(req['runId'],send);self.assertEqual(result['status'],'confirmed',mid)
                    rule=m.MAP_RULES[mid]
                    routes=[m.CREATE]+[m.BOSS]*rule['bossNotices']+[m.FINISH,m.SETTLE]
                    if rule.get('activityReward'):routes+=[{'dump':'scene.copyHandler.getDumpActRewards','treasure':'scene.copyHandler.getDungeonTreasure','gu-cang':'scene.copyHandler.getGuCangRewards','xian-jin':'scene.copyHandler.getXianJinDungeonRewards'}[rule['activityReward']]]
                    self.assertEqual([r for r,b in calls],routes)
                    body=next(b for r,b in calls if r==m.SETTLE)
                    self.assertEqual(body['completed'],0 if nonclear else 16777217)
                    self.assertEqual(body['pickItems'],['recipe','a','b'])
                    if rule.get('scoreRange'):self.assertTrue(rule['scoreRange'][0]<=body['score']<=rule['scoreRange'][1])
                    drops={d['itemId']:d['quantity'] for d in result['drops']}
                    self.assertEqual(drops,{143100005:1,102000015:2,181000001:1,**({103000015:3} if rule.get('activityReward') else {})})
                    self.assertEqual(trial.settle(req['runId'],lambda *_:self.fail('replayed')),result)

    def test_all_activity_pairs_are_bound_not_independent_phase_chains(self):
        for control,ids in [(371119356,[2057,2033]),(369540338,[2084,2083]),(371392572,[2165,2164]),(372052359,[2157,2156])]:
            calls=[];trial=m.MaterialTrial();send=peer(calls)
            for mid in ids:
                req=request(control,mid);self.assertEqual(trial.begin(req,send,resources())['status'],'entered');self.assertEqual(trial.settle(req['runId'],send)['status'],'confirmed')
        for req in [request(369433508,2089),request(371119356,2084),request(372070188,2174),request(371149055,2139),request(371149108,2139,allowActivityItems=1)]:
            with self.assertRaises(ValueError):m.MaterialTrial().begin(req,lambda *_:self.fail('invalid binding'),resources())

    def test_shared_quota_and_missing_stale_history_block_before_create(self):
        for control,mid,used in [(369540338,2084,2083),(371392572,2165,2164),(372052359,2156,2157),(369433449,2085,2061)]:
            limit=m.MAP_RULES[mid]['quotaLimit']
            result=m.MaterialTrial().begin(request(control,mid),lambda *_:self.fail('exhausted'),resources([{'id':used,'num':limit}]))
            self.assertEqual(result['error'],'QuotaExhausted')
        for data in (None,{},resources()|{'observedAt':0},resources()|{'quotas':[]}):
            self.assertEqual(m.MaterialTrial().begin(request(369433449,2085),lambda *_:self.fail('unread'),data)['error'],'ResourceUnverified')

    def test_pan_tao_resolves_each_known_pair_and_difficulty_before_entry(self):
        for pair in ('2140;2141','2174;2175'):
            for variant,index in [('normal',0),('nightmare',1)]:
                calls=[];trial=m.MaterialTrial();send=peer(calls,pair=pair)
                mid=trial.resolve_activity({'entranceId':371149055,'variant':variant},send)
                self.assertEqual(mid,int(pair.split(';')[index]));req=request(371149055,mid)
                self.assertEqual(trial.begin(req,send,resources())['status'],'entered')
                self.assertEqual(trial.settle(req['runId'],send)['status'],'confirmed')
                self.assertEqual(calls[0],('scene.holidayHandler.getPanTaoActInfo',{'clear':1}))
                self.assertEqual(calls[-1],('scene.copyHandler.getXianJinDungeonRewards',{'id':mid,'pickItems':[]}))
                with self.assertRaises(ValueError):trial.begin(request(371149055,mid),lambda *_:self.fail('event reused'),resources())
        for pair in ('1;2','2140','2140;2141;2174','2141;2140'):
            with self.assertRaises(ValueError):m.MaterialTrial().resolve_activity({'entranceId':371149055,'variant':'normal'},peer([],pair=pair))
        with self.assertRaises(ValueError):m.MaterialTrial().begin(request(371149055,2140),lambda *_:self.fail('no query'),resources())
        trial=m.MaterialTrial();trial.resolve_activity({'entranceId':371149055,'variant':'normal'},peer([]))
        with self.assertRaises(ValueError):trial.begin(request(371149055,2141),lambda *_:self.fail('wrong selection'),resources())

    def test_activity_reward_order_score_identity_and_gu_cang_payload(self):
        for control,mid in [(371932642,2161),(371992399,2166),(371333512,2152),(372263364,2173)]:
            calls=[];trial=m.MaterialTrial();send=peer(calls);req=request(control,mid)
            trial.begin(req,send,resources());trial.settle(req['runId'],send)
            body=next(b for r,b in calls if r==m.SETTLE);reward=calls[-1][1]
            if mid in (2161,2166):self.assertEqual(reward,{'id':mid,'killMonsters':[],'score':body['score']})
            if mid==2152:self.assertEqual(reward,{'hole':0,'id':2152,'killMonsters':[4178]*25})
        self.assertEqual(m.MAP_RULES[2136]['minimumDelayMs'],10000)

    def test_resolved_pan_tao_checks_shared_event_quota_before_entering(self):
        for mid in (2140,2141,2174,2175):
            calls=[];trial=m.MaterialTrial();send=peer(calls,pair='2140;2141' if mid<2174 else '2174;2175')
            trial.resolve_activity({'entranceId':371149055,'variant':'normal' if mid%2==0 else 'nightmare'},send)
            result=trial.begin(request(371149055,mid),send,resources([{'id':2175,'num':1}]))
            self.assertEqual(result['error'],'QuotaExhausted')
            self.assertEqual([route for route,body in calls],['scene.holidayHandler.getPanTaoActInfo'])

    def test_session_routes_private_resolution_and_blocks_interleaving(self):
        import official_game_backend as b
        from types import SimpleNamespace
        calls=[];session=b.OfficialGameSession();session.account={'uid':'synthetic'};session.selected=1
        session.connection=SimpleNamespace(connected=True,request=peer(calls),close=lambda:None)
        session.resources=resources()
        resolved=session.command({'command':'activity-resolve','entranceId':371149055,'variant':'normal'})
        self.assertEqual(resolved['mapId'],2140);self.assertEqual(resolved['session']['selectedRid'],1)
        req=request(371149055,2140);self.assertEqual(session.command(req)['trial']['status'],'entered')
        with self.assertRaisesRegex(b.BackendError,'OperationInProgress'):session.command({'command':'activity-resolve','entranceId':371149055,'variant':'normal'})
        result=session.command({'command':'material-settle','runId':req['runId']})
        self.assertEqual(result['trial']['status'],'confirmed')
        session.disconnect();self.assertIsNone(session.material_trial.resolved_activity)
        with self.assertRaisesRegex(b.BackendError,'SaveUnavailable'):session.command({'command':'activity-resolve','entranceId':371149055,'variant':'normal'})

    def test_basket_is_opt_in_and_failed_use_keeps_base_reward(self):
        for enabled,failed in [(False,False),(True,False),(True,True)]:
            calls=[];trial=m.MaterialTrial();send=peer(calls,reject='scene.playerHandler.useItem1' if failed else None);req=request(371149108,2139,allowActivityItems=enabled)
            trial.begin(req,send,resources());result=trial.settle(req['runId'],send)
            self.assertEqual(result['status'],'confirmed')
            uses=[b for r,b in calls if r=='scene.playerHandler.useItem1']
            self.assertEqual(uses,[{'itemId':169000001,'pNum':1}] if enabled else [])
            self.assertEqual(calls[-1][1]['pickItems'],[143300021]*20+([143400004] if enabled and not failed else []))
        with self.assertRaises(ValueError):m.MaterialTrial().begin(request(371992399,2166,allowActivityItems=True),lambda *_:self.fail('wrong consumable'),resources())

    def test_mandatory_reward_failure_is_uncertain_without_published_drops_or_replay(self):
        for c,mid in [(371149108,2139),(371333512,2152),(371932642,2161),(372263364,2173)]:
            calls=[];trial=m.MaterialTrial();normal=peer(calls);req=request(c,mid)
            trial.begin(req,normal,resources())
            def fail(route,body):return {'code':500} if route.startswith('scene.copyHandler.get') else normal(route,body)
            result=trial.settle(req['runId'],fail)
            self.assertEqual(result['status'],'uncertain');self.assertIsNone(result['drops'])
            self.assertEqual(trial.settle(req['runId'],lambda *_:self.fail('replay')),result)
            with self.assertRaises(ValueError):trial.begin(request(c,mid),normal,resources())

    def test_zhu_xie_exact_flow_cap_eight_and_no_fake_map_or_empty_drop_claim(self):
        for initial in range(8):
            calls=[];trial=m.MaterialTrial();send=peer(calls,progress=initial+1);req=request(372070188,0,False)
            self.assertEqual(trial.begin(req,send,resources(progress=initial))['status'],'entered')
            result=trial.settle(req['runId'],send);self.assertEqual(result['status'],'confirmed');self.assertIsNone(result['drops'])
            self.assertEqual([r for r,b in calls],['scene.onlineCopyHandler.openZhuXieChallenge','scene.mapHandler.exit',m.BOSS,'scene.onlineCopyHandler.endZhuXieChallenge'])
            self.assertEqual(calls[-1][1],{'bossHp':0});self.assertEqual(calls[2][1]['skill'],100);self.assertTrue(5<=calls[2][1]['atk']<=30)
        for data in (resources(progress=8),resources(progress=9)):
            self.assertEqual(m.MaterialTrial().begin(request(372070188,0,False),lambda *_:self.fail('ninth'),data)['error'],'QuotaExhausted')
        for data in ({},resources(progress=None),resources(progress=-1)):
            self.assertEqual(m.MaterialTrial().begin(request(372070188,0,False),lambda *_:self.fail('unknown progress'),data)['error'],'ResourceUnverified')
        calls=[];trial=m.MaterialTrial();send=peer(calls,progress=0);req=request(372070188,0,False)
        trial.begin(req,send,resources());self.assertEqual(trial.settle(req['runId'],send)['status'],'uncertain')
        with self.assertRaises(ValueError):m.MaterialTrial().begin(request(372070188,0),lambda *_:self.fail('nonclear'),resources())

    def test_zhu_xie_preserves_legacy_numeric_response_forms(self):
        for progress in ('1',1.0):
            calls=[];trial=m.MaterialTrial();send=peer(calls,progress=progress);req=request(372070188,0,False)
            trial.begin(req,send,resources());self.assertEqual(trial.settle(req['runId'],send)['status'],'confirmed')

    def test_zhu_xie_partial_flow_failure_never_reopens_or_settles_as_standard(self):
        for failed in ('scene.mapHandler.exit',m.BOSS,'scene.onlineCopyHandler.endZhuXieChallenge'):
            calls=[];trial=m.MaterialTrial();send=peer(calls,reject=failed);req=request(372070188,0,False)
            result=trial.begin(req,send,resources())
            if result['status']=='entered':result=trial.settle(req['runId'],send)
            self.assertEqual(result['status'],'uncertain')
            trial.settle(req['runId'],lambda *_:self.fail('replay'))
            self.assertTrue(all(route not in (m.CREATE,m.SETTLE,m.FINISH) for route,body in calls))

if __name__=='__main__':unittest.main()
