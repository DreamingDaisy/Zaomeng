import copy,sys,time,unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import material_trial as m
import resource_projection as p
from test_special_farming import request

PATHS={369413928:[2034],369413929:[2054],369413930:[2067,2080],369413931:[2126],
371902876:[2146],371902881:[2160],371902877:[2147],371962822:[2162],371902878:[2155],371992378:[2163],
371902879:[2158],371992455:[2167],371902880:[2150],372022041:[2168],
369433331:[2024,2036],369433332:[2024,2037],369433333:[2024,2038],369433334:[2024,2043],369434166:[2025],369434169:[2049]}
NOTICES={2034:11,2054:11,2067:7,2080:1,2126:5,2146:1,2160:1,2147:1,2162:0,2155:1,2163:0,2158:1,2167:0,2150:0,2168:0,2024:0,2036:1,2037:1,2038:1,2043:1,2025:1,2049:1}
ANCIENT=[2146,2147,2150,2155,2158,2160,2162,2163,2167,2168]

def resources(history=None):return p.project_resources({'curRecord':{'copyHistory':history or []}},1,int(time.time()*1000))
def sender(calls,reject=None,empty_front=False):
    def send(route,body):
        calls.append((route,copy.deepcopy(body)))
        if route==reject:return {'code':500}
        if route==m.CREATE:
            rows=[] if empty_front and body['mid']==2024 else [{'monsterId':2,'index':'0','item':{'102000015':['pick1','pick2'],'143100005':['recipe']}}]
            return {'code':200,'drops':{'id':body['mid'],'copyId':7,'newDrops':rows}}
        # Equipment entity is not in the assigned picks. This is an increment,
        # while newItem is a bag replacement and must never multiply the yield.
        if route==m.SETTLE:return {'code':200,'add':{'newEquips':[{'entityId':'fresh','id':181000001}],'newItem':[{'id':102000015,'count':9000}]}}
        return {'code':200}
    return send

class GuardianAncientForestTests(unittest.TestCase):
    def test_twenty_source_paths_both_modes_and_repetition(self):
        self.assertEqual({k:m.SPECIAL_ENTRANCES[k]['phases'] for k in PATHS},PATHS)
        self.assertEqual({mid:m.MAP_RULES[mid]['bossNotices'] for mid in NOTICES},NOTICES)
        self.assertEqual(len(m.SUPPORTED_MAPS),296);self.assertEqual(len(m.SPECIAL_ENTRANCES),92)
        for control,path in PATHS.items():
            for nonclear in (True,False):
                calls=[];trial=m.MaterialTrial();send=sender(calls);expected=[]
                for _ in range(2):
                    for mid in path:
                        req=request(control,mid,nonclear)
                        self.assertEqual(trial.begin(req,send,resources())['status'],'entered',(control,mid))
                        result=trial.settle(req['runId'],send);self.assertEqual(result['status'],'confirmed')
                        self.assertEqual({d['itemId']:d['quantity'] for d in result['drops']},{102000015:2,143100005:1,181000001:1})
                        expected += [m.CREATE]+[m.BOSS]*NOTICES[mid]+[m.FINISH,m.SETTLE]
                        self.assertEqual(trial.settle(req['runId'],lambda *_:self.fail('duplicate settle')),result)
                self.assertEqual([route for route,body in calls],expected)
                self.assertEqual([body['mid'] for route,body in calls if route==m.CREATE],path*2)
                self.assertTrue(all(body['completed']==(0 if nonclear else 16777217) for route,body in calls if route==m.SETTLE))
                self.assertTrue(all(body['costGem']==0 for route,body in calls if route==m.CREATE))

    def test_ancient_ten_entrances_use_one_pool_of_two(self):
        for played in ANCIENT:
            byid={q['id']:q for q in resources([{'id':played,'num':1}])['quotas']}
            self.assertEqual({byid[mid]['poolId'] for mid in ANCIENT},{'quota:'+','.join(map(str,ANCIENT))})
            self.assertTrue(all(byid[mid]['limit']==2 and byid[mid]['remaining']==1 and byid[mid]['usageRecorded'] for mid in ANCIENT))
        data=resources([{'id':2146,'num':1},{'id':2168,'num':1}])
        for control,path in PATHS.items():
            if path[0] not in ANCIENT:continue
            result=m.MaterialTrial().begin(request(control,path[0]),lambda *_:self.fail('pool exhausted'),data)
            self.assertEqual(result['error'],'QuotaExhausted')

    def test_guardian_three_directions_independent_and_west_not_999(self):
        byid={q['id']:q for q in resources([{'id':2034,'num':1}])['quotas']}
        self.assertEqual(byid[2034]['remaining'],0)
        self.assertEqual(byid[2054]['remaining'],1);self.assertEqual(byid[2067]['remaining'],1)
        self.assertEqual(len({byid[i]['poolId'] for i in (2034,2054,2067)}),3)
        self.assertNotIn(2126,byid);self.assertNotIn(2127,byid);self.assertNotIn(2080,byid)
        self.assertEqual(m.SPECIAL_ENTRANCES[369413931]['phases'],[2126])
        self.assertNotIn(2127,m.SUPPORTED_MAPS)

    def test_bad_resource_observations_block_before_creating_scene(self):
        for mid,control in [(2034,369413928),(2054,369413929),(2067,369413930),(2146,371902876),(2168,372022041)]:
            for fault in ('stale','missing','wrongpool','wronglimit','weekly','mismatch'):
                data=resources();quota=next(q for q in data['quotas'] if q['id']==mid)
                if fault=='stale':data['observedAt']-=300000
                elif fault=='missing':data['quotas']=[]
                elif fault=='wrongpool':quota['poolId']='quota:unrelated'
                elif fault=='wronglimit':quota['limit']+=1
                elif fault=='weekly':quota['period']='weekly'
                else:quota['remaining']+=1
                result=m.MaterialTrial().begin(request(control,mid),lambda *_:self.fail('invalid quota sent create'),data)
                self.assertEqual(result['error'],'ResourceUnverified')

    def test_forest_children_require_matching_confirmed_entry_and_clear_mode(self):
        for control,path in PATHS.items():
            if len(path)<2:continue
            for mid in path[1:]:
                with self.assertRaises(ValueError):m.MaterialTrial().begin(request(control,mid),lambda *_:self.fail('direct child'))
            trial=m.MaterialTrial();send=sender([]);req=request(control,path[0]);trial.begin(req,send,resources())
            with self.assertRaises(ValueError):trial.begin(request(control,path[1]),lambda *_:self.fail('unsettled entry'))
            trial.settle(req['runId'],send)
            with self.assertRaises(ValueError):trial.begin(request(control,path[1],False),lambda *_:self.fail('switched clear'))
        trial=m.MaterialTrial();send=sender([]);req=request(369433331,2024);trial.begin(req,send);trial.settle(req['runId'],send)
        with self.assertRaises(ValueError):trial.begin(request(369433332,2037),lambda *_:self.fail('switched selected nest'))

    def test_unknown_and_mismatched_and_unbound_entrances_send_nothing(self):
        for control,path in PATHS.items():
            req=request(control,path[0]);req.pop('entranceId')
            with self.assertRaises(ValueError):m.MaterialTrial().begin(req,lambda *_:self.fail('unbound'),resources())
        for control,mid in [(369413928,2054),(371902876,2168),(369433331,2037),(369434166,2049),(369413931,2127)]:
            with self.assertRaises(ValueError):m.MaterialTrial().begin(request(control,mid),lambda *_:self.fail('wrong pair'),resources())

    def test_north_or_forest_child_failure_does_not_replay_or_start_next_round(self):
        for control,path in ((369413930,[2067,2080]),(369433331,[2024,2036])):
            for rejected_route in (m.SETTLE,):
                calls=[];trial=m.MaterialTrial();send=sender(calls);req=request(control,path[0]);trial.begin(req,send,resources());trial.settle(req['runId'],send)
                req=request(control,path[1]);bad=sender(calls,rejected_route);trial.begin(req,bad)
                result=trial.settle(req['runId'],bad);self.assertEqual(result['status'],'uncertain');self.assertIsNone(result['drops'])
                self.assertEqual(trial.settle(req['runId'],lambda *_:self.fail('uncertain replay')),result)
                with self.assertRaises(ValueError):trial.begin(request(control,path[0]),lambda *_:self.fail('continued after failure'),resources())

    def test_empty_forest_front_does_not_erase_child_materials_or_recipes(self):
        calls=[];trial=m.MaterialTrial();send=sender(calls,empty_front=True)
        for mid in (2024,2036):
            req=request(369433331,mid);trial.begin(req,send);result=trial.settle(req['runId'],send)
        self.assertEqual({d['itemId']:d['quantity'] for d in result['drops']},{102000015:2,143100005:1,181000001:1})
        self.assertEqual([b for route,b in calls if route==m.CREATE],[{'mid':2024,'costGem':0},{'mid':2036,'costGem':0}])

if __name__=='__main__':unittest.main()
