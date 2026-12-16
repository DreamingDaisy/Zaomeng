"""Audited fixed dungeon/activity workflows; no arbitrary RPC surface.

Legacy references: create 0x42fdb3/0x42febd, assigned drops 0x4305f8+
and completed=0 substitution 0x435afc..0x435d50. Only server-assigned drop
identifiers are returned, not invented rewards or special-map branches.
"""
import uuid
import math
import random
import time
import json
from pathlib import Path
from collections import Counter
from point_costs import price_for,observe_charge

# Public game configuration only: never use a server-provided name as UI text.
ITEM_NAMES = json.loads((Path(__file__).with_name('drop-item-names.json')).read_text(encoding='utf-8'))['items']

CREATE = 'scene.copyHandler.createSinglePlayerCopy'
SETTLE = 'scene.copyHandler.syncDropInfoNew'
FINISH = 'scene.copyHandler.finishDungeon'
MAP_RULES = {row['mapId']:row for row in json.loads(Path(__file__).with_name('mainline-execution-maps.json').read_text(encoding='utf-8'))}
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('nightmare-execution-maps.json').read_text(encoding='utf-8'))})
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('theme-execution-maps.json').read_text(encoding='utf-8'))})
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('limited-execution-maps.json').read_text(encoding='utf-8'))})
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('rohan-execution-maps.json').read_text(encoding='utf-8'))})
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('spiral-execution-maps.json').read_text(encoding='utf-8'))})
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('mythic-execution-maps.json').read_text(encoding='utf-8'))})
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('special-farming-maps.json').read_text(encoding='utf-8'))})
SPECIAL_ENTRANCES = {row['controlId']:row for row in json.loads(Path(__file__).with_name('special-farming-entrances.json').read_text(encoding='utf-8'))}
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('companion-execution-maps.json').read_text(encoding='utf-8'))})
SPECIAL_ENTRANCES.update({row['controlId']:row for row in json.loads(Path(__file__).with_name('companion-execution-entrances.json').read_text(encoding='utf-8'))})
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('guardian-ancient-forest-execution-maps.json').read_text(encoding='utf-8'))})
SPECIAL_ENTRANCES.update({row['controlId']:row for row in json.loads(Path(__file__).with_name('guardian-ancient-forest-entrances.json').read_text(encoding='utf-8'))})
MAP_RULES.update({row['mapId']:row for row in json.loads(Path(__file__).with_name('activity-execution-maps.json').read_text(encoding='utf-8'))})
SPECIAL_ENTRANCES.update({row['controlId']:row for row in json.loads(Path(__file__).with_name('activity-execution-entrances.json').read_text(encoding='utf-8'))})
SUPPORTED_MAPS = set(MAP_RULES)
SPECIAL_REWARD = 'scene.copyHandler.getSpecialDrop'
BOSS = 'scene.copyHandler.bossDead'
EXTRA_ROUTES=frozenset(('scene.playerFourthHandler.petTrainReward','scene.holidayHandler.getPanTaoActInfo',
    'scene.onlineCopyHandler.openZhuXieChallenge','scene.onlineCopyHandler.endZhuXieChallenge','scene.mapHandler.exit',
    'scene.copyHandler.getDumpActRewards','scene.copyHandler.getDungeonTreasure','scene.copyHandler.getGuCangRewards',
    'scene.copyHandler.getXianJinDungeonRewards','scene.playerHandler.useItem1'))
PET_TRAIN_REWARD = 'scene.playerFourthHandler.petTrainReward'

def is_bag_space_rejection(reply):
    # The legacy linked-copy wrapper displays the server's error on code 500.
    # Recognize the observed reason without returning arbitrary server text.
    return isinstance(reply,dict) and reply.get('code')==500 and reply.get('error')=='背包空间不足'

def legacy_uint(value):
    """The EXE's JSON accessors accept numeric text as well as JSON numbers.

    0x50bbf9 -> 0x50bc6b converts scalar nodes to text; the farming code uses
    that accessor at 0x43080a/0x4308b7, not a JSON-integer-only assertion.
    Retain bounds, but do not reject legitimate textual or integral-double IDs.
    """
    if isinstance(value,str) and value.isascii() and value.isdecimal() and len(value)<=16:
        value=int(value)
    elif type(value) is float and math.isfinite(value) and value.is_integer():
        value=int(value)
    if type(value) is not int or not 0<=value<=0xffffffff:raise ValueError('numeric identifier')
    return value

def legacy_index(value):
    # The original text getter returns an empty string for a missing/null node
    # (0x50bc82..0x50bc91), and preserves string indices rather than requiring int.
    if value is None:return ''
    if isinstance(value,str) and len(value)<=128 and all(ord(c)>=32 for c in value):return value
    return str(legacy_uint(value))

def scalar(value):
    if type(value) is float and math.isfinite(value) and value.is_integer():value=int(value)
    # The original wraps every picked scalar in JSON quotes (0x4318dd and
    # 0x430cf6). Even a numeric assigned pick ID is sent as a string.
    if type(value) is int and 0 <= value <= 0xffffffff:return str(value)
    if isinstance(value,str) and 0 < len(value) <= 128 and all(ord(c)>=32 for c in value):return value
    raise ValueError('drop identifier')

def prepare_settlement(reply, map_id=60, do_not_clear=True, rules=None):
    rules = MAP_RULES if rules is None else rules
    if not isinstance(reply,dict) or reply.get('code')!=200:raise ValueError('entry')
    drops=reply.get('drops')
    if not isinstance(drops,dict):raise ValueError('drops')
    copy_id=legacy_uint(drops.get('copyId'));rows=drops.get('newDrops')
    if not isinstance(rows,list) or len(rows)>2000:
        raise ValueError('drop envelope')
    # If the server identifies the map, it must be the supported one.
    if map_id not in rules:raise ValueError('unsupported map')
    if 'id' in drops and legacy_uint(drops['id'])!=map_id:raise ValueError('map identity')
    mobs=[];kills=[];picks=[]
    for row in rows:
        if not isinstance(row,dict):raise ValueError('drop row')
        monster,index=legacy_uint(row.get('monsterId')),legacy_index(row.get('index'))
        # The original iterates each supplied row once. Its client-side count
        # bookkeeping is not a reason to reject or multiply the server's rows.
        monster_text=row['monsterId'] if isinstance(row['monsterId'],str) else str(monster)
        mob=f'{monster_text}_{index}'
        mobs.append(mob);kills.append(monster)
        for key in ('feather','soul','item','petCrystal','equip'):
            group=row.get(key)
            if group is None or group==[]:continue
            if not isinstance(group,dict) or len(group)>1000:raise ValueError('drop category')
            for item_key,values in group.items():
                # Same exclusions as the two original item/petCrystal loops,
                # 0x431683..0x431884 and 0x431efb..0x4320fc.
                if key in ('item','petCrystal') and any(s in str(item_key) for s in ('12010000','12020000','12030000','181000001')):continue
                if values is None:continue
                if not isinstance(values,list) or len(values)>1000:raise ValueError('drop list')
                chosen=values if key in ('item','petCrystal') else values[:1]
                picks.extend(scalar(value) for value in chosen)
                if len(picks)>10000:raise ValueError('drop bound')
    # Follow the actual template replacements, not the English field names:
    # [ebp-0x64] comes from array -0x40 (monster_index) and replaces 击败野怪;
    # [ebp-0x6c] comes from array -0x50 (monsterId) and replaces 掉落ID.
    # 0x432c8d..0x432d17 -> 0x4359ad..0x4359d8.
    if rules[map_id].get('settlementProfile')=='three-stars':
        # Actual legacy branches0x427345 and0x42b898..0x42bbde:
        # these mini-games use sampled server-assigned targets, not the normal
        # full-drop list. Their ordinary pickItems list is explicitly cleared.
        count=len(rows)
        if map_id==2003:count=max(0,count-random.randint(30,50))
        chosen=[rows[random.randint(0,count-1)] for _ in range(count)]
        kills=[legacy_uint(row['monsterId']) for row in chosen]
        mobs=[f"{row['monsterId']}_{legacy_index(row['index'])}" for row in chosen]
        picks=[]
    payload={'pickExp':0,'copyId':copy_id,'completed':0 if do_not_clear else 16777217,'pickSp':0,'pickItems':picks,
        'propertyP1Str':'0;0;0;0;0;0','killMonsters':mobs,'hitCombo':random.randint(1,100),
        'mobIds':kills,'currentEXP':0}
    try:second=legacy_uint(drops.get('role2') or 0)>0
    except ValueError:second=False
    if second:payload['propertyP2Str']='0;0;0;0;0;0'
    else:payload['propertyP2Total']=0
    if rules[map_id].get('omitCompleted'):payload.pop('completed')
    if rules[map_id].get('scoreRange'):
        payload['score']=random.randint(*rules[map_id]['scoreRange'])
    return payload

def result_summary(reply):
    if not isinstance(reply,dict) or reply.get('code')!=200:return None
    # code 200 confirms the settlement only; missing reward data never means
    # zero drops or an inferred inventory increase.
    add=reply.get('add');count=None
    if isinstance(add,dict) and any(k in add for k in ('newItem','newEquips','newSouls','newFeatherInfo')):
        groups=[add.get(k,[]) for k in ('newItem','newEquips','newSouls','newFeatherInfo')]
        if all(isinstance(g,list) and len(g)<=10000 for g in groups):count=sum(map(len,groups))
    return count

def picked_materials(reply, payload):
    """Project this round's selected unit drops, not final inventory stack counts.

    The original item/petCrystal loops select each assigned scalar separately;
    feather/soul/equip select the first scalar. Keep the exact same exclusions
    and selection by matching the prepared pickItems multiset. Only publish
    this projection after syncDropInfoNew returns 200 (client method 6114).
    add.newEquips/newSouls are replacement inventory records (method 6115),
    so their count fields must never be interpreted as this round's gain.
    """
    try:
        remaining=Counter(payload['pickItems']); totals=Counter();seen=set()
        for row in reply['drops']['newDrops']:
            for kind in ('feather','soul','item','petCrystal','equip'):
                group=row.get(kind)
                if not isinstance(group,dict):continue
                for item_id,values in group.items():
                    if not isinstance(values,list):continue
                    if kind in ('item','petCrystal') and any(s in str(item_id) for s in ('12010000','12020000','12030000','181000001')):continue
                    for value in (values if kind in ('item','petCrystal') else values[:1]):
                        pick=scalar(value)
                        if remaining[pick]<=0:continue
                        # Ambiguous/repeated assignments cannot produce an exact total.
                        if pick in seen:raise ValueError('repeated pick')
                        seen.add(pick);remaining[pick]-=1
                        item=legacy_uint(item_id)
                        if not item:raise ValueError('item identity')
                        totals[item]+=1
        if any(remaining.values()) or len(totals)>128:raise ValueError('incomplete projection')
        return [{'itemId':item,'name':ITEM_NAMES.get(str(item),f'未识别物品（{item}）'),'quantity':quantity}
                for item,quantity in totals.items()]
    except (ValueError,KeyError,TypeError):return None

def settled_materials(reply, pending, picked_ids):
    """Original 0x438e0e/0x438ed1/0x438fe4 reads add.newEquips.

    Equipment rows carry a unique entityId and a configuration id. Count
    unique equipment entities, never a stack's final count (SyncDropCmd 6115).
    Entry pick IDs can name the same entities: those are already in pending.
    Return the verified drops and whether any details are still unread.
    """
    if not isinstance(reply,dict) or reply.get('code')!=200:return None, True
    add=reply.get('add')
    if add is None:return pending, pending is None
    if not isinstance(add,dict):return None, True
    try:
        totals=Counter({row['itemId']:row['quantity'] for row in pending or []})
        equips=add.get('newEquips',[])
        if not isinstance(equips,list) or len(equips)>10000:raise ValueError('equipment envelope')
        seen={}
        for row in equips:
            if not isinstance(row,dict):raise ValueError('equipment row')
            entity=scalar(row.get('entityId'));item=legacy_uint(row.get('id'))
            if not item:raise ValueError('equipment id')
            if entity in seen:
                if seen[entity]!=item:raise ValueError('conflicting equipment')
                continue
            seen[entity]=item
            if entity not in picked_ids:totals[item]+=1
        if pending is None or len(totals)>128 or sum(totals.values())>10000:return None, True
    except (ValueError,KeyError,TypeError):return None, True

    unread = any(add.get(key) for key in ('newItems','items','newSouls','newFeatherInfo','newPetCrystal'))
    # A replacement stack for an assigned item supplies no additional quantity.
    # Changes for other items show that the verified list may be incomplete.
    stacks = add.get('newItem')
    if stacks:
        try:
            unread = unread or not isinstance(stacks, list) or any(legacy_uint(row['id']) not in totals for row in stacks)
        except (ValueError, KeyError, TypeError):
            unread = True
    if unread and not totals:
        return None, True
    return [{'itemId':item,'name':ITEM_NAMES.get(str(item),f'未识别物品（{item}）'),'quantity':n}
            for item,n in totals.items()], unread

def special_materials(base, reply):
    # Original 0x4367df / 0x436d3e requests {id: mid}; the following
    # loops read add.items[].id/count as reward increments, not bag totals.
    try:
        items=reply['add']['items']
        if not isinstance(items,list) or len(items)>10000:return None
        totals=Counter({d['itemId']:d['quantity'] for d in base or []})
        for row in items:
            item=legacy_uint(row['id']);count=legacy_uint(row['count'])
            if item<=0 or not 0<count<=10000:return None
            totals[item]+=count
        if base is None or len(totals)>128 or sum(totals.values())>10000:return None
        return [{'itemId':i,'name':ITEM_NAMES.get(str(i),f'未识别物品（{i}）'),'quantity':n} for i,n in totals.items()]
    except (KeyError,TypeError,ValueError):return None

def training_materials(base, reply):
    # The original petTrainReward branch reads top-level items[].id/count;
    # those are reward increments. Do not substitute replacement bag stacks.
    if not isinstance(reply,dict) or reply.get('code')!=200:return None
    return special_materials(base, {'add':{'items':reply.get('items')}})

class MaterialTrial:
    def __init__(self,trace=lambda *_args,**_kwargs:None,rules=None):
        self.rules = MAP_RULES if rules is None else rules
        self.trace=trace
        self.run_id=None;self.status=None;self.payload=None;self.error=None;self.reward_rows=None
        self.pending_drops=None;self.drops=None;self.unread_drops=False
        self.map_id=60;self.completed={};self.entrance_id=None
        self.resolved_activity=None;self.allow_activity_items=False;self.zhu_xie_current=None
        self.points_spent=0;self.point_status='free'
    def public(self):
        return {'runId':self.run_id,'status':self.status,'error':self.error,'rewardRows':self.reward_rows,'drops':self.drops,'mapId':self.map_id,'pointsSpent':self.points_spent,'pointStatus':self.point_status,
                'partialDropDetails':self.status=='confirmed' and bool(self.drops) and self.unread_drops}
    def resolve_activity(self,request,send):
        if set(request)-{'command','id','entranceId','variant'} or request.get('entranceId')!=371149055 or request.get('variant') not in ('normal','nightmare'):
            raise ValueError('activity selection')
        if self.status in ('entered','uncertain'):raise ValueError('round not confirmed')
        self.resolved_activity=None
        reply=send('scene.holidayHandler.getPanTaoActInfo',{'clear':1})
        if not isinstance(reply,dict) or reply.get('code')!=200:raise ValueError('activity unavailable')
        activity=reply.get('panTaoAct');events=activity.get('event') if isinstance(activity,dict) else None
        if not isinstance(events,list) or not events or not isinstance(events[0],str):raise ValueError('activity event')
        pair=events[0].split(';')
        if len(pair)!=2:raise ValueError('activity event pair')
        pair=tuple(legacy_uint(v) for v in pair)
        if pair not in ((2140,2141),(2174,2175)):raise ValueError('unverified activity maps')
        mid=pair[0 if request['variant']=='normal' else 1]
        self.resolved_activity=mid
        return mid
    def begin(self,request,send,resources=None,notice_send=None):
        run_id=request.get('runId')
        if not isinstance(run_id,str) or str(uuid.UUID(run_id))!=run_id:raise ValueError('run identity')
        if set(request)-{'command','id','runId','mapId','doNotClear','allowPointCurrency','reserveStamina','entranceId','allowActivityItems','pointBudget','expectedPointCost'} or type(request.get('mapId')) is not int or request['mapId'] not in self.rules or type(request.get('doNotClear')) is not bool or type(request.get('allowPointCurrency')) is not bool:
            raise ValueError('unsupported trial')
        allow_points=request['allowPointCurrency'];budget=request.get('pointBudget',0);expected=request.get('expectedPointCost',0)
        if type(budget) is not int or not 0<=budget<=2147483647 or type(expected) is not int or not 0<=expected<=10000 or not allow_points and expected>0:raise ValueError('point allowance')
        reserve=request.get('reserveStamina',0)
        if type(reserve) is not int or not 0<=reserve<=2147483647:raise ValueError('reserve')
        basket=request.get('allowActivityItems',False)
        if type(basket) is not bool or basket and request['mapId']!=2139:raise ValueError('activity item option')
        entrance_id=request.get('entranceId')
        entrance=None
        if 'entranceId' in request:
            if type(entrance_id) is not int or entrance_id not in SPECIAL_ENTRANCES:raise ValueError('special entrance')
            entrance=SPECIAL_ENTRANCES[entrance_id]
            if request['mapId'] not in entrance['phases']:raise ValueError('entrance map mismatch')
        elif self.rules[request['mapId']].get('requiresSpecialEntrance'):
            raise ValueError('special entrance required')
        if run_id in self.completed:return dict(self.completed[run_id])
        if self.run_id:
            if self.run_id==run_id:return self.public()
            # A refused entry can be started again with a new run ID after
            # the player frees space. The old ID still returns its rejection.
            bag_refused=self.status=='rejected' and self.error=='BagSpaceInsufficient'
            if (self.status!='confirmed' and not bag_refused) or len(self.completed)>=10000:
                raise ValueError('round not confirmed or run bound reached')
            self.completed[self.run_id]=self.public()
        if entrance:
            phase=entrance['phases'].index(request['mapId'])
            if phase>0 and not entrance.get('alternatives') and (self.map_id!=entrance['phases'][phase-1] or self.entrance_id!=entrance_id or self.status!='confirmed' or self.do_not_clear!=request['doNotClear']):
                raise ValueError('special previous phase not confirmed')
        target=self.rules[request['mapId']]
        if target.get('workflow')=='zhu-xie' and (allow_points or expected):raise ValueError('unsupported challenge points')
        covered_quota=target.get('requiresPrevious')==self.map_id and self.status=='confirmed' and self.rules[self.map_id].get('quotaPool')==target.get('quotaPool')
        if target.get('dynamicActivity') and self.resolved_activity!=request['mapId']:raise ValueError('activity not resolved')
        if target.get('workflow')=='zhu-xie' and request['doNotClear']:raise ValueError('challenge completion mode')
        if target.get('requiresPrevious') and (self.map_id!=target['requiresPrevious'] or self.status!='confirmed'):
            raise ValueError('preparation not confirmed')
        if target.get('continuation'):
            previous=target.get('previousMap')
            if previous is None:
                chain=next(row['phases'] for row in self.rules.values() if row.get('controlId')==target['controlId'] and not row.get('continuation'))
                previous=chain[chain.index(request['mapId'])-1]
            if self.map_id!=previous or self.status!='confirmed' or self.do_not_clear!=request['doNotClear']:
                raise ValueError('continuation without confirmed previous phase')
        self.entrance_id=entrance_id
        self.map_id=request['mapId'];self.do_not_clear=request['doNotClear'];self.pending_drops=None;self.drops=None;self.reward_rows=None;self.payload=None
        self.unread_drops=False
        self.run_id=run_id;self.status='uncertain';self.error='EntryUnconfirmed'
        self.points_spent=0;self.point_status='free'
        self.allow_activity_items=basket
        if target.get('dynamicActivity'):self.resolved_activity=None
        try:
            rule=self.rules[self.map_id]
            self.trace('TrialMap',stage='entry',mapId=self.map_id)
            def notice(route,body):
                try:reply=(notice_send or send)(route,body)
                except TimeoutError:
                    self.trace('TrialNoticePending',route=route,mapId=self.map_id)
                    return
                if not isinstance(reply,dict) or type(reply.get('code')) is not int:raise ValueError('notice reply format')
                if reply['code']!=200:self.trace('TrialNoticeRejected',route=route,code=reply['code'],mapId=self.map_id)
            point_cost=0
            cost=rule.get('staminaCost',0)
            if cost>0 or rule.get('quotaLimit',0)>0 or rule.get('workflow')=='zhu-xie':
                observed=resources.get('observedAt') if isinstance(resources,dict) else None
                if type(observed) is not int or not 0<=int(time.time()*1000)-observed<=120000:
                    self.status='rejected';self.error='ResourceUnverified';return self.public()
            if rule.get('workflow')=='zhu-xie':
                value=resources.get('values',{}).get('zhu-xie-current')
                if type(value) is not int or value<0:
                    self.status='rejected';self.error='ResourceUnverified';return self.public()
                if value>=8:
                    self.status='rejected';self.error='QuotaExhausted';return self.public()
                self.zhu_xie_current=value
                reply=send('scene.onlineCopyHandler.openZhuXieChallenge',{})
                if not isinstance(reply,dict) or reply.get('code')!=200:
                    if isinstance(reply,dict) and type(reply.get('code')) is int:self.status='rejected';self.error='EntryRejected'
                    return self.public()
                for route,body in [('scene.mapHandler.exit',{}),(BOSS,{'atk':random.randint(5,30),'skill':100})]:
                    reply=send(route,body)
                    if not isinstance(reply,dict) or reply.get('code')!=200:
                        self.error='SettlementRejected';return self.public()
                self.status='entered';self.error=None
                return self.public()
            if cost>0:
                value=resources.get('values',{}).get('stamina')
                if type(value) is not int or value<0:
                    self.status='rejected';self.error='ResourceUnverified';return self.public()
                if value-reserve<cost:
                    self.status='rejected';self.error='InsufficientStamina';return self.public()
            if rule.get('quotaLimit',0)>0:
                quotas=resources.get('quotas')
                matches=[q for q in quotas if isinstance(q,dict) and q.get('id')==rule.get('quotaId',self.map_id)] if isinstance(quotas,list) else []
                q=matches[0] if len(matches)==1 else {}
                if q.get('poolId')!=rule['quotaPool'] or q.get('limit')!=rule['quotaLimit'] or q.get('period')!=rule.get('quotaPeriod','daily') or type(q.get('used')) is not int or q['used']<0 or type(q.get('remaining')) is not int or q['remaining']!=max(0,q['limit']-q['used']):
                    self.status='rejected';self.error='ResourceUnverified';return self.public()
                if q['remaining']<=0 and not covered_quota:
                    price=price_for(rule,self.map_id)
                    if not allow_points or price is None:
                        self.status='rejected';self.error='QuotaExhausted';return self.public()
                    point_cost=price
                if rule.get('ownQuotaLimit',0)>0:
                    own=[q for q in quotas if q.get('id')==self.map_id]
                    own=own[0] if len(own)==1 else {}
                    if own.get('limit')!=rule['ownQuotaLimit'] or own.get('poolId')!='quota:'+str(self.map_id) or own.get('period')!='daily' or type(own.get('used')) is not int or own['used']<0 or type(own.get('remaining')) is not int or own['remaining']!=max(0,own['limit']-own['used']):
                        self.status='rejected';self.error='ResourceUnverified';return self.public()
                    if own['remaining']<=0:
                        self.status='rejected';self.error='QuotaExhausted';return self.public()
            if point_cost!=expected:
                self.status='rejected';self.error='PointQuoteChanged';return self.public()
            if point_cost:
                balance=resources.get('values',{}).get('points')
                if type(balance) is not int or balance<0:
                    self.status='rejected';self.error='ResourceUnverified';return self.public()
                if budget<point_cost:
                    self.status='rejected';self.error='PointBudgetExceeded';return self.public()
                if balance<point_cost:
                    self.status='rejected';self.error='InsufficientPoints';return self.public()
            pre_entered=False
            if rule.get('preEntryId'):
                prepared=send(CREATE,{'mid':rule['preEntryId'],'costGem':0})
                if not isinstance(prepared,dict) or prepared.get('code')!=200:
                    if isinstance(prepared,dict) and type(prepared.get('code')) is int:
                        self.status='rejected'
                        self.error='BagSpaceInsufficient' if is_bag_space_rejection(prepared) else 'EntryRejected'
                    return self.public()
                pre_entered=True
            before=resources.get('values',{}).get('points') if isinstance(resources,dict) else None
            if point_cost:self.points_spent=None;self.point_status='unknown'
            # legacy worker0x427135 passes its integer map argument to the
            # JSON integer setter0x50ea76. Older embedded packet transcripts
            # are not the runtime request builder.
            response=send(CREATE,{'mid':self.map_id,'costGem':1 if point_cost else 0})
            self.points_spent,self.point_status,after=observe_charge(response,before,point_cost)
            if after is not None and isinstance(resources,dict):resources.setdefault('values',{})['points']=after
            if isinstance(response,dict) and type(response.get('code')) is int and response['code']!=200:
                self.status='uncertain' if pre_entered else 'rejected'
                self.error='EntryUnconfirmed' if pre_entered else 'EntryRejected'
                if is_bag_space_rejection(response):self.error='BagSpaceInsufficient'
                return self.public()
            drops=response.get('drops') if isinstance(response,dict) else None
            rows=drops.get('newDrops') if isinstance(drops,dict) else None
            self.trace('TrialDropShape',format=type(rows).__name__,count=len(rows) if isinstance(rows,list) else 0)
            if isinstance(rows,list) and rows and isinstance(rows[0],dict):
                for key in ('item','petCrystal','feather','soul','equip'):
                    self.trace('TrialDropCategory',stage=key,format=type(rows[0].get(key)).__name__)
            try:self.payload=prepare_settlement(response,self.map_id,request['doNotClear'],self.rules)
            except ValueError as error:
                # These are fixed labels raised by this module, never server
                # error text or account/inventory content.
                self.trace('TrialDropRejected',reason=str(error))
                self.error='DropFormatUnsupported';return self.public()
            self.pending_drops=picked_materials(response,self.payload)
            for _ in range(self.rules[self.map_id].get('bossNotices',0)):
                self.error='SettlementUnconfirmed'
                notice(BOSS,rule.get('bossBody',{'skill':random.randint(1,100),'atk':random.randint(1,100)}))
            if rule.get('trainingBossNotice'):
                self.error='SettlementUnconfirmed'
                notice(BOSS,{})
            # The original calls finishDungeon even in non-clearing mode,
            # before the configured settlement delay. completed=0 is applied
            # later to syncDropInfoNew; it does not skip this preceding call.
            # The embedded map-60 record contains no bossDead calls (count=0).
            self.error='SettlementUnconfirmed'
            self.trace('Stage',stage='material-finish-notice')
            # Native0x429c81/0x429f47 frees notification replies without
            # inspecting code. Only syncDropInfoNew determines settlement.
            if not rule.get('skipFinishNotice'):notice(FINISH,{'dungeonId':self.map_id})
            self.status='entered';self.error=None
        except Exception as error:
            # A request may have reached the game. No retry and no false failure
            # implying that nothing happened. Details stay out of diagnostics.
            self.trace('TrialFailed',stage='entry',errorType=type(error).__name__,mapId=self.map_id)
            self.payload=None
        return self.public()
    def settle(self,run_id,send):
        if run_id in self.completed:return dict(self.completed[run_id])
        if run_id!=self.run_id:raise ValueError('run identity')
        if self.status!='entered':return self.public()
        payload=self.payload;self.payload=None
        self.status='uncertain';self.error='SettlementUnconfirmed'
        try:
            self.trace('TrialMap',stage='settlement',mapId=self.map_id)
            if self.rules[self.map_id].get('workflow')=='zhu-xie':
                response=send('scene.onlineCopyHandler.endZhuXieChallenge',{'bossHp':0})
                progress=response.get('zhuXie') if isinstance(response,dict) else None
                try:cur=legacy_uint(progress.get('cur')) if isinstance(progress,dict) else None
                except ValueError:cur=None
                if isinstance(response,dict) and response.get('code')==200 and cur==self.zhu_xie_current+1 and cur<=8:
                    self.status='confirmed';self.error=None
                    # No item envelope is not proof of no rewards. Score is not an item.
                    self.drops=training_materials([],response) if 'items' in response else None
                elif isinstance(response,dict) and type(response.get('code')) is int:self.error='SettlementRejected'
                return self.public()
            self.trace('TrialSettlementMapping',format='mobIds:int;killMonsters:str;pickItems:str',count=len(payload['pickItems']))
            self.trace('TrialSettlementMode',stage='preparation' if self.rules[self.map_id].get('internalPreparation') else 'target',format='special' if 'completed' not in payload else 'clear' if payload['completed']==16777217 else 'non-clear')
            response=send(SETTLE,payload)
            if isinstance(response,dict) and response.get('code')==200:
                # Only fixed field names, types and lengths are recorded. Never
                # write inventory contents, entity IDs or response payloads.
                add=response.get('add')
                for key in ('newItem','newItems','items','newEquips','newSouls','newFeatherInfo','newPetCrystal'):
                    value=add.get(key) if isinstance(add,dict) else None
                    if value is not None:self.trace('TrialSettlementCategory',stage=key,format=type(value).__name__,count=len(value) if isinstance(value,(list,dict)) else 0)
                self.drops,self.unread_drops=settled_materials(response,self.pending_drops,set(payload['pickItems']))
                if self.rules[self.map_id].get('specialReward'):
                    reward=send(SPECIAL_REWARD,{'id':self.map_id})
                    if not isinstance(reward,dict) or reward.get('code')!=200:
                        self.drops=None;self.error='SettlementRejected';return self.public()
                    self.drops=special_materials(self.drops,reward)
                if self.rules[self.map_id].get('petTrainReward'):
                    reward=send(PET_TRAIN_REWARD,{})
                    if not isinstance(reward,dict) or reward.get('code')!=200:
                        self.drops=None;self.error='SettlementRejected';return self.public()
                    self.drops=training_materials(self.drops,reward)
                activity=self.rules[self.map_id].get('activityReward')
                if activity:
                    if activity=='dump':route='scene.copyHandler.getDumpActRewards';body={'id':self.map_id,'killMonsters':[],'score':payload['score']}
                    elif activity=='treasure':route='scene.copyHandler.getDungeonTreasure';body={'id':self.map_id}
                    elif activity=='gu-cang':route='scene.copyHandler.getGuCangRewards';body={'hole':0,'id':2152,'killMonsters':[4178]*25}
                    elif activity=='xian-jin':
                        route='scene.copyHandler.getXianJinDungeonRewards';body={'pickItems':[],'id':self.map_id}
                        if self.map_id==2139:
                            body['pickItems']=[143300021]*20
                            if self.allow_activity_items:
                                used=send('scene.playerHandler.useItem1',{'itemId':169000001,'pNum':1})
                                if not isinstance(used,dict) or type(used.get('code')) is not int:
                                    self.drops=None;return self.public()
                                if used['code']==200:body['pickItems'].append(143400004)
                    reward=send(route,body)
                    if not isinstance(reward,dict) or reward.get('code')!=200:
                        self.drops=None;self.error='SettlementRejected';return self.public()
                    self.drops=training_materials(self.drops,reward)
                self.status='confirmed';self.error=None;self.reward_rows=result_summary(response)
                self.trace('TrialRewardProjection',count=len(self.drops) if self.drops is not None else 0,
                           format='unknown' if self.drops is None else 'partial' if self.unread_drops else 'known')
            elif isinstance(response,dict) and type(response.get('code')) is int:
                # Entered but not confirmed settled: do not replay this round.
                self.error='SettlementRejected'
        except Exception as error:self.trace('TrialFailed',stage='settlement',errorType=type(error).__name__,mapId=self.map_id)
        self.pending_drops=None
        return self.public()
