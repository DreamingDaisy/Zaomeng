import unittest,sys,json,time,copy,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import material_trial as m
import resource_projection as p

def request(mid,non_clear=True):return {'command':'material-begin','id':1,'runId':str(uuid.uuid4()),'mapId':mid,'doNotClear':non_clear,'allowPointCurrency':False}
def resources(stamina=600,history=None):return p.project_resources({'curRecord':{'collectPower':stamina,'copyHistory':[] if history is None else history}},0,int(time.time()*1000))

class MythicTests(unittest.TestCase):
    def test_all_thirteen_source_entries_both_modes_and_drop_projection(self):
        entries=json.loads(Path(m.__file__).with_name('mythic-execution-evidence.json').read_text(encoding='utf-8'))['entries']
        self.assertEqual(len(entries),13)
        for e in entries:
            for non_clear in (True,False):
                calls=[]
                def send(route,body):
                    calls.append((route,copy.deepcopy(body)))
                    if route==m.CREATE:return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[{'monsterId':3672,'index':0,'item':{'186010011':['a','b'],'143100005':['recipe']}}]}}
                    return {'code':200}
                t=m.MaterialTrial()
                for mid in e['phases']:
                    r=request(mid,non_clear)
                    self.assertEqual(t.begin(r,send,resources())['status'],'entered')
                    result=t.settle(r['runId'],send)
                    self.assertEqual(result['status'],'confirmed')
                    self.assertEqual({d['itemId']:d['quantity'] for d in result['drops']},{186010011:2,143100005:1})
                    self.assertEqual(t.settle(r['runId'],lambda *_:self.fail('replay')),result)
                self.assertEqual([b['mid'] for route,b in calls if route==m.CREATE],e['phases'])
                self.assertTrue(all(b['costGem']==0 for route,b in calls if route==m.CREATE))
                self.assertEqual([b['completed'] for route,b in calls if route==m.SETTLE],[0 if non_clear else 16777217]*len(e['phases']))
                self.assertNotIn(m.SPECIAL_REWARD,[route for route,_ in calls])
                self.assertEqual(sum(route==m.BOSS for route,_ in calls),sum(m.MAP_RULES[mid]['bossNotices'] for mid in e['phases']))
    def test_regular_mythic_requires_120_stamina_plus_reserve(self):
        for mid in (9001,9002,9004,9005,9007,9009,9012,9014,9017):
            for balance,reserve,error in ((119,0,'InsufficientStamina'),(179,60,'InsufficientStamina')):
                result=m.MaterialTrial().begin(request(mid)|{'reserveStamina':reserve},lambda *_:self.fail('insufficient entry'),resources(balance))
                self.assertEqual(result['error'],error)
    def test_mirror_shares_all_twelve_weekly_counts(self):
        res=resources(0,[{'id':90002,'num':3},{'id':90011,'num':6}]);q={q['id']:q for q in res['quotas']}
        for mid in (90001,90008,90012):
            self.assertEqual((q[mid]['remaining'],q[mid]['limit'],q[mid]['period']),(1,10,'weekly'))
            self.assertEqual(q[mid]['poolId'],q[90001]['poolId'])
        exhausted=resources(600,[{'id':90002,'num':10}])
        for mid in (90001,90008,90012):
            self.assertEqual(m.MaterialTrial().begin(request(mid),lambda *_:self.fail('weekly exhausted'),exhausted)['error'],'QuotaExhausted')
    def test_weekly_cannot_be_substituted_with_daily_or_missing_record_envelope(self):
        for mid in (90001,90008,90012):
            for res in (resources(),resources()):
                next(q for q in res['quotas'] if q['id']==mid)['period']='daily'
                self.assertEqual(m.MaterialTrial().begin(request(mid),lambda *_:self.fail('wrong period'),res)['error'],'ResourceUnverified')
            res=p.project_resources({'curRecord':{'collectPower':600}},0,int(time.time()*1000))
            self.assertEqual(m.MaterialTrial().begin(request(mid),lambda *_:self.fail('missing history'),res)['error'],'ResourceUnverified')
    def test_hidden_targets_require_matching_confirmed_parent_and_mode(self):
        for mid,parent in ((9003,9002),(9006,9005),(9008,9007),(9011,9009),(9013,9012),(9015,9014),(9016,9014),(9018,9017)):
            with self.assertRaises(ValueError):m.MaterialTrial().begin(request(mid),lambda *_:self.fail('hidden direct'))
            t=m.MaterialTrial()
            def send(route,body):return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[]}} if route==m.CREATE else {'code':200}
            r=request(parent);t.begin(r,send,resources());t.settle(r['runId'],send)
            with self.assertRaises(ValueError):t.begin(request(mid,False),lambda *_:self.fail('different mode'))
        self.assertNotIn(9010,m.SUPPORTED_MAPS)
        self.assertNotIn(90002,m.SUPPORTED_MAPS)

if __name__=='__main__':unittest.main()
