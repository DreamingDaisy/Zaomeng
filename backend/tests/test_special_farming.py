import copy,json,sys,unittest,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import material_trial as m

EXPECTED={372446793:[45],372446792:[49],372446791:[52],372446790:[55],372446787:[58],372446788:[61],372446789:[63],
          372446796:[31,1016],372446797:[1017,34],372446798:[1019,37],372446799:[48,1027],372446800:[51,1031],
          372446801:[54,1036],372446802:[57,1041],372446803:[60,1045],372446804:[64,1050]}
def request(control,mid,nonclear=True):
    return {'command':'material-begin','id':1,'runId':str(uuid.uuid4()),'mapId':mid,'doNotClear':nonclear,'allowPointCurrency':False,'entranceId':control}
def sender(calls,reject=None):
    def send(route,body):
        calls.append((route,copy.deepcopy(body)))
        if route==m.CREATE:
            return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[{'monsterId':3886,'index':0,'item':{'102000015':['a','b'],'143100005':['book']}}]}}
        return {'code':500 if route==reject else 200}
    return send

class SpecialFarmingTests(unittest.TestCase):
    def test_all_source_routes_both_modes_and_actual_selected_drops(self):
        self.assertEqual({k:m.SPECIAL_ENTRANCES[k]['phases'] for k in EXPECTED},EXPECTED)
        for control,path in EXPECTED.items():
            for nonclear in (True,False):
                calls=[];send=sender(calls);trial=m.MaterialTrial()
                for mid in path:
                    req=request(control,mid,nonclear)
                    entered=trial.begin(req,send)
                    self.assertEqual((entered['status'],entered['drops']),('entered',None))
                    settled=trial.settle(req['runId'],send)
                    self.assertEqual(settled['status'],'confirmed')
                    # Materials mode skips a boss, it must not invent a recipe
                    # suppression rule when a server assigned one in this scene.
                    self.assertEqual({d['itemId']:d['quantity'] for d in settled['drops']},{102000015:2,143100005:1})
                    self.assertEqual(trial.settle(req['runId'],lambda *_:self.fail('duplicate settlement')),settled)
                self.assertEqual([b['mid'] for route,b in calls if route==m.CREATE],path)
                self.assertEqual([b['completed'] for route,b in calls if route==m.SETTLE],[0 if nonclear else 16777217]*len(path))
                self.assertEqual(sum(route==m.BOSS for route,_ in calls),sum(m.MAP_RULES[mid]['bossNotices'] for mid in path))
                self.assertTrue(all(b['costGem']==0 for route,b in calls if route==m.CREATE))
                self.assertNotIn(m.SPECIAL_REWARD,[route for route,_ in calls])
    def test_tail_requires_same_entrance_confirmed_front_and_mode(self):
        for control,path in EXPECTED.items():
            if len(path)==1:continue
            with self.assertRaises(ValueError):m.MaterialTrial().begin(request(control,path[1]),lambda *_:self.fail('direct tail'))
            trial=m.MaterialTrial();req=request(control,path[0]);send=sender([]);trial.begin(req,send)
            with self.assertRaises(ValueError):trial.begin(request(control,path[1]),lambda *_:self.fail('unsettled front'))
            trial.settle(req['runId'],send)
            with self.assertRaises(ValueError):trial.begin(request(control,path[1],False),lambda *_:self.fail('changed mode'))
        # A normal main-story round must not authorize a hidden weapon scene.
        trial=m.MaterialTrial();req=request(372446799,48);req.pop('entranceId');send=sender([])
        trial.begin(req,send);trial.settle(req['runId'],send)
        with self.assertRaises(ValueError):trial.begin(request(372446799,1027),lambda *_:self.fail('wrong entrance'))
    def test_unknown_or_mismatched_entrance_cannot_send_requests(self):
        for control,mid in ((0,45),(True,45),(372446793,1016),(372446796,34),(372446804,1049)):
            with self.assertRaises(ValueError):m.MaterialTrial().begin(request(control,mid),lambda *_:self.fail('invalid entrance'))
        for mid in (1016,1017,1019,1027,1031,1036,1041,1045,1050):
            req=request(0,mid);req.pop('entranceId')
            with self.assertRaises(ValueError):m.MaterialTrial().begin(req,lambda *_:self.fail('unbound hidden map'))
    def test_rejected_tail_is_uncertain_and_never_replayed(self):
        trial=m.MaterialTrial();calls=[];send=sender(calls)
        first=request(372446803,60);trial.begin(first,send);trial.settle(first['runId'],send)
        tail=request(372446803,1045);trial.begin(tail,send)
        self.assertEqual(trial.settle(tail['runId'],sender(calls,m.SETTLE))['status'],'uncertain')
        self.assertEqual(trial.settle(tail['runId'],lambda *_:self.fail('replayed failed settlement'))['status'],'uncertain')
        with self.assertRaises(ValueError):trial.begin(request(372446803,60),lambda *_:self.fail('continued after uncertain'))
    def test_normal_main_entrances_and_drop_rules_unchanged(self):
        for mid in (31,34,37,45,48,49,51,52,54,55,57,58,60,61,63,64):
            req=request(0,mid);req.pop('entranceId');trial=m.MaterialTrial();calls=[];send=sender(calls)
            self.assertEqual(trial.begin(req,send)['status'],'entered');self.assertEqual(trial.settle(req['runId'],send)['status'],'confirmed')
            self.assertEqual([b['mid'] for route,b in calls if route==m.CREATE],[mid])

if __name__=='__main__':unittest.main()
