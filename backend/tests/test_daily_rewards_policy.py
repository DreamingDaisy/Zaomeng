import unittest,uuid
from unittest.mock import patch
from test_daily_operations import job,Context,options
from daily_operations import theme
import daily_runtime as d

class DailyRewardsPolicyTests(unittest.TestCase):
    def test_all_four_theme_rotations_and_each_position_match_source_tables(self):
        expected={1:[2071,2072,2073,2117],2:[2068,2069,2070,2116],3:[2077,2078,2079,2119],4:[2074,2075,2076,2118]}
        for rotation,maps in expected.items():
            for target,mid in enumerate(maps):
                j=job('RCP-014');j.values['target']=target;j.ctx.reply=lambda *_:{'code':200,'id':rotation}
                calls=[];j.battle=lambda p,entrance=0:calls.append(p);theme(j)
                self.assertEqual(calls,[[mid]])
        j=job('RCP-014');j.ctx.reply=lambda *_:{'code':200,'id':999};calls=[];j.battle=lambda p:calls.append(p)
        with self.assertRaises(d.Condition):theme(j)
        self.assertEqual(calls,[])

    def test_pet_and_arena_grants_are_structured_not_wallet_totals_or_deltas(self):
        for pet,identity in [(False,'BTN-370062311'),(True,'BTN-370062317')]:
            for amount in (100,150,200):
                j=job(identity,'action',options=options(count=2));j.prepare();coin='petArenaCoin' if pet else 'arenaCoin';grant='addPetArenaCoin' if pet else 'addArenaCoin'
                j.ctx.record[coin]=10000
                j.ctx.reply=lambda r,b:{'code':200,'rivalInfo':[{'recordId':'rival','uid':23,'rid':2}]} if r.startswith('rank.') else {'code':200,grant:amount,coin:10000+amount}
                with patch('daily_competition.time.sleep'):
                    first=j.execute(0,str(uuid.uuid4()));second=j.execute(1,str(uuid.uuid4()))
                expected=[{'resource':'pet-arena-points' if pet else 'arena-coins','amount':amount}]
                self.assertEqual(first['gains'],expected);self.assertEqual(second['gains'],expected)
                self.assertEqual(first['status'],'confirmed')

    def test_soul_donation_auto_allows_zero_legacy_budget_and_no_points(self):
        j=job('BTN-370062312','action',options=options(allowSouls=False,soulBudget=0));j.prepare()
        j.ctx.reply=lambda *_:{'code':200,'spirit':j.ctx.resources['values']['souls']-1000}
        result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual(result['status'],'confirmed');self.assertEqual(result['pointsSpent'],0)
        self.assertEqual(result['costs'],[{'resource':'souls','amount':1000}])

    def test_free_arena_success_needs_no_late_resource_readback(self):
        j=job('BTN-370062317','action');j.prepare()
        j.ctx.reply=lambda r,b:{'code':200,'rivalInfo':[{'recordId':'rival','uid':23,'rid':2}]} if r.startswith('rank.') else {'code':200,'addPetArenaCoin':200}
        reads=[]
        def refresh():
            reads.append(1)
            if len(reads)>1:raise d.Uncertain()
            return j.ctx.resources
        j.ctx.refresh=refresh
        with patch('daily_competition.time.sleep'):result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual(result['status'],'confirmed');self.assertEqual(reads,[]);self.assertEqual(result['gains'],[{'resource':'pet-arena-points','amount':200}])
