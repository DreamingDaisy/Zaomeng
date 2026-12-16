"""Arena and pet arena follow the original begin/exit/finish/end sequence."""
import time
from daily_runtime import Condition,Uncertain,integer,config
from daily_operations import field,common
from point_costs import observe_charge
from material_trial import ITEM_NAMES
PET_NAMES={r['id']:r['name'] for r in config('pet')}

def pets(ctx):
    rows=ctx.record.get('petList',{}).get('pets')
    if not isinstance(rows,(dict,list)):raise Condition('StateUnverified')
    values=rows.values() if isinstance(rows,dict) else rows
    out=[]
    for row in values:
        if not isinstance(row,dict) or not isinstance(row.get('entityId'),str):raise Condition('StateUnverified')
        parts=row['entityId'].split(';');identity=parts[0]
        if not identity or len(identity)>96 or any(ord(c)<32 for c in identity):raise Condition('StateUnverified')
        name=parts[1] if len(parts)==2 and parts[1] else PET_NAMES.get(str(row.get('id')),ITEM_NAMES.get(str(row.get('id')),'宠物 '+identity))
        if len(name)>128:raise Condition('StateUnverified')
        out.append(dict(entityId=identity,name=name,level=integer(row.get('level',0),10000)))
    if len(out)>500 or len({r['entityId'] for r in out})!=len(out):raise Condition('StateUnverified')
    return out

def select_team(ctx,requested):
    available=pets(ctx);owned={p['entityId'] for p in available}
    if all(not p for p in requested):
        team=[]
        for n in range(1,4):
            matches=[p['entityId'] for p in available if p['name']=='斗宠'+str(n)]
            if len(matches)!=1:raise Condition('PetTeamRequired')
            team.append(matches[0])
    else:team=list(requested)
    if len(team)!=3 or any(not p or p not in owned for p in team) or len(set(team))!=3:raise Condition('PetTeamInvalid')
    return team

def fight(j,pet=False):
    team=select_team(j.ctx,j.options['petTeam']) if pet else None
    counter='petArenaChallengeNum' if pet else 'arenaChallengeNum'
    remaining=j.competition_remaining
    quote=0 if remaining>0 else common('petjjcChallengeNumPointTicket' if pet else 'jjcChallengeNumPointTicket')
    j.point_permission(quote)
    record_id=j.ctx.record.get('_id')
    if not isinstance(record_id,str) or not record_id:raise Condition('StateUnverified')
    prefix='rankPetHandler' if pet else 'rankDoubleHandler'
    if pet or not j.competition_initialized:
        j.ctx.query('scene.'+prefix+'.getCurRecordRankInfo',{'recordId':record_id})
        if not pet:j.ctx.query('scene.playerSecondHandler.getNpcChangeInfo',{})
        j.competition_initialized=True
    if pet or j.competition_target is None:
        opponents=j.ctx.query('rank.'+prefix+'.getRivalInfo',{'recordId':record_id}).get('rivalInfo')
        if not isinstance(opponents,list) or not opponents or not isinstance(opponents[0],dict):raise Condition('ConditionNotMet')
        j.competition_target=opponents[0]
    target=j.competition_target;pk=target.get('recordId')
    if not isinstance(pk,str) or not pk:raise Condition('StateUnverified')
    body={'rid':integer(target.get('rid'),100),'pkRecordId':pk,'pkUid':integer(target.get('uid'))}
    if pet:
        body['eIdArray']=[{'eId':p} for p in team]
        route='rankPetHandler'
    else:route='rankDoubleHandler' if j.ctx.record.get('p2') else 'rankHandler'
    j.details.append('对战模式：'+('斗宠' if pet else '双人竞技' if route=='rankDoubleHandler' else '单人竞技'))
    before=j.ctx.current_points()
    coin_key='petArenaCoin' if pet else 'arenaCoin'
    before_coin=j.ctx.record.get(coin_key)
    if quote:j.point_status='unknown'
    reply=j.ctx.send('scene.'+route+'.beginBattle',body)
    if reply['code']!=200:
        from daily_conditions import rejected_condition
        outcome,detail=rejected_condition(reply);j.details.append(detail)
        raise Condition(outcome,reply['code'])
    j.confirmed_parts+=1
    # Native shortcuts0x4ba96b/0x4c1ec7 have no settlement sleep here.
    # A successful begin consumes one of this invocation's observed free
    # attempts; do not reauthenticate merely to count down the next round.
    if remaining>0:j.competition_remaining-=1
    wallet=reply.get('gem')
    sequence=[('scene.mapHandler.exit',{})]
    if not pet:sequence.append(('scene.copyHandler.finishDungeon',{'dungeonId':1006}))
    sequence.append(('scene.'+route+'.endBattle',{'isSuccess':1,'pkRecordId':pk}))
    for rpc,payload in sequence:
        try:
            reply=j.ctx.send(rpc,payload) if rpc.endswith('.endBattle') or not hasattr(j.ctx,'notice') else j.ctx.notice(rpc,payload,timeout=2)
        except TimeoutError:
            if rpc.endswith('.endBattle'):raise Uncertain()
            j.details.append('前置通知未及时返回，继续核对本场结算。')
            continue
        if reply['code']!=200:
            j.note('战斗后续步骤拒绝代码',reply['code'])
            # Native exit/finish responses are discarded; endBattle is the
            # authoritative result. Keep sending that one pending settlement,
            # never replay beginBattle or invent a success from a notice.
            if rpc.endswith('.endBattle'):raise Uncertain()
            continue
        j.confirmed_parts+=1
        if 'gem' in reply:wallet=reply['gem']
    if 'items' in reply:j.read_rewards(reply)
    gain='addPetArenaCoin' if pet else 'addArenaCoin'
    if gain in reply:
        j.note('本次斗宠积分' if pet else '本次竞技积分',reply[gain])
        j.grant('pet-arena-points' if pet else 'arena-coins',reply[gain])
    # Preserve the server's grant and total separately. Never replace a 100
    # grant with a presumed 150 or derive a bonus from local configuration.
    if coin_key in reply:
        after_coin=integer(reply[coin_key]);j.note('当前斗宠积分' if pet else '当前竞技币',after_coin)
        if type(before_coin) in (int,float) and integer(before_coin)<=after_coin:
            j.note('斗宠积分余额增加' if pet else '竞技币余额增加',after_coin-integer(before_coin))
        j.ctx.record[coin_key]=after_coin
    if quote and wallet is None:
        # Only a paid battle with no wallet in its replies needs a readback.
        # The game battle has already ended before record recovery is allowed.
        j.ctx.refresh();wallet=j.ctx.current_points()
    actual,status,after=observe_charge({'gem':wallet},before,quote)
    if after is not None:j.ctx.resources['values']['points']=after
    if actual is not None:j.points+=actual;j.step_points+=actual
    j.point_status=status
    if status in ('unknown','mismatch'):raise Uncertain()

def build(j,op):
    pet=op=='pet-arena'
    if pet:select_team(j.ctx,j.options['petTeam'])
    j.ctx.refresh()
    remaining=integer(field(j.ctx.scene,'petArenaChallengeNum' if pet else 'arenaChallengeNum'),10000)
    j.competition_remaining=remaining;j.competition_initialized=False;j.competition_target=None
    if j.options.get('challengeCountMode','fixed')=='available':count=remaining
    else:count=j.options['count'] if j.settings['allowPointCurrency'] else min(j.options['count'],remaining)
    if pet and count>0:select_team(j.ctx,j.options['petTeam'])
    for n in range(count):j.add(('斗宠大会' if pet else '竞技场')+f' · 第{n+1}次',lambda:fight(j,pet))
