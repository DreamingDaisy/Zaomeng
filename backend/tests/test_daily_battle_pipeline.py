"""Stateful daily integration fixtures; no game, no stubbed battle() method."""
import copy,time,unittest,uuid
from unittest.mock import patch
from test_daily_operations import Context,job,request,options
import daily_runtime as d
import material_trial as m

class SceneContext(Context):
    def __init__(self,phases,reject=None,rejection=None):
        super().__init__();self.ready=False;self.in_flight=False;self.mid=None;self.reject=reject;self.reentries=0;self.last_settled=None
        self.rejection={'code':500} if rejection is None else rejection
        quotas={}
        for mid in phases:
            rule=d.RULES[mid]
            if rule.get('quotaLimit'):
                qid=rule.get('quotaId',mid);limit=rule['quotaLimit']
                quotas[qid]=dict(id=qid,poolId=rule['quotaPool'],period=rule.get('quotaPeriod','daily'),used=0,remaining=limit,limit=limit)
            if rule.get('ownQuotaLimit'):
                limit=rule['ownQuotaLimit'];quotas[mid]=dict(id=mid,poolId=f'quota:{mid}',period='daily',used=0,remaining=limit,limit=limit)
        self.resources['quotas']=list(quotas.values());self.resources['values']['stamina']=100000
    def refresh(self):
        if self.in_flight:raise AssertionError('Refresh before current settlement')
        self.last_settled=None;self.ready=True;self.reentries+=1
        self.resources['observedAt']=int(time.time()*1000)
        return self.resources
    def reenter_phase(self):
        raise AssertionError('Healthy native phase does not leave/re-enter the record')
    def send(self,route,body):
        self.calls.append((route,copy.deepcopy(body)))
        if route==m.CREATE:
            mid=int(body['mid'])
            if not self.ready:return {'code':500}
            if mid==self.reject:return self.rejection
            if d.RULES.get(mid,{}).get('requiresPrevious') not in (None,self.last_settled):return {'code':500,'error':'前置关状态未保留'}
            # Rohan's lightweight6001 preparation is intentionally not a
            # generic settled phase and remains in the same entry sequence.
            if mid!=6001:self.ready=False;self.in_flight=True;self.mid=mid
            rows=[] if mid==2007 else [{'monsterId':1,'index':0,'item':{'102000015':[1]}}]
            return {'code':200,'drops':{'id':mid,'copyId':123,'newDrops':rows}}
        if route==m.SETTLE:
            self.in_flight=False;self.ready=True;self.last_settled=self.mid
            return {'code':200}
        if route==m.SPECIAL_REWARD:return {'code':200,'add':{'items':[{'id':103000015,'count':3}]}}
        if route==m.PET_TRAIN_REWARD:return {'code':200,'items':[{'id':104000015,'count':2}]}
        return {'code':200}

class DailyBattlePipelineTests(unittest.TestCase):
    def test_spiral_daily_clears_even_with_legacy_settings_without_record_reentry(self):
        for non_clear in (True,False):
            ctx=SceneContext([2007,2008]);j=job('RCP-016',ctx=ctx);j.settings['doNotClear']=non_clear
            j.add('连图',lambda:j.battle([2007,2008]))
            with patch('daily_runtime.time.sleep') as sleeps:result=j.execute(0,str(uuid.uuid4()))
            self.assertEqual(result['status'],'confirmed',result)
            settlements=[body for route,body in ctx.calls if route==m.SETTLE]
            self.assertEqual(settlements[0]['completed'],16777217)
            self.assertNotIn('completed',settlements[1])
            self.assertEqual([c.args[0] for c in sleeps.call_args_list],[1,0.001,1,0.001])
            self.assertEqual(ctx.reentries,2)
            self.assertEqual(sum(r['quantity'] for r in result['rewards']),4)

    def test_inserted_record_refresh_loses_continuity_in_stateful_fixture(self):
        # This is a continuity model, not evidence of an actual server rule.
        # Native branch/argument evidence lives in spiral-runtime-legacy-review.
        ctx=SceneContext([2007,2008]);ctx.refresh()
        self.assertEqual(ctx.send(m.CREATE,{'mid':2007,'costGem':0})['code'],200)
        self.assertEqual(ctx.send(m.SETTLE,{'completed':0})['code'],200)
        ctx.refresh()
        self.assertEqual(ctx.send(m.CREATE,{'mid':2008,'costGem':0})['code'],500)

    def test_exhausted_arena_is_a_named_no_work_result_without_battle_requests(self):
        from daily_tasks import DailyTasks
        ctx=Context();ctx.scene['user']['arenaChallengeNum']=0
        session=type('Session',(),{'selected':3,'daily_scene':ctx.scene,'resources':ctx.resources})()
        session.read_resources=lambda refresh:ctx.resources
        worker=DailyTasks();r=request('BTN-370062311','action',options=options(challengeCountMode='available'))
        flow=worker.prepare(r,session)
        result=worker.execute(dict(runId=str(uuid.uuid4()),executionId=r['executionId'],workflow=flow['key'],step=0),lambda *_:self.fail('battle sent'))
        self.assertEqual(result['outcome'],'NoAvailableAttempts');self.assertIsNone(result['rewards']);self.assertEqual(ctx.calls,[])

    def test_all193_native_selector_cases_reach_real_entry_settlement_and_reward_parser(self):
        tested=0
        for case in d.DATA['cases']:
            for route in case['battles']:
                with self.subTest(case=(case['definitionId'],case['target'],case['mode']),phases=route['phases']):
                    phases=route['phases'];ctx=SceneContext(phases);j=job(case['definitionId'],ctx=ctx)
                    j.add('原版路线',lambda:j.battle(phases,route['entranceId']))
                    with patch('daily_runtime.time.sleep') as sleeps:
                        result=j.execute(0,str(uuid.uuid4()))
                    self.assertEqual(result['status'],'confirmed',result)
                    self.assertEqual(ctx.reentries,2)
                    self.assertTrue(all(call.args[0]>=1 for call in sleeps.call_args_list[::2]))
                    expected=sum(1 for mid in phases if mid!=2007 and d.RULES[mid].get('settlementProfile')!='three-stars')+sum(3 for mid in phases if d.RULES[mid].get('specialReward'))+sum(2 for mid in phases if d.RULES[mid].get('petTrainReward'))
                    self.assertEqual(sum(r['quantity'] for r in result['rewards']),expected,result)
                    tested+=1
        self.assertEqual(len(d.DATA['cases']),193);self.assertGreater(tested,100)

    def test_spiral_five_executes_all_children_and_keeps_special_rewards(self):
        ctx=SceneContext([2007,2008,2009,2010,2011,2012]);j=job('BTN-370062320','action',ctx);j.prepare()
        with patch('daily_runtime.time.sleep'):results=[j.execute(n,str(uuid.uuid4())) for n in range(5)]
        self.assertTrue(all(r['status']=='confirmed' for r in results),results)
        self.assertEqual([b['mid'] for r,b in ctx.calls if r==m.CREATE],[2007,2008,2007,2009,2007,2010,2007,2011,2007,2012])
        self.assertEqual([b.get('completed') for r,b in ctx.calls if r==m.SETTLE],[16777217,None]*5)
        self.assertEqual([b['id'] for r,b in ctx.calls if r==m.SPECIAL_REWARD],list(range(2008,2013)))
        self.assertEqual(sum(row['quantity'] for r in results for row in r['rewards']),20)

    def test_rejected_child_preserves_real500_and_stage_instead_of_code0(self):
        ctx=SceneContext([2007,2008],reject=2008);j=job('RCP-016',ctx=ctx);j.add('连图',lambda:j.battle([2007,2008]))
        with patch('daily_runtime.time.sleep'):result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual(result['status'],'rejected');self.assertEqual(result['outcome'],'Partial')
        self.assertEqual(result['code'],500);self.assertIn('蟾之地狱',result['detail']);self.assertIn('500',result['detail'])
        self.assertFalse(any(r==m.SPECIAL_REWARD for r,b in ctx.calls))

    def test_spiral_daily_reports_bag_space_without_claiming_a_reward(self):
        for mid,outcome in ((2007,'InsufficientResources'),(2008,'Partial')):
            with self.subTest(mid=mid):
                ctx=SceneContext([2007,2008],reject=mid,rejection={'code':500,'error':'背包空间不足'})
                j=job('RCP-016',ctx=ctx);j.prepare()
                with patch('daily_runtime.time.sleep'):result=j.execute(0,str(uuid.uuid4()))
                self.assertEqual((result['status'],result['outcome'],result['code']),('rejected',outcome,500))
                self.assertIn('背包空间不足，请腾出格子后再试',result['detail'])
                self.assertFalse(any(route==m.SPECIAL_REWARD for route,_ in ctx.calls))
