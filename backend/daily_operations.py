"""Source-audited daily actions. Each scheduled closure is one journaled operation.

Server state, not static button captions, decides availability. All purchase
prices come from the bundled public client configuration or a current quote.
"""
import time
from datetime import datetime,timezone,timedelta
from daily_runtime import Condition,Uncertain,integer,config,RULES,CASES,today
from material_trial import legacy_uint

def common(key):
    rows=config('common')
    # Common.xml is a single record with named fields.
    row=next((r for r in rows if key in r),None)
    if row is None:raise Condition('StateUnverified')
    return integer(int(row[key]))

def field(obj,key):
    """Read one unambiguous, fixed public-client field from memory-only state."""
    if not isinstance(obj,dict):raise Condition('StateUnverified')
    if key in obj:return obj[key]
    found=[]
    def walk(o,depth):
        if depth>4:return
        if isinstance(o,dict):
            for k,v in o.items():
                if k==key:found.append(v)
                elif isinstance(v,dict):walk(v,depth+1)
    walk(obj,0)
    if len(found)!=1:raise Condition('StateUnverified')
    return found[0]

def add_action(j,name,route,body,projection=None,**kwargs):
    j.add(name,lambda:j.act(route,body,projection,**kwargs))

def select_battles(j,definition,target=0,mode=0,count=1):
    routes=CASES.get((definition,target,mode))
    if not routes:raise Condition('SelectionUnavailable')
    for route in routes:
        for n in range(count):
            p=route['phases'];j.add(' → '.join(RULES[m]['name'] for m in p)+f' · 第{n+1}次',lambda p=p,e=route['entranceId']:j.battle(p,e))

def learn(j):
    info=j.ctx.query('scene.socialHandler.getSocialInfo',{})['info']
    friends=info.get('friends')
    if not isinstance(friends,dict):raise Condition('StateUnverified')
    teacher=next((f for f in friends.values() if isinstance(f,dict) and f.get('type')==1),None)
    if teacher is None:raise Condition('ConditionNotMet')
    stamp=teacher.get('createTime')
    if isinstance(stamp,str):
        try:created=datetime.fromisoformat(stamp.replace('Z','+00:00'))
        except ValueError:raise Condition('StateUnverified')
        if created.tzinfo is None:created=created.replace(tzinfo=timezone(timedelta(hours=8)))
        days=max(9,(datetime.now(created.tzinfo)-created).days)
    else:days=max(9,(int(time.time()*1000)-integer(stamp))//86400000)
    vip=integer(field(j.ctx.scene,'vipLevel'))
    rows=[r for r in config('learnskill') if int(r['type'])==1 and int(r['vip'])==vip and int(r['day'])<=days]
    if not rows:raise Condition('StateUnverified')
    selected=max(rows,key=lambda r:int(r['day']));price=int(selected['num'])
    # The original always uses the spirit branch, gem=0.
    j.act('scene.socialHandler.learnSkill',{'learnSkillId':int(selected['id']),'gem':0},costs={'souls':price})

def league_buff(j,index):
    data=j.ctx.query('league.leagueHandler.getLeagueInfo1',{})
    maximum=integer(data['leagueInfo']['numMax'])
    row=next((r for r in config('union') if int(r['numMax'])==maximum),None)
    if row is None:raise Condition('StateUnverified')
    buffs=[int(v) for v in row['buffSceneId'].split(';')]
    person=j.ctx.query('league.leagueHandler.getUserLeagueInfo',{})
    if not isinstance(person.get('userInfo'),dict):raise Condition('StateUnverified')
    used=integer(person.get('unionBuffDayNum',0))
    costs={'contribution':common('consumDevote')} if used>=common('unionBuffDayNum') else None
    reply=j.act('scene.leagueHandler.getLeagueWelfare',{'buffId':buffs[index]},costs=costs)
    if costs and 'totalContribution' in person['userInfo'] and 'contribution' in reply:
        before=integer(person['userInfo']['totalContribution']);after=integer(reply['contribution'])
        if before-after!=costs['contribution']:raise Uncertain()
        j.observed_costs['contribution']+=before-after
    j.ctx.scene['user']['unionBuffDayNum']=used+1

def secret(j):
    # A previous task (notably league donation) may have spent spirit
    # without returning its new balance. Refresh before opening the stall.
    # Further soul purchases use the preceding verified closing balance.
    if not j.souls:
        try:
            j.ctx.reenter_phase()
        except Exception:
            j.details.append('神秘商店购买前无法核实同一存档的余额，未提交购买。')
            raise Uncertain() from None
    data=j.ctx.query('scene.itemHandler.enterSecretShop',{})
    stalls=data.get('stallData')
    if not isinstance(stalls,(list,dict)):
        j.details.append('神秘商店未返回可核对的摊位列表。');raise Condition('StateUnverified')
    rows=stalls.values() if isinstance(stalls,dict) else stalls
    # Public client39783 converts both IDs to integers before looking up its
    # catalog. The gateway can return decimal strings for these identifiers.
    def wire_id(value):
        try:return legacy_uint(value)
        except ValueError:raise Condition('StateUnverified')
    row=next((r for r in rows if isinstance(r,dict) and wire_id(r.get('stallId'))==1),None)
    if row is None:raise Condition('ConditionNotMet')
    # Current slot data is a quote. Unknown currency is never assumed free.
    goods_id=wire_id(row.get('goodsId'))
    quote=next((r for r in config('shopitem') if int(r['id'])==goods_id),None)
    if quote is None:
        j.details.append('当前摊位商品编号未能匹配公开商店配置。');raise Condition('StateUnverified')
    price=max(0,int(quote['consumeSpirit']));points=max(0,int(quote['consumePointTicket']))
    j.act('scene.itemHandler.secretShop',{'type':1,'stallId':1},costs={'souls':price} if price else None,points=points,verify_souls=True)
    j.read_rewards({'items':[{'id':int(quote['itemId']),'count':int(quote['num'])}]})

def maze(j,n):
    if n>1:
        # EndShow's success callback subtracts Common.cancelMazeCD spirit.
        j.act('scene.playerSecondHandler.cancelTreasuresCd',{},costs={'souls':common('cancelMazeCD')})
    reply=j.act('scene.playerSecondHandler.getTreasures',{'openNum':n})
    if 'item' in reply:j.read_rewards({'items':[reply['item']]})
    else:j.read_rewards(reply)

def sailing(j):
    j.battle([5110])
    j.act('scene.playerSecondHandler.updateSailingInfo',{'p2':{},'p1':{},'completed':1,'sailingLayer':3,'pickItems':{}})
    j.ctx.query('scene.playerSecondHandler.getSailingInfo',{})
    j.act('scene.playerSecondHandler.getSailingReward',{},'reward')

def likes(j):
    data=j.ctx.query('scene.roleRankHandler.getAllTop1',{}).get('data')
    if not isinstance(data,dict):raise Condition('StateUnverified')
    # The original hard-codes an author's UID. Use an actual current top rank,
    # from the official rank response, rather than retaining that hidden target.
    target=next((r for _,r in sorted(data.items()) if isinstance(r,dict) and type(r.get('uid')) in (int,float)),None)
    if target is None:raise Condition('ConditionNotMet')
    uid=integer(target['uid']);j.act('scene.roleRankHandler.criticiseTop1Like',{'uid':uid})

def spend(j):
    row=config('shop')[0];price=int(row['consumeSpirit'])
    reply=j.act('scene.itemHandler.generalShop',{'num':1,'type':0,'goodsId':45},costs={'souls':price})
    # Purchase acknowledgement is not a bag replacement. Report the fixed
    # purchased item only when the server confirms the exact goods and count.
    if reply.get('goodsId')==45 and reply.get('goodsNum')==1:
        j.read_rewards({'items':[{'id':int(row['itemId']),'count':1}]})
    else:j.read_rewards(reply)

def activity(j,route,body,projection=None):
    reply=j.act(route,body,projection)
    if 'yuanxiaoCoin' in reply:j.note('当前元宵积分',reply['yuanxiaoCoin'])
    if 'score' in reply:j.note('本次积分',reply['score'])
    if projection is None and 'items' in reply:j.read_rewards(reply)
    return reply

def theme(j):
    reply=j.ctx.query('scene.copyHandler.getDungeonThemeList',{})
    row=next((r for r in config('dungeonthemelist') if int(r['id'])==reply.get('id')),None)
    if row is None:raise Condition('NotOpen')
    target=j.values['target'];maps=[int(m) for m in row['dungeon'].split(';')]
    if target>=len(maps) or maps[target] not in RULES:raise Condition('StateUnverified')
    j.battle([maps[target]])

def time_reset(j):
    from pathlib import Path
    import json
    resets=json.loads(Path(__file__).with_name('daily-resets.json').read_text(encoding='utf-8'))
    identity=resets[j.definition['definitionId']]
    # This is the original free, weekly time-boat reset (not a purchase).
    week=next(r['timeWeekReset'] for r in config('common') if 'timeWeekReset' in r)
    if str(today()%7) not in week.split(';'):raise Condition('NotOpen')
    j.act('scene.playerThirdHandler.returnTime',{'id':identity})

def build(j,op):
    count=j.options['count']
    if op in ('arena','pet-arena'):
        from daily_competition import build as arena
        return arena(j,op)
    if op.startswith('wanted') or op.startswith('quest-'):
        from daily_quests import build as quests
        return quests(j,op)
    if op=='eliminate':
        from daily_eliminate import play
        for n in range(count):j.add(f'神马大作战 · 第{n+1}次',lambda:play(j))
        return
    if op=='forum':
        # Executed by a dedicated official-origin WebView2 step in the desktop.
        j.add('论坛签到（官方网页会话）',lambda:(_ for _ in ()).throw(Condition('PermissionRequired')))
        return
    if op=='three-stars':
        for mid in (2003,2020,2046):
            if j.options['upgradeDifficulty']:add_action(j,'提升'+RULES[mid]['name']+'难度','scene.copyHandler.upCopyLevel',{'copyId':mid})
            j.add(RULES[mid]['name'],lambda m=mid:j.battle([m]))
        return
    if op=='spiral-five':
        # The shortcut selects 2008,2009,2010,2011,2012 after the 2007
        # entrance. It is five different targets once, not target 0 five times.
        for target in range(5):select_battles(j,'RCP-016',target=target,count=1)
        return
    if op=='rescue-npc':
        for mid in (2002,2014,2022):j.add(RULES[mid]['name'],lambda m=mid:j.battle([m]))
        return
    if op=='maze':
        for n in (1,2,3):j.add(f'迷宫礼包 · 第{n}份',lambda n=n:maze(j,n))
        return
    if op=='sailing':
        for n in range(min(count,common('sailingRewardMax'))):j.add(f'航海礼包 · 第{n+1}次',lambda:sailing(j))
        return
    if op=='theme':
        for n in range(j.values.get('count',count)):j.add(f'本期主题第{j.values["target"]+1}项 · 第{n+1}次',lambda:theme(j))
        return
    if op=='fish-notes':
        for qid in range(9001,9007):add_action(j,f'领取垂钓任务 {qid}','scene.taskHandler.commitActivityTask',{'qId':qid},'reward')
        for p in ('2','4','5'):add_action(j,f'领取垂钓进度 {p}','scene.playerFourthHandler.getFishProgressReward',{'progress':p},'reward')
        return
    if op=='fishing':
        for n in (6,1,2):add_action(j,f'深海垂钓 · 类型{n}','scene.playerFourthHandler.fishing',{'index':n},'reward',costs={'items':1})
        return
    if op=='summer-points':
        for n in range(101,106):add_action(j,f'领取暑期积分 {n}','scene.playerThirdHandler.integralGet',{'id':n})
        return
    for n in range(count):
        name=j.definition['name']+(f' · 第{n+1}次' if count>1 else '')
        if op=='league-donate':j.add(name,lambda:j.act('scene.leagueHandler.playerDevoteLeague',{'type':1},costs={'souls':1000}))
        elif op.startswith('league-'):j.add(name,lambda i={'league-health':0,'league-magic':1,'league-drop':2,'league-attack':3}[op]:league_buff(j,i))
        elif op=='learn':j.add(name,lambda:learn(j))
        elif op=='secret-shop':j.add(name,lambda:secret(j))
        elif op=='likes':j.add(name,lambda:likes(j))
        elif op=='bread':add_action(j,name,'scene.playerSecondHandler.addCollectPower',{'itemId':165100001},costs={'items':1})
        elif op=='spend-souls':j.add(name,lambda:spend(j))
        elif op=='time-reset':j.add(name,lambda:time_reset(j))
        elif op=='yuanxiao':j.add(name,lambda:activity(j,'scene.holidayHandler.answerYuanxiao',{'answer':0,'qId':1}))
        elif op=='cloud-ladder':add_action(j,name,'scene.holidayHandler.cloudLadder',{},'reward')
        elif op=='dragon-boat':j.add(name,lambda:activity(j,'scene.holidayHandler.DragonBoatGame',{}))
        elif op=='moon-cake':j.add(name,lambda:activity(j,'scene.holidayHandler.midAutumnActivity',{}))
        elif op=='red-packet':add_action(j,name,'scene.holidayHandler.getHolidayRedPacketReward',{'id':'','type':0},'reward')
        elif op.startswith('dice-'):add_action(j,name,'scene.holidayHandler.goGrid',{'gridKey':int(op.split('-')[1])},'dice',costs={'items':1})
        elif op=='compose-seed':
            def seed():
                j.act('scene.playerFourthHandler.beginComposeSeed',{'gem':0})
                reply=activity(j,'scene.playerFourthHandler.endComposeSeed',{'index':9})
                if isinstance(reply.get('composeSeed'),dict) and 'points' in reply['composeSeed']:j.note('当前灵液',reply['composeSeed']['points'])
            j.add(name,seed)
        else:raise ValueError('daily operation is not implemented')
