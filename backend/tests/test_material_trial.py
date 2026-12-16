import copy,sys,unittest,uuid
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent))
import material_trial as m
from unittest.mock import patch

def entry():return {'code':200,'drops':{'id':60,'copyId':123,'newDrops':[
    {'monsterId':1412,'index':0,'item':{'item-x':[10001,10002]},'equip':{'equ-x':['assigned-equipment']}}]}}
def request():return {'command':'material-begin','id':1,'runId':str(uuid.uuid4()),'mapId':60,'doNotClear':True,'allowPointCurrency':False}

class MaterialTests(unittest.TestCase):
    def test_nightmare_phase_and_cost_match_complete_original_audit(self):
        import json
        audit=json.loads(Path(m.__file__).with_name('nightmare-full-audit.json').read_text(encoding='utf-8'))
        self.assertEqual(len(audit['rows']),35)
        for row in audit['rows']:
            rule=m.MAP_RULES[row['mapId']]
            self.assertEqual(rule['phases'],row['verifiedPhases'])
            self.assertEqual(rule['staminaCost'],row['staminaCost'])
        native=json.loads(Path(m.__file__).with_name('nightmare-next-guard-verification.json').read_text(encoding='utf-8'))
        self.assertEqual(native['constants']['0x6c290c'],10.0)
        northern=[c for c in native['cases'] if c['wrapper']=='A' and c['mapId'] in range(300,380,10) and c['nextId']==c['mapId']+10]
        self.assertEqual(len(northern),8)
        for case in northern:
            self.assertFalse(case['follow'])
            self.assertEqual(m.MAP_RULES[case['mapId']]['phases'],[case['mapId']])
    def test_all_mainline_maps_and_both_clear_modes_preserve_source_notice_order(self):
        self.assertTrue(set(range(1,66)) <= m.SUPPORTED_MAPS)
        for mid in range(1,66):
            for non_clear in (True,False):
                calls=[]
                def send(route,body):
                    calls.append((route,copy.deepcopy(body)))
                    if route==m.CREATE:
                        value=entry();value['drops']['id']=body['mid'];return value
                    return {'code':200}
                t=m.MaterialTrial();r=request();r.update(mapId=mid,doNotClear=non_clear)
                self.assertEqual(t.begin(r,send)['status'],'entered');self.assertEqual(t.settle(r['runId'],send)['status'],'confirmed')
                self.assertEqual([x[0] for x in calls],[m.CREATE]+[m.BOSS]*m.MAP_RULES[mid]['bossNotices']+[m.FINISH,m.SETTLE])
                self.assertEqual(calls[-1][1]['completed'],0 if non_clear else 16777217)
    def test_all_nightmare_phases_clear_modes_and_resource_check(self):
        import time
        for mid in [k for k,v in m.MAP_RULES.items() if v.get('name','').startswith('噩梦') and v.get('staminaCost',0)>0 and not v.get('continuation')]:
            for non_clear in (True,False):
                calls=[]
                def send(route,body):
                    calls.append((route,copy.deepcopy(body)))
                    if route==m.CREATE:
                        value=entry();value['drops']['id']=body['mid'];return value
                    return {'code':200}
                trial=m.MaterialTrial();r=request();r.update(mapId=mid,doNotClear=non_clear,reserveStamina=120)
                resources={'observedAt':int(time.time()*1000),'values':{'stamina':240}}
                self.assertEqual(trial.begin(r,send,resources)['status'],'entered')
                self.assertEqual(trial.settle(r['runId'],send)['status'],'confirmed')
                self.assertEqual([c[0] for c in calls],[m.CREATE]+[m.BOSS]*m.MAP_RULES[mid]['bossNotices']+[m.FINISH,m.SETTLE])
                self.assertEqual(calls[0][1],{'mid':mid,'costGem':0})
                self.assertEqual(calls[-1][1]['completed'],0 if non_clear else 16777217)
                for next_mid in m.MAP_RULES[mid]['phases'][1:]:
                    next_request=request();next_request.update(mapId=next_mid,doNotClear=non_clear)
                    self.assertEqual(trial.begin(next_request,send,resources)['status'],'entered')
                    self.assertEqual(trial.settle(next_request['runId'],send)['status'],'confirmed')
                    self.assertEqual(calls[-1][1]['completed'],0 if non_clear else 16777217)
    def test_continuation_cannot_start_alone(self):
        for mid in (461,516,10260,10300,10350,10360,10390,10400):
            r=request();r['mapId']=mid
            with self.assertRaises(ValueError):m.MaterialTrial().begin(r,lambda *_:self.fail('standalone continuation'))
    def test_nightmare_empty_entry_then_reward_boss_matches_original_chain(self):
        import time
        expected={501:10260,504:10300,507:10350,510:10360,513:10390,601:10400}
        for root,boss in expected.items():
            self.assertEqual(m.MAP_RULES[root]['phases'],[root,boss])
            self.assertEqual(m.MAP_RULES[boss]['staminaCost'],0)
            for non_clear in (True,False):
                calls=[]
                def send(route,body):
                    calls.append((route,copy.deepcopy(body)))
                    if route==m.CREATE:
                        return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[] if body['mid']==root else [
                            {'monsterId':90171,'index':0,'item':{'102000015':['a','b'],'143100005':['recipe']}}]}}
                    return {'code':200,'add':{'newEquips':[]}}
                t=m.MaterialTrial();first=request()|{'mapId':root,'doNotClear':non_clear}
                resources={'observedAt':int(time.time()*1000),'values':{'stamina':60}}
                self.assertEqual(t.begin(first,send,resources)['status'],'entered')
                self.assertEqual(t.settle(first['runId'],send)['drops'],[])
                second=request()|{'mapId':boss,'doNotClear':non_clear}
                self.assertEqual(t.begin(second,send)['status'],'entered')
                reply=t.settle(second['runId'],send)
                self.assertEqual(reply['status'],'confirmed')
                self.assertEqual({d['itemId']:d['quantity'] for d in reply['drops']},{102000015:2,143100005:1})
                self.assertEqual([b['mid'] for route,b in calls if route==m.CREATE],[root,boss])
                self.assertEqual([b['completed'] for route,b in calls if route==m.SETTLE],[0 if non_clear else 16777217]*2)
                self.assertEqual(t.settle(second['runId'],lambda *_:self.fail('reward replay')),reply)
    def test_nightmare_boss_cannot_follow_unconfirmed_or_different_clear_mode(self):
        import time
        for settled,mode in ((False,True),(True,False)):
            t=m.MaterialTrial();r=request()|{'mapId':513}
            def send(route,body):return {'code':200,'drops':{'id':513,'copyId':1,'newDrops':[]}} if route==m.CREATE else {'code':200}
            t.begin(r,send,{'observedAt':int(time.time()*1000),'values':{'stamina':60}})
            if settled:t.settle(r['runId'],send)
            with self.assertRaises(ValueError):t.begin(request()|{'mapId':10390,'doNotClear':mode},lambda *_:self.fail('invalid continuation'))
    def test_unprojected_settlement_reward_categories_never_report_zero(self):
        for field in ('newItems','items','newSouls','newFeatherInfo','newPetCrystal'):
            self.assertEqual(m.settled_materials({'code':200,'add':{field:[{'id':1,'count':999}]}},[],set()), (None, True))

    def test_settlement_projection_keeps_known_quantities_when_details_are_partial(self):
        known = [{'itemId': 102000015, 'name': '桃木枝', 'quantity': 3}]
        for add, partial in (
            ({}, False),
            ({'newItem': [{'id': 102000015, 'count': 999}]}, False),
            ({'newItem': [{'id': 102000015, 'count': 999}, {'id': 103000015, 'count': 999}]}, True),
            ({'newFeatherInfo': [{'id': 1}]}, True),
        ):
            with self.subTest(add=add):
                self.assertEqual(m.settled_materials({'code': 200, 'add': add}, known, set()), (known, partial))
        self.assertEqual(m.settled_materials({'code': 200, 'add': {}}, [], set()), ([], False))
    def test_nightmare_insufficient_stale_or_missing_resources_never_enter(self):
        import time
        for resources,error in [(None,'ResourceUnverified'),({'observedAt':int(time.time()*1000)-130000,'values':{'stamina':600}},'ResourceUnverified'),({'observedAt':int(time.time()*1000),'values':{'stamina':119}},'InsufficientStamina')]:
            r=request();r.update(mapId=513,reserveStamina=60)
            reply=m.MaterialTrial().begin(r,lambda *_:self.fail('entered without sufficient verified stamina'),resources)
            self.assertEqual(reply['status'],'rejected');self.assertEqual(reply['error'],error)
    def test_settlement_equipment_missing_from_entry_is_counted_once(self):
        reply={'code':200,'add':{'newEquips':[{'id':103000015,'entityId':'eq-a','count':888},{'id':103000015,'entityId':'eq-b'}]}}
        self.assertEqual(m.settled_materials(reply,[],set())[0][0]['quantity'],2)
        self.assertEqual(m.settled_materials(reply,[{'itemId':103000015,'quantity':1}],{'eq-a'})[0][0]['quantity'],2)
        reply['add']['newEquips'].append(reply['add']['newEquips'][0])
        self.assertEqual(m.settled_materials(reply,[],set())[0][0]['quantity'],2)
    def test_bad_settlement_equipment_or_stack_only_reward_never_becomes_zero(self):
        for add in ({'newEquips':[{'id':123}]},{'newEquips':{}},{'newItem':[{'id':123,'count':9999}]}):
            self.assertEqual(m.settled_materials({'code':200,'add':add},[],set()), (None, True))
        self.assertEqual(m.settled_materials({'code':500},[],set()), (None, True))
    def test_full_round_uses_settlement_equipment_even_without_entry_picks(self):
        import time
        t=m.MaterialTrial();r=request();r['mapId']=513
        def send(route,body):
            if route==m.CREATE:return {'code':200,'drops':{'id':513,'copyId':1,'newDrops':[]}}
            if route==m.SETTLE:return {'code':200,'add':{'newEquips':[{'id':103000015,'entityId':'eq-new'}]}}
            return {'code':200}
        self.assertEqual(t.begin(r,send,{'observedAt':int(time.time()*1000),'values':{'stamina':600}})['status'],'entered')
        self.assertEqual(t.settle(r['runId'],send)['drops'][0]['quantity'],1)
        self.assertEqual(t.settle(r['runId'],lambda *_:self.fail('replay'))['drops'][0]['quantity'],1)
    def test_all_theme_maps_require_verified_shared_quota_and_preserve_modes(self):
        import time
        for mid,rule in m.MAP_RULES.items():
            if not rule.get('quotaLimit') or rule.get('quotaPeriod','daily')!='daily' or rule.get('specialReward') or rule.get('preEntryId') or rule.get('requiresPrevious') or rule.get('internalPreparation') or rule.get('requiresSpecialEntrance'):continue
            for non_clear in (True,False):
                calls=[]
                def send(route,body):
                    calls.append(route)
                    if route==m.CREATE:return {'code':200,'drops':{'id':mid,'copyId':1,'newDrops':[]}}
                    return {'code':200}
                r=request();r.update(mapId=mid,doNotClear=non_clear)
                resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[{'id':mid,'remaining':2,'used':1,'limit':3,'period':'daily','poolId':rule['quotaPool']}]}
                t=m.MaterialTrial();self.assertEqual(t.begin(r,send,resources)['status'],'entered');self.assertEqual(t.settle(r['runId'],send)['status'],'confirmed')
                self.assertEqual(calls,[m.CREATE]+[m.BOSS]*rule['bossNotices']+[m.FINISH,m.SETTLE])
                for delta,error in [({'remaining':0,'used':3},'QuotaExhausted'),({'poolId':'other'},'ResourceUnverified'),({'remaining':3},'ResourceUnverified')]:
                    invalid=copy.deepcopy(resources);invalid['quotas'][0].update(delta)
                    result=m.MaterialTrial().begin(request()|{'mapId':mid},lambda *_:self.fail('quota bypass'),invalid)
                    self.assertEqual(result['error'],error)
    def test_theme_missing_quota_never_means_unlimited(self):
        import time
        r=request();r['mapId']=2068
        reply=m.MaterialTrial().begin(r,lambda *_:self.fail('missing quota bypass'),{'observedAt':int(time.time()*1000),'values':{}})
        self.assertEqual(reply['error'],'ResourceUnverified')
    def test_limited_special_reward_order_items_and_no_repeat(self):
        import time
        for mid in range(6021,6027):
            rule=m.MAP_RULES[mid];calls=[]
            def send(route,body):
                calls.append((route,body))
                if route==m.CREATE:return {'code':200,'drops':{'id':mid,'copyId':1,'newDrops':[]}}
                if route==m.SPECIAL_REWARD:return {'code':200,'add':{'items':[{'id':102000015,'count':3}]}}
                return {'code':200}
            t=m.MaterialTrial();r=request();r['mapId']=mid
            resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[{'id':mid,'remaining':3,'used':0,'limit':3,'period':'daily','poolId':rule['quotaPool']}]}
            self.assertEqual(t.begin(r,send,resources)['status'],'entered')
            result=t.settle(r['runId'],send);self.assertEqual(result['status'],'confirmed');self.assertEqual(result['drops'][0]['quantity'],3)
            self.assertEqual([q[0] for q in calls],[m.CREATE]+[m.BOSS]*rule['bossNotices']+[m.FINISH,m.SETTLE,m.SPECIAL_REWARD])
            self.assertEqual(calls[-1][1],{'id':mid})
            t.settle(r['runId'],lambda *_:self.fail('repeat special reward'))
    def test_special_reward_failure_never_reports_complete_or_replays(self):
        import time
        rule=m.MAP_RULES[6021];calls=[];t=m.MaterialTrial();r=request();r['mapId']=6021
        def send(route,body):
            calls.append(route)
            if route==m.CREATE:return {'code':200,'drops':{'id':6021,'copyId':1,'newDrops':[]}}
            return {'code':500 if route==m.SPECIAL_REWARD else 200}
        resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[{'id':6021,'remaining':3,'used':0,'limit':3,'period':'daily','poolId':rule['quotaPool']}]}
        t.begin(r,send,resources);self.assertEqual(t.settle(r['runId'],send)['status'],'uncertain')
        t.settle(r['runId'],lambda *_:self.fail('repeat uncertain reward'))
        self.assertEqual(calls.count(m.SPECIAL_REWARD),1)
    def test_special_reward_bad_or_total_stack_fields_never_invent_quantity(self):
        for reply in ({'add':{'newItem':[{'id':1,'count':999}]}},{'add':{'items':[{'id':1,'count':False}]}},{'add':{'items':False}}):
            self.assertIsNone(m.special_materials([],reply))
    def test_all_rohan_targets_create_common_entry_then_exact_stage(self):
        import time
        targets=[(i,v) for i,v in m.MAP_RULES.items() if v.get('preEntryId')==6001]
        self.assertEqual(len(targets),27)
        for mid,rule in targets:
            for non_clear in (True,False):
                calls=[]
                def send(route,body):
                    calls.append((route,copy.deepcopy(body)))
                    if route==m.CREATE:return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[]}}
                    return {'code':200}
                r=request();r.update(mapId=mid,doNotClear=non_clear)
                resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[{'id':6001,'remaining':3,'used':0,'limit':3,'period':'daily','poolId':'quota:6001'}]}
                t=m.MaterialTrial();self.assertEqual(t.begin(r,send,resources)['status'],'entered');self.assertEqual(t.settle(r['runId'],send)['status'],'confirmed')
                self.assertEqual(calls[:2],[(m.CREATE,{'mid':6001,'costGem':0}),(m.CREATE,{'mid':mid,'costGem':0})])
                self.assertEqual([c[0] for c in calls],[m.CREATE,m.CREATE]+[m.BOSS]*rule['bossNotices']+[m.FINISH,m.SETTLE])
                self.assertEqual(calls[-1][1]['completed'],0 if non_clear else 16777217)
    def test_rohan_preparation_rejected_or_accepted_then_target_rejected_never_replays(self):
        import time
        for reject_front in (True,False):
            calls=[]
            def send(route,body):
                calls.append(body['mid']);return {'code':500 if reject_front or body['mid']==6002 else 200}
            t=m.MaterialTrial();r=request();r['mapId']=6002
            resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[{'id':6001,'remaining':3,'used':0,'limit':3,'period':'daily','poolId':'quota:6001'}]}
            reply=t.begin(r,send,resources);self.assertEqual(reply['status'],'rejected' if reject_front else 'uncertain')
            t.begin(r,lambda *_:self.fail('preparation replay'),resources)
            self.assertEqual(calls,[6001] if reject_front else [6001,6002])
    def test_all_spiral_targets_require_completed_front_and_special_settlement(self):
        import time
        for mid in (2008,2009,2010,2011,2012,2023):
            calls=[]
            def send(route,body):
                calls.append((route,copy.deepcopy(body)))
                if route==m.CREATE:return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[]}}
                if route==m.SPECIAL_REWARD:return {'code':200,'add':{'items':[{'id':102000015,'count':2}]}}
                return {'code':200}
            resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[{'id':2007,'remaining':5,'used':0,'limit':5,'period':'daily','poolId':'quota:2007'},{'id':2023,'remaining':1,'used':0,'limit':1,'period':'daily','poolId':'quota:2023'}]}
            t=m.MaterialTrial();r=request();r['mapId']=mid
            with self.assertRaises(ValueError):t.begin(r,lambda *_:self.fail('target without front'),resources)
            front=request();front['mapId']=2007
            self.assertEqual(t.begin(front,send,resources)['status'],'entered');self.assertEqual(t.settle(front['runId'],send)['status'],'confirmed')
            self.assertEqual(t.begin(r,send,resources)['status'],'entered');reply=t.settle(r['runId'],send)
            self.assertEqual(reply['status'],'confirmed');self.assertEqual(reply['drops'][0]['quantity'],2)
            self.assertEqual(calls[2][1]['completed'],0)
            target_settle=[body for route,body in calls if route==m.SETTLE][-1]
            self.assertNotIn('completed',target_settle)
            self.assertEqual(calls[-1],(m.SPECIAL_REWARD,{'id':mid}))
            t.settle(r['runId'],lambda *_:self.fail('target settlement replay'))
    def test_spiral_bag_rejection_can_be_restarted_without_replaying_the_rejected_round(self):
        import time
        resources={'observedAt':int(time.time()*1000),'values':{},
                   'quotas':[dict(id=2007,remaining=5,used=0,limit=5,period='daily',poolId='quota:2007')]}
        trial=m.MaterialTrial()

        def send(route,body):
            if route==m.CREATE:
                return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[]}}
            if route==m.SPECIAL_REWARD:
                return {'code':200,'add':{'items':[{'id':102000015,'count':2}]}}
            return {'code':200}

        def front():
            start=request()|{'mapId':2007,'doNotClear':False,'reserveStamina':999}
            self.assertEqual(trial.begin(start,send,resources)['status'],'entered')
            self.assertEqual(trial.settle(start['runId'],send)['status'],'confirmed')

        front()
        target=request()|{'mapId':2008,'doNotClear':False}
        calls=[]
        def reject(route,body):
            calls.append(route)
            return {'code':500,'error':'背包空间不足'}
        rejected=trial.begin(target,reject,resources)
        self.assertEqual((rejected['status'],rejected['error']),('rejected','BagSpaceInsufficient'))
        self.assertEqual(trial.settle(target['runId'],reject),rejected)
        self.assertEqual(calls,[m.CREATE])
        front()
        self.assertEqual(trial.begin(target,reject,resources),rejected)
        self.assertEqual(calls,[m.CREATE])
        retry=target|{'runId':str(uuid.uuid4())}
        self.assertEqual(trial.begin(retry,send,resources)['status'],'entered')
        self.assertEqual(trial.settle(retry['runId'],send)['drops'][0]['quantity'],2)

    def test_standalone_spiral_preserves_modes_and_no_reentry_callback_for_all_targets(self):
        import time
        for mid in (2008,2009,2010,2011,2012,2023):
            for non_clear in (True,False):
                calls=[]
                resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[dict(id=2007,remaining=5,used=0,limit=5,period='daily',poolId='quota:2007'),dict(id=2023,remaining=1,used=0,limit=1,period='daily',poolId='quota:2023')]}
                def send(route,body):
                    calls.append((route,copy.deepcopy(body)))
                    if route==m.CREATE:
                        self.assertIs(type(body['mid']),int)
                        return {'code':200,'drops':{'id':body['mid'],'copyId':1,'newDrops':[]}}
                    if route==m.SPECIAL_REWARD:return {'code':200,'add':{'items':[{'id':102000015,'count':2}]}}
                    return {'code':200}
                trial=m.MaterialTrial();front=request();front.update(mapId=2007,doNotClear=non_clear)
                child=request();child.update(mapId=mid,doNotClear=non_clear)
                trial.begin(front,send,resources);trial.settle(front['runId'],send)
                self.assertEqual(calls[-1][1]['completed'],0 if non_clear else 16777217)
                self.assertEqual(trial.begin(child,send,resources)['status'],'entered')
                trial.begin(child,lambda *_:self.fail('duplicate entry'),resources)
                self.assertEqual(trial.settle(child['runId'],send)['status'],'confirmed')
                self.assertNotIn('completed',[b for r,b in calls if r==m.SETTLE][-1])
                self.assertEqual([r for r,b in calls],[m.CREATE,m.FINISH,m.SETTLE,m.CREATE]+[m.BOSS]*m.MAP_RULES[mid]['bossNotices']+[m.FINISH,m.SETTLE,m.SPECIAL_REWARD])
    def test_rejected_boss_notice_does_not_replace_final_settlement_verdict(self):
        calls=[]
        def send(route,body):
            calls.append(route)
            if route==m.CREATE:
                value=entry();value['drops']['id']=5;return value
            return {'code':500}
        t=m.MaterialTrial();r=request();r['mapId']=5
        self.assertEqual(t.begin(r,send)['status'],'entered');self.assertEqual(t.settle(r['runId'],send)['status'],'uncertain')
        self.assertEqual(calls,[m.CREATE]+[m.BOSS]*m.MAP_RULES[5]['bossNotices']+[m.FINISH,m.SETTLE])
        t.settle(r['runId'],lambda *_:self.fail('settlement replay'))
    def test_added_mainline_maps_follow_exact_existing_round_sequence(self):
        for mid in (1,56,57):
            calls=[]
            def send(route,body):
                calls.append((route,copy.deepcopy(body)))
                if route==m.CREATE:
                    response=entry();response['drops']['id']=mid;return response
                return {'code':200}
            t=m.MaterialTrial();r=request();r['mapId']=mid
            self.assertEqual(t.begin(r,send)['status'],'entered')
            self.assertEqual(t.settle(r['runId'],send)['status'],'confirmed')
            self.assertEqual([c[0] for c in calls],[m.CREATE,m.FINISH,m.SETTLE])
            self.assertEqual(calls[0][1],{'mid':mid,'costGem':0})
            self.assertEqual(calls[1][1],{'dungeonId':mid})
    def test_multiple_confirmed_maps_reuse_connection_but_old_run_ids_never_replay(self):
        calls=[]
        def send(route,body):
            calls.append((route,copy.deepcopy(body)))
            if route==m.CREATE:
                result=entry();result['drops']['id']=body['mid'];return result
            return {'code':200}
        t=m.MaterialTrial();first=request();first['mapId']=59
        self.assertEqual(t.begin(first,send)['status'],'entered');self.assertEqual(t.settle(first['runId'],send)['status'],'confirmed')
        for mid in (60,61,62):
            r=request();r['mapId']=mid
            self.assertEqual(t.begin(r,send)['mapId'],mid);self.assertEqual(t.settle(r['runId'],send)['status'],'confirmed')
        self.assertEqual(t.begin(first,send)['mapId'],59);self.assertEqual(t.settle(first['runId'],send)['status'],'confirmed')
        self.assertEqual(len(calls),12)
        self.assertEqual([body['mid'] for route,body in calls if route==m.CREATE],[59,60,61,62])
        self.assertEqual([body['dungeonId'] for route,body in calls if route==m.FINISH],[59,60,61,62])
    def test_uncertain_round_blocks_new_round_even_with_new_uuid(self):
        t=m.MaterialTrial();r=request();t.begin(r,lambda *_:entry());t.settle(r['runId'],lambda *_:{'code':500})
        with self.assertRaises(ValueError):t.begin(request(),lambda *_:self.fail('uncertain replay'))
    def material_entry(self):
        value=entry();value['drops']['newDrops']=[
            {'monsterId':1412,'index':0,'item':{'102000015':[10001,10002],'103000015':[10003]}},
            {'monsterId':1413,'index':1,'item':{'102000015':[10004],'104000015':[10005]}}]
        return value
    def test_drops_publish_only_after_confirmation_and_ignore_final_inventory_counts(self):
        value=self.material_entry();t=m.MaterialTrial();r=request()
        self.assertIsNone(t.begin(r,lambda *_:value)['drops'])
        result=t.settle(r['runId'],lambda *_:{'code':200,'add':{'newItem':[{'id':102000015,'count':98765}]}})
        self.assertEqual(result['drops'],[
            {'itemId':102000015,'name':'桃木枝','quantity':3},
            {'itemId':103000015,'name':'丹霞土','quantity':1},
            {'itemId':104000015,'name':'赤焰葛','quantity':1}])
        self.assertEqual(t.settle(r['runId'],lambda *_:self.fail('replayed'))['drops'],result['drops'])
    def test_empty_add_does_not_erase_confirmed_selected_materials(self):
        value=self.material_entry();t=m.MaterialTrial();r=request();t.begin(r,lambda *_:value)
        self.assertEqual(t.settle(r['runId'],lambda *_:{'code':200,'add':{'newItem':[]}})['drops'][0]['quantity'],3)
    def test_rejected_or_lost_settlement_never_exposes_assigned_drops_as_gained(self):
        for lost in (False,True):
            t=m.MaterialTrial();r=request();t.begin(r,lambda *_:self.material_entry())
            def send(*_):
                if lost:raise TimeoutError()
                return {'code':500}
            self.assertIsNone(t.settle(r['runId'],send)['drops'])
    def test_unknown_item_uses_numeric_fallback_not_guessed_material_name(self):
        value=self.material_entry();value['drops']['newDrops'][0]['item']={'4294967295':[10001]}
        drops=m.picked_materials(value,m.prepare_settlement(value))
        self.assertEqual(drops[0],{'itemId':4294967295,'name':'未识别物品（4294967295）','quantity':1})
    def test_repeated_assignment_marks_detail_unknown_without_changing_settlement(self):
        value=self.material_entry();value['drops']['newDrops'][0]['item']['102000015']=[10001,10001]
        self.assertIsNone(m.picked_materials(value,m.prepare_settlement(value)))
    def test_empty_picks_are_distinct_from_missing_details(self):
        value=entry();value['drops']['newDrops']=[]
        self.assertEqual(m.picked_materials(value,m.prepare_settlement(value)),[])
        self.assertIsNone(m.picked_materials({},{}))
    def test_session_pending_round_blocks_resource_reconnect_until_settlement(self):
        import official_game_backend as b
        from test_official_game_backend import FakeConnection, fixture_entry_version
        class Connection(FakeConnection):
            def request(self,route,body=None,timeout=20):
                if route in (m.CREATE,m.FINISH,m.SETTLE):
                    self.calls.append((route,copy.deepcopy(body)))
                    return entry() if route==m.CREATE else {'code':200,'add':{'newItem':[]}}
                return super().request(route,body,timeout)
        Connection.created=[];Connection.scene_id='object-for-slot-2';Connection.reject=None
        s=b.OfficialGameSession(Connection, version_resolver=fixture_entry_version)
        try:
            s.connect({'uid':'123','userName':'synthetic','displayName':'x','token':'synthetic','userAgent':'test'});s.select(1)
            r=request();self.assertEqual(s.command(r)['trial']['status'],'entered')
            current=s.connection
            with self.assertRaisesRegex(b.BackendError,'OperationInProgress'):s.read_resources(True)
            with self.assertRaisesRegex(b.BackendError,'OperationInProgress'):s.command({'command':'refresh'})
            self.assertIs(s.connection,current)
            self.assertEqual(s.command({'command':'material-settle','runId':r['runId']})['trial']['status'],'confirmed')
            self.assertEqual(s.read_resources(True)['selectedRid'],1)
        finally:s.disconnect()
    def test_payload_uses_only_assigned_drops_and_never_clears_or_spends(self):
        payload=m.prepare_settlement(entry())
        self.assertEqual(payload['completed'],0)
        self.assertEqual(payload['copyId'],123)
        self.assertEqual(payload['mobIds'],[1412])
        self.assertEqual(payload['killMonsters'],['1412_0'])
        self.assertEqual(payload['pickItems'],['10001','10002','assigned-equipment'])
        self.assertNotIn('costGem',payload)
    def test_duplicate_begin_and_settle_never_repeat_network_mutations(self):
        calls=[]
        def send(route,body):
            calls.append((route,copy.deepcopy(body)))
            return entry() if route==m.CREATE else {'code':200,'add':{'newItem':[{'id':1}]}}
        trial=m.MaterialTrial();r=request()
        self.assertEqual(trial.begin(r,send)['status'],'entered')
        self.assertEqual(trial.begin(r,send)['status'],'entered')
        self.assertEqual(trial.settle(r['runId'],send)['status'],'confirmed')
        self.assertEqual(trial.settle(r['runId'],send)['rewardRows'],1)
        self.assertEqual([x[0] for x in calls],[m.CREATE,m.FINISH,m.SETTLE])
        self.assertEqual(calls[0][1],{'mid':60,'costGem':0})
        self.assertEqual(calls[1][1],{'dungeonId':60})
    def test_unsupported_options_never_reach_server(self):
        for update in ({'mapId':2003},{'mapId':True},{'allowPointCurrency':'true'},{'arbitraryRoute':'x'}):
            r=request();r.update(update)
            with self.assertRaises(ValueError):m.MaterialTrial().begin(r,lambda *_:self.fail('network reached'))
    def test_malformed_or_other_map_drops_stop_without_settlement(self):
        for bad in ({'code':200}, {'code':200,'drops':{'id':513}}, {'code':200,'drops':{'copyId':1,'newDrops':False}}):
            calls=[];t=m.MaterialTrial();r=request()
            self.assertEqual(t.begin(r,lambda route,body:(calls.append(route) or bad))['status'],'uncertain')
            self.assertEqual(t.settle(r['runId'],lambda *_:self.fail('settled malformed drops'))['status'],'uncertain')
            self.assertEqual(calls,[m.CREATE])
    def test_lost_settlement_never_retries_or_reports_success(self):
        t=m.MaterialTrial();r=request();t.begin(r,lambda *_:entry());count=0
        def send(*_):
            nonlocal count
            count+=1;raise TimeoutError()
        self.assertEqual(t.settle(r['runId'],send)['status'],'uncertain')
        self.assertEqual(t.settle(r['runId'],send)['status'],'uncertain')
        self.assertEqual(count,1)
    def test_accepted_settlement_without_reward_details_does_not_invent_zero(self):
        t=m.MaterialTrial();r=request();t.begin(r,lambda *_:entry())
        result=t.settle(r['runId'],lambda *_:{'code':200})
        self.assertEqual(result['status'],'confirmed');self.assertIsNone(result['rewardRows'])
    def test_wrong_run_cannot_settle_or_replace_pending_round(self):
        t=m.MaterialTrial();r=request();t.begin(r,lambda *_:entry())
        with self.assertRaises(ValueError):t.settle(str(uuid.uuid4()),lambda *_:self.fail('wrong run sent'))
        with self.assertRaises(ValueError):t.begin(request(),lambda *_:self.fail('second run sent'))
    def test_entry_rejection_is_distinct_from_uncertain_settlement(self):
        t=m.MaterialTrial();r=request()
        self.assertEqual(t.begin(r,lambda *_:{'code':500})['status'],'rejected')
        self.assertEqual(t.settle(r['runId'],lambda *_:self.fail('rejected entry settled'))['status'],'rejected')
    def test_boolean_and_object_identifiers_are_not_numbers(self):
        for update in ({'monsterId':True},{'monsterId':{}},{'index':True}):
            value=entry();value['drops']['newDrops'][0].update(update)
            with self.assertRaises(ValueError):m.prepare_settlement(value)
    def test_original_loop_keeps_server_rows_once_without_count_expansion(self):
        value=entry();value['drops']['newDrops']*=2
        value['drops']['newDrops'][0]['count']=5
        result=m.prepare_settlement(value)
        self.assertEqual(result['killMonsters'],['1412_0','1412_0'])
        self.assertEqual(len(result['pickItems']),6)
    def test_original_text_accessor_accepts_numeric_strings_and_double_ids(self):
        for monster,index,copy_id in [('1412','0','123'),(1412.0,0.0,123.0),('1412','assigned-index',123)]:
            value=entry();value['drops']['copyId']=copy_id;value['drops']['id']='60'
            value['drops']['newDrops'][0].update(monsterId=monster,index=index)
            result=m.prepare_settlement(value)
            self.assertEqual(result['copyId'],123);self.assertEqual(result['mobIds'],[1412])
            self.assertEqual(result['killMonsters'],['1412_'+('assigned-index' if index=='assigned-index' else '0')])
    def test_missing_text_index_matches_original_empty_text_getter(self):
        value=entry();del value['drops']['newDrops'][0]['index']
        self.assertEqual(m.prepare_settlement(value)['killMonsters'],['1412_'])
    def test_null_and_empty_drop_categories_match_original_zero_length_loops(self):
        value=entry();row=value['drops']['newDrops'][0]
        row.update(item=None,petCrystal=[],feather={},soul={'empty':[]},equip={'empty':None})
        self.assertEqual(m.prepare_settlement(value)['pickItems'],[])
    def test_original_item_key_exclusions_and_first_equipment_entry(self):
        value=entry();row=value['drops']['newDrops'][0]
        row['item']={'120100001':[99],'normal':[10.0,11]}
        row['petCrystal']={'181000001':[99],'normal':[12]}
        row['equip']={'equipment':['assigned-first','unused-second']}
        self.assertEqual(m.prepare_settlement(value)['pickItems'],['10','11','12','assigned-first'])
    def test_empty_server_drop_list_does_not_invent_monsters_or_picks(self):
        value=entry();value['drops']['newDrops']=[]
        result=m.prepare_settlement(value)
        self.assertEqual(result['mobIds'],[]);self.assertEqual(result['pickItems'],[])
        self.assertEqual(result['completed'],0)
    def test_second_character_uses_original_integer_comparison_not_string_truthiness(self):
        value=entry();value['drops']['role2']='0'
        self.assertIn('propertyP2Total',m.prepare_settlement(value))
        value['drops']['role2']='2005'
        self.assertIn('propertyP2Str',m.prepare_settlement(value))
    def test_rejected_finish_notice_still_submits_final_settlement_exactly_once(self):
        calls=[]
        def send(route,body):
            calls.append(route)
            return entry() if route==m.CREATE else {'code':500}
        t=m.MaterialTrial();r=request()
        self.assertEqual(t.begin(r,send)['status'],'entered')
        self.assertEqual(t.settle(r['runId'],send)['status'],'uncertain')
        self.assertEqual(calls,[m.CREATE,m.FINISH,m.SETTLE])
    def test_exact_payload_matches_original_template_and_stack_replacement_fixture(self):
        import json
        fixture=json.loads((Path(__file__).parent/'original-map60-settlement-fixture.json').read_text(encoding='utf-8'))
        with patch.object(m.random,'randint',return_value=fixture['hitCombo']):
            self.assertEqual(m.prepare_settlement(fixture['entry']),fixture['expected'])

if __name__=='__main__':unittest.main()

