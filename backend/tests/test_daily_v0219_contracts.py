import copy,json,time,unittest,uuid
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
import daily_runtime as d
import material_trial as m
from daily_tasks import DailyTasks,FLOWS,rewards
from daily_conditions import liveness_condition,rejected_condition
from test_daily_operations import job,Context
from test_daily_tasks import request

class DailyContractRegressionTests(unittest.TestCase):
    def test_three_star_payload_uses_native_sampled_rows_and_clears_normal_pickups(self):
        rows=[dict(monsterId=900+n,index=n,item={'102000015':[1000+n]}) for n in range(70)]
        entry={'code':200,'drops':{'copyId':1,'newDrops':rows}}
        for mid,count in ((2003,40),(2020,70),(2046,70)):
            for mode in (True,False):
                with patch('material_trial.random.randint',side_effect=lambda a,b:30 if (a,b)==(30,50) else a):
                    payload=m.prepare_settlement(entry,mid,mode,d.RULES)
                self.assertEqual(payload['pickItems'],[])
                self.assertEqual(payload['killMonsters'],['900_0']*count)
                self.assertEqual(payload['mobIds'],[900]*count)
                self.assertEqual(payload['completed'],0 if mode else 16777217)
        # Generic maps still collect exactly their assigned items once.
        normal=m.prepare_settlement(entry,60,True)
        self.assertEqual(len(normal['pickItems']),70);self.assertEqual(len(set(normal['mobIds'])),70)

    def test_three_stars_shortcut_and_recipe_reach_special_payload_through_real_battle(self):
        for identity,kind in (('RCP-001','daily'),('BTN-370062310','action')):
            ctx=Context();ctx.resources['quotas']=[dict(id=mid,remaining=1,used=0,limit=1,period='daily',poolId=f'quota:{mid}') for mid in (2003,2020,2046)]
            settlements=[]
            def reply(route,body):
                if route==m.CREATE:return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[dict(monsterId=900+n,index=n,item={'102000015':[1000+n]}) for n in range(60)]}}
                if route==m.SETTLE:
                    settlements.append(copy.deepcopy(body))
                    # A direct normal-farming payload is rejected by this
                    # fixture, mirroring the missing native branch regression.
                    return {'code':200 if body['pickItems']==[] else 500}
                return {'code':200}
            ctx.reply=reply;j=job(identity,kind,ctx);j.prepare()
            with patch('daily_runtime.time.sleep'):results=[j.execute(n,str(uuid.uuid4())) for n in range(3)]
            self.assertTrue(all(r['status']=='confirmed' for r in results),results)
            self.assertEqual(len(settlements),3)
            self.assertTrue(all(p['pickItems']==[] for p in settlements))
            self.assertTrue(all(p['completed']==16777217 for p in settlements))

    def test_all_native_special_reward_ids_omit_completed_and_claim_extra_reward(self):
        all_rules=d.RULES
        for mid in (2008,2009,2010,2011,2012,2023,2027,6021,6022,6023,6024,6025,6026):
            self.assertTrue(all_rules[mid]['omitCompleted']);self.assertTrue(all_rules[mid]['specialReward'])
            entry={'code':200,'drops':{'id':mid,'copyId':1,'newDrops':[]}}
            self.assertNotIn('completed',m.prepare_settlement(entry,mid,False,all_rules))

    def test_partial_three_star_run_skips_spent_fu_attempt_and_continues_other_stars(self):
        ctx=Context();ctx.resources['quotas']=[dict(id=mid,remaining=0 if mid==2003 else 1,used=1 if mid==2003 else 0,limit=1,period='daily',poolId=f'quota:{mid}') for mid in (2003,2020,2046)]
        def reply(route,body):
            if route==m.CREATE:return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[]}}
            return {'code':200}
        ctx.reply=reply;j=job('BTN-370062310','action',ctx);j.prepare()
        with patch('daily_runtime.time.sleep'):results=[j.execute(n,str(uuid.uuid4())) for n in range(3)]
        self.assertEqual(results[0]['outcome'],'NoAvailableAttempts')
        self.assertTrue(all(r['status']=='confirmed' for r in results[1:]),results)
        self.assertEqual([b['mid'] for r,b in ctx.calls if r==m.CREATE],[2020,2046])

    def test_secret_shop_matches_public_client_integer_coercion_without_dropping_budget_checks(self):
        from daily_operations import secret
        quote=next(r for r in d.config('shopitem') if int(r['consumeSpirit'])>0)
        ctx=Context()
        ctx.reply=lambda route,body:({'code':200,'stallData':{'first':{'stallId':'1','goodsId':str(quote['id'])}}}
            if route.endswith('enterSecretShop') else {'code':200,'spirit':ctx.resources['values']['souls']-int(quote['consumeSpirit'])})
        j=job('RCP-005',ctx=ctx);secret(j)
        self.assertEqual(ctx.calls[-1],('scene.itemHandler.secretShop',{'type':1,'stallId':1}))
        self.assertEqual(j.souls,int(quote['consumeSpirit']))
        self.assertEqual(j.reward_parts[0][0]['itemId'],int(quote['itemId']))

    def test_liveness_weekly_reward_type_and_state_gates_match_public_client(self):
        for name in ('liveness-recipe','liveness-shortcut'):
            steps=FLOWS[name]['steps']
            for s in steps:
                if s['route'].endswith('getReward'):self.assertEqual(s['body']['type'],int(s['body']['id']>300))
            daily=next(s for s in steps if s['route'].endswith('getReward') and s['body']['id']==30)
            weekly=next(s for s in steps if s['route'].endswith('getReward') and s['body']['id']==450)
            state={'dayActivePoint':30,'activePoint':900,'dayRewardHistory':{'30':2},'weekRewardHistory':{}}
            self.assertEqual(liveness_condition(daily,state)[0],'AlreadyCompleted')
            self.assertIsNone(liveness_condition(weekly,state))
            state['activePoint']=20
            self.assertEqual(liveness_condition(weekly,state)[0],'ConditionNotMet')

    def test_liveness_updates_memory_state_and_skips_unready_claims_without_rpc(self):
        state={'tasks':{'1':{'isCompleted':0},'2':{'isCompleted':1}},'dayActivePoint':0,'activePoint':0}
        session=SimpleNamespace(daily_scene={'curRecord':{'liveness':state}},read_resources=lambda _:None)
        worker=DailyTasks();eid=str(uuid.uuid4());sent=[]
        first=worker.execute(request('liveness-recipe',0,eid),lambda *_:self.fail('unready claim sent'),session)
        self.assertEqual(first['status'],'rejected');self.assertEqual(first['code'],0)
        self.assertIn('不可领取',first['detail'])
        updated=copy.deepcopy(state);updated['tasks']['2']['isCompleted']=2;updated['dayActivePoint']=30
        second=worker.execute(request('liveness-recipe',1,eid),lambda r,b:(sent.append((r,b)) or {'code':200,'liveness':updated}),session)
        self.assertEqual(second['status'],'confirmed');self.assertEqual(len(sent),1)
        self.assertEqual(session.daily_scene['curRecord']['liveness']['dayActivePoint'],30)

    def test_rejection_classification_does_not_turn_generic500_into_success(self):
        for raw,outcome in (({'code':500,'error':'当前活动未开放'},'NotOpen'),({'code':500,'error':'该礼包已领取'},'AlreadyCompleted'),({'code':500,'error':'private-user-token'},'ConditionNotMet')):
            self.assertEqual(rejected_condition(raw)[0],outcome)
            traces=[];worker=DailyTasks(lambda event,**fields:traces.append((event,fields)))
            result=worker.execute(request('weekend-buff'),lambda *_:raw)
            self.assertEqual(result['status'],'rejected');self.assertEqual(result['code'],500)
            self.assertNotIn('private-user-token',json.dumps(result)+json.dumps(traces))

    def test_reward_decimal_strings_are_parsed_but_invalid_values_never_become_rewards(self):
        self.assertEqual(rewards({'items':[{'id':'102000015','count':'3'}]},'reward')[0]['quantity'],3)
        for n in ('3x','-1','10001',True):self.assertIsNone(rewards({'items':[{'id':'102000015','count':n}]},'reward'))
