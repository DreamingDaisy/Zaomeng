import copy,json,time,unittest,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import material_trial as m
import resource_projection as p
from test_special_farming import request

# Independently transcribed source map arguments, including explicit ice paths
# and the training entry shared by four separate choices.
PATHS={369432056:[2001,2004,2005,2006],369432057:[2026,2028,2031,2032],369432058:[2044,2045,2047,2048],
369432059:[2094,2095],369432060:[2096,2097],369432061:[2098,2099],369432062:[2100,2101],
369432063:[2102,2103],369432064:[2104,2105],369432065:[2106,2107],369432066:[2108,2109],
369882464:[2128],370182249:[2129],370421539:[2130],370421540:[2131],
369432386:[7001,7002],369432387:[7001,7003],369432388:[7001,7004],369432389:[7001,7005],
369432395:[2112],369432396:[2113],369432397:[2114],369432398:[2115],369432400:[2123],
369432401:[2122],369434256:[2124],369644793:[2125],371180171:[2142],371210236:[2143],371257959:[2144],371300326:[2145]}

def resources(history=None):
    return p.project_resources({'curRecord':{'copyHistory':history or []}},1,int(time.time()*1000))

def sender(calls,reject=None,reward_items=True):
    def send(route,body):
        calls.append((route,copy.deepcopy(body)))
        if route==reject:return {'code':500}
        if route==m.CREATE:return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[{'monsterId':1,'index':0,'item':{'102000015':['assigned'],'143100005':['recipe']}}]}}
        if route==m.PET_TRAIN_REWARD:return {'code':200,**({'items':[{'id':102000015,'count':4}]} if reward_items else {}),'add':{'newItem':[{'id':102000015,'count':999}]}}
        return {'code':200}
    return send

class CompanionTests(unittest.TestCase):
    def test_all_31_paths_two_modes_repeat_and_exact_order(self):
        self.assertEqual({k:m.SPECIAL_ENTRANCES[k]['phases'] for k in PATHS},PATHS)
        self.assertEqual(len(m.SUPPORTED_MAPS),296)
        for control,path in PATHS.items():
            for nonclear in (True,False):
                trial=m.MaterialTrial();calls=[];send=sender(calls);expected=[]
                for repeat in range(2):
                    for mid in path:
                        req=request(control,mid,nonclear)
                        self.assertEqual(trial.begin(req,send,resources())['status'],'entered',(control,mid))
                        result=trial.settle(req['runId'],send)
                        self.assertEqual(result['status'],'confirmed',(control,mid))
                        quantities={d['itemId']:d['quantity'] for d in result['drops']}
                        self.assertEqual(quantities,{102000015:5 if 7002<=mid<=7005 else 1,143100005:1})
                        expected += [m.CREATE]+[m.BOSS]*(m.MAP_RULES[mid]['bossNotices']+(7002<=mid<=7005))+[m.FINISH,m.SETTLE]
                        if 7002<=mid<=7005:expected += [m.PET_TRAIN_REWARD]
                        self.assertEqual(trial.settle(req['runId'],lambda *_:self.fail('duplicate settle')),result)
                self.assertEqual([r for r,b in calls],expected)
                self.assertEqual([b['mid'] for r,b in calls if r==m.CREATE],path*2)
                self.assertTrue(all(b['completed']==(0 if nonclear else 16777217) for r,b in calls if r==m.SETTLE))
                self.assertTrue(all(b=={} for r,b in calls if r==m.PET_TRAIN_REWARD))
                self.assertTrue(all(b['costGem']==0 for r,b in calls if r==m.CREATE))

    def test_training_has_extra_empty_boss_notice_only_in_final_scene(self):
        calls=[];trial=m.MaterialTrial();send=sender(calls)
        for mid in (7001,7002):
            req=request(369432386,mid);trial.begin(req,send);trial.settle(req['runId'],send)
        self.assertEqual([b for r,b in calls if r==m.BOSS],[{}])
        self.assertEqual([b for r,b in calls if r==m.PET_TRAIN_REWARD],[{}])
        self.assertEqual([r for r,b in calls],[m.CREATE,m.FINISH,m.SETTLE,m.CREATE,m.BOSS,m.FINISH,m.SETTLE,m.PET_TRAIN_REWARD])

    def test_nine_resource_pools_share_actual_usage_not_per_child(self):
        pools={e['quotaPool'] for e in m.SPECIAL_ENTRANCES.values() if e.get('kind') in ('mount','pet')}
        self.assertEqual(len(pools),9)
        for pool in pools:
            members=[int(i) for i in pool.split(':')[1].split(',')]
            projected=resources([{'id':members[-1],'num':1}])
            byid={q['id']:q for q in projected['quotas']}
            for mid in members:
                self.assertEqual(byid[mid]['poolId'],pool)
                self.assertEqual(byid[mid]['used'],1)
                self.assertEqual(byid[mid]['remaining'],byid[mid]['limit']-1)
        self.assertFalse({7001,7002,7003,7004,7005,2004,2005,2006,2028,2031,2032}&{q['id'] for q in resources()['quotas']})

    def test_quota_invalid_stale_wrong_period_exhausted_prevents_entry(self):
        for control,path in PATHS.items():
            rule=m.MAP_RULES[path[0]]
            if not rule.get('quotaLimit'):continue
            for mode in ('missing','stale','exhausted','pool','weekly'):
                data=resources();q=next(q for q in data['quotas'] if q['id']==path[0])
                if mode=='missing':data['quotas']=[]
                elif mode=='stale':data['observedAt']-=300000
                elif mode=='exhausted':q.update(remaining=0,used=q['limit'])
                elif mode=='pool':q['poolId']='unrelated'
                else:q['period']='weekly'
                result=m.MaterialTrial().begin(request(control,path[0]),lambda *_:self.fail('invalid resource sent create'),data)
                self.assertEqual(result['status'],'rejected')

    def test_companion_requires_bound_entry_and_complete_preceding_scene(self):
        for control,path in PATHS.items():
            req=request(control,path[0]);req.pop('entranceId')
            with self.assertRaises(ValueError):m.MaterialTrial().begin(req,lambda *_:self.fail('unbound'),resources())
            for mid in path[1:]:
                with self.assertRaises(ValueError):m.MaterialTrial().begin(request(control,mid),lambda *_:self.fail('direct child'))
            if len(path)<2:continue
            trial=m.MaterialTrial();send=sender([]);req=request(control,path[0]);trial.begin(req,send,resources());trial.settle(req['runId'],send)
            with self.assertRaises(ValueError):trial.begin(request(control,path[1],False),lambda *_:self.fail('changed mode'))

    def test_training_reward_failure_not_replayed_and_unknown_drops_not_zero(self):
        for reject in (m.SETTLE,m.PET_TRAIN_REWARD):
            trial=m.MaterialTrial();calls=[];send=sender(calls);req=request(369432386,7001)
            trial.begin(req,send);trial.settle(req['runId'],send)
            req=request(369432386,7002);trial.begin(req,send)
            result=trial.settle(req['runId'],sender(calls,reject))
            self.assertEqual(result['status'],'uncertain');self.assertIsNone(result['drops'])
            self.assertEqual(trial.settle(req['runId'],lambda *_:self.fail('replay')),result)
            with self.assertRaises(ValueError):trial.begin(request(369432386,7001),lambda *_:self.fail('next round'))
        self.assertIsNone(m.training_materials([],{'code':200,'add':{'items':[{'id':1,'count':99}]}}))
        self.assertEqual(m.training_materials([],{'code':200,'items':[]}),[])
        self.assertIsNone(m.training_materials(None,{'code':200,'items':[]}))

if __name__=='__main__':unittest.main()
