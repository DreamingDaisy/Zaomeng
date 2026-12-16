"""Allowlisted resource projection. Never retains an entire scene or identity."""
import json
import math
from pathlib import Path

RULES = json.loads((Path(__file__).parent / 'resource-rules.json').read_text(encoding='utf-8'))
MAX_EXACT = 9007199254740991

def number(value):
    if type(value) not in (int,float) or not math.isfinite(value) or not 0 <= value <= MAX_EXACT:
        return None
    if type(value) is float and not value.is_integer(): return None
    return int(value)

def project_resources(scene, rid, observed_at):
    record = scene.get('curRecord') if isinstance(scene,dict) else None
    user = scene.get('user') if isinstance(scene,dict) else None
    record = record if isinstance(record,dict) else {}
    user = user if isinstance(user,dict) else {}
    values={}
    # Public StartGameCmd25042 -> ZhuXProxy6680: curRecord.zhuXie.
    challenge=record.get('zhuXie')
    progress=number(challenge.get('cur')) if isinstance(challenge,dict) else None
    if progress is not None:values['zhu-xie-current']=progress
    for key,raw in [('souls',record.get('spirit')),('stamina',record.get('collectPower')),('points',user.get('gem'))]:
        # The original hard-copy UI displays collectPower with convert_i.
        if key=='stamina' and type(raw) is float and math.isfinite(raw) and 0 <= raw <= MAX_EXACT: raw=int(raw)
        value=number(raw)
        if value is not None: values[key]=value
    # Sweep energy is a separate VIP-dependent allowance, not collectPower.
    used=number(record.get('sweepEnergy'))
    vip=number(user.get('vipLevel'))
    maximum=RULES['vipSweepMaximum'].get(str(vip)) if vip is not None else None
    if used is not None and maximum is not None:
        values['sweep-stamina']=max(0,maximum-used)
    quotas=[]
    history=record.get('copyHistory')
    ledger={}
    valid=isinstance(history,list) and len(history)<=10000
    if valid:
        for row in history:
            if not isinstance(row,dict) or type(row.get('id')) is not int or number(row.get('num')) is None or row['id'] in ledger:
                valid=False;break
            ledger[row['id']]=number(row['num'])
    if valid:
        rules_by_id={r['id']:r for r in RULES['quotas']}
        for rule in RULES['quotas']:
            # Internal continuation maps and unverified high-limit configuration
            # are not independent daily allowances. Never call 999 "unlimited".
            if rule.get('displayQuota',True) is False or rule['limit']==999: continue
            members=rule['sharedIds'] or [rule['id']]
            if any(mid not in rules_by_id for mid in members): continue
            used=sum(ledger.get(mid,0) for mid in members)
            quotas.append({'id':rule['id'],'name':rule['name'],'family':rule['family'],
                'remaining':max(0,rule['limit']-used),'used':used,'limit':rule['limit'],
                'period':rule['period'],'poolId':'quota:'+','.join(str(i) for i in sorted(set(members))),
                'usageRecorded':any(mid in ledger for mid in members)})
    return {'rid':rid,'observedAt':observed_at,'values':values,'quotas':quotas}
