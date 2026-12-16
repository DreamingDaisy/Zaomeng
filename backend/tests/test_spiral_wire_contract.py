import json,time,unittest,uuid
from pathlib import Path
import material_trial as m
import official_game_backend as backend

class SpiralWireContractTests(unittest.TestCase):
    def test_all7_entries_encode_numeric_mid_like_actual_runtime_integer_setter(self):
        client,_=backend.load_schemas();codec=backend.RequestCodec(client)
        for target in (2007,2008,2009,2010,2011,2012,2023):
            calls=[]
            def send(route,body):
                if route==m.CREATE:
                    wire=codec.encode_body(route,body);decoded=json.loads(wire)
                    self.assertIs(type(decoded['mid']),int);self.assertEqual(decoded['costGem'],0)
                    self.assertEqual(len(wire),24);calls.append(decoded)
                    return {'code':200,'drops':{'id':decoded['mid'],'copyId':123,'newDrops':[]}}
                if route==m.SPECIAL_REWARD:return {'code':200,'add':{'items':[{'id':102000015,'count':2}]}}
                return {'code':200}
            trial=m.MaterialTrial();resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[dict(id=2007,poolId='quota:2007',used=0,remaining=5,limit=5,period='daily'),dict(id=2023,poolId='quota:2023',used=0,remaining=1,limit=1,period='daily')]}
            for mid in ([2007] if target==2007 else [2007,target]):
                rid=str(uuid.uuid4());request=dict(runId=rid,mapId=mid,doNotClear=True,allowPointCurrency=False)
                self.assertEqual(trial.begin(request,send,resources)['status'],'entered')
                self.assertEqual(trial.settle(rid,send)['status'],'confirmed')
            self.assertEqual(calls[-1],{'mid':target,'costGem':0})

    def test_current_native_review_traces_numeric_setter_and_all_reentry_guards(self):
        report=json.loads(Path(m.__file__).with_name('spiral-runtime-legacy-review.json').read_text(encoding='utf-8'))
        self.assertEqual(report['mid']['type'],'integer')
        self.assertEqual(report['mid']['integerSetter'],'0x50ea76')
        self.assertEqual(report['mid']['integerWriter'],'0x50e94a')
        self.assertFalse(report['connectionGuard']['reentryRequiredBetweenHealthyPhases'])
        self.assertEqual(len(report['wrapperGuards']),3)
        self.assertEqual(len(report['verifiedFrontTargetCallSites']),11)
        self.assertEqual({r['targetMapId'] for r in report['verifiedFrontTargetCallSites']},{2008,2009,2010,2011,2012,2023})
        self.assertEqual(set(report['targets']),{2008,2009,2010,2011,2012,2023})
        self.assertFalse(report['frontMode']['forcedClear'])

    def test_configured_delay_and_nonclear_are_not_overridden_by_spiral_rules(self):
        for mid in (2007,2008,2009,2010,2011,2012,2023):
            self.assertNotIn('createMidType',m.MAP_RULES[mid])
            self.assertNotIn('preparationRequiresClear',m.MAP_RULES[mid])
            self.assertNotIn('minimumDelayMs',m.MAP_RULES[mid])
        self.assertNotIn('createMidType',m.MAP_RULES[6002])
        client,_=backend.load_schemas();codec=backend.RequestCodec(client)
        self.assertEqual(json.loads(codec.encode_body(m.CREATE,{'mid':2007,'costGem':1})),{'mid':2007,'costGem':1})
