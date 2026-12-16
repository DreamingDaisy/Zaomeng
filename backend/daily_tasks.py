"""Fixed, source-audited free claims. No caller-supplied route or payload.

The original batch and shortcut liveness flows differ (15 vs 17 tasks).
Keep the two bindings separate. Replies and grants never reach disk.
"""
import copy
import json
import uuid
from pathlib import Path
from collections import Counter
from material_trial import ITEM_NAMES,legacy_uint

FLOWS={r['key']:r for r in json.loads(Path(__file__).with_name('daily-workflows.json').read_text(encoding='utf-8'))}

def rewards(reply,projection):
    """Only dedicated reward envelopes, never replacement backpack stacks.

    Public GetRewardCmd25533 displays top-level items[].id/count as rewards;
    WalkNumberProxy37955 explicitly uses itemId/itemNum. Missing is unknown.
    Resource totals (gem/totalSpirit/collectPower) are not reward quantities.
    """
    if projection in ('liveness','buff'):return []
    try:
        if projection=='dice':rows=[{'id':reply['itemId'],'count':reply['itemNum']}]
        else:rows=reply['items']
        if not isinstance(rows,list) or len(rows)>128:return None
        counts=Counter()
        for row in rows:
            if not isinstance(row,dict):return None
            item,n=legacy_uint(row.get('id')),legacy_uint(row.get('count'))
            if not 0<item<=4294967295 or not 0<n<=10000:return None
            counts[item]+=n
        # A second unhandled reward envelope means the item subtotal is partial.
        if any(reply.get(k) for k in ('equips','fashions','feathers','addItems','souls','horse','add')):return None
        if len(counts)>128 or sum(counts.values())>10000:return None
        return [{'itemId':i,'name':ITEM_NAMES.get(str(i),f'未识别物品（{i}）'),'quantity':n} for i,n in counts.items()]
    except (KeyError,TypeError,ValueError):return None

class DailyTasks:
    def __init__(self,trace=None):
        self.trace=trace or (lambda *args,**kwargs:None)
        self.cache={};self.active=None;self.next_step=0;self.uncertain=False;self.jobs={}

    def prepare(self,request,session):
        from daily_runtime import validate_request,Job,Context,Condition
        definition,values,options,settings,execution=validate_request(request)
        if self.uncertain or len(self.jobs)>=500 or 'prepared:'+execution in self.jobs:raise ValueError('daily preparation state')
        job=Job(definition,values,options,settings,Context(session),execution)
        try:job.prepare()
        except Condition as error:
            job.steps=[];job.add('核对当前任务条件',lambda outcome=error.outcome,code=error.code:(_ for _ in ()).throw(Condition(outcome,code)))
        if not job.steps:
            outcome='NoAvailableAttempts' if definition['operation'] in ('arena','pet-arena') else 'AlreadyCompleted'
            job.add('剩余免费挑战次数已用完' if outcome=='NoAvailableAttempts' else '当前无可执行任务',lambda:(_ for _ in ()).throw(Condition(outcome)))
        self.jobs['prepared:'+execution]=job
        return job.public_workflow()

    def execute(self,request,send,session=None):
        if set(request)-{'id','command','runId','executionId','workflow','step'}:raise ValueError('daily arguments')
        for k in ('runId','executionId'):
            value=request.get(k)
            if not isinstance(value,str) or str(uuid.UUID(value))!=value:raise ValueError('daily identity')
        key=request.get('workflow');index=request.get('step')
        count=len(FLOWS[key]['steps']) if key in FLOWS else len(self.jobs[key].steps) if key in self.jobs else 0
        if type(index) is not int or not 0<=index<count:raise ValueError('daily selection')
        if key in self.jobs and key!='prepared:'+request['executionId']:raise ValueError('daily invocation binding')
        ident=request['runId'];binding=(request['executionId'],key,index)
        if ident in self.cache:
            old,result=self.cache[ident]
            if old!=binding:raise ValueError('daily identity reused')
            return copy.deepcopy(result)
        if self.uncertain or len(self.cache)>=10000:raise ValueError('daily result unconfirmed')
        active=(request['executionId'],key)
        if active!=self.active:
            if index!=0:raise ValueError('daily first step')
            # An execution ID is never restarted under a new step request ID.
            if any(old[:2]==active for old,_ in self.cache.values()):raise ValueError('daily replay')
            self.active=active;self.next_step=0
        if index!=self.next_step:raise ValueError('daily step order')
        result={'runId':ident,'workflow':key,'step':index,'status':'uncertain','code':None,'rewards':None}
        self.cache[ident]=(binding,result);self.uncertain=True
        if key in self.jobs:
            result=self.jobs[key].execute(index,ident);self.cache[ident]=(binding,result)
            self.uncertain=result['status']=='uncertain'
            if not self.uncertain:self.next_step+=1
            return copy.deepcopy(result)
        spec=FLOWS[key]['steps'][index]
        # Mark uncertain before a mutating RPC; a lost reply is never retried.
        try:
            if key=='weekend-buff' and getattr(session,'activity_windows',None) is not None:
                from activity_calendar import blocked
                condition=blocked(session.activity_windows,key)
                if condition:
                    result.update(status='rejected',code=0,outcome=condition[0],detail=condition[1])
                    self.next_step+=1;self.uncertain=False
                    return copy.deepcopy(result)
            if session is not None and key.startswith('liveness-'):
                if index==0:session.read_resources(True)
                self.uncertain=True
                from daily_conditions import liveness_condition
                condition=liveness_condition(spec,session.daily_scene.get('curRecord',{}).get('liveness'))
                if condition:
                    result.update(status='rejected',code=0,outcome=condition[0],detail=condition[1])
                    self.next_step+=1;self.uncertain=False
                    return copy.deepcopy(result)
            reply=send(spec['route'],copy.deepcopy(spec['body']))
        except Exception:
            self.uncertain=True
            return copy.deepcopy(result)
        if not isinstance(reply,dict) or type(reply.get('code')) is not int or not 0<=reply['code']<=2147483647:return copy.deepcopy(result)
        result['code']=reply['code'];result['status']='confirmed' if reply['code']==200 else 'rejected'
        if result['status']=='rejected':
            from daily_conditions import rejected_condition
            outcome,detail=rejected_condition(reply)
            result.update(outcome=outcome,detail=detail)
            self.trace('DailyRejected',route=spec['route'],code=reply['code'],reason=detail)
        elif session is not None and key.startswith('liveness-') and isinstance(reply.get('liveness'),dict):
            session.daily_scene['curRecord']['liveness']=copy.deepcopy(reply['liveness'])
        if spec['projection']=='reward':
            for field in ('items','equips','add','reward','item'):
                value=reply.get(field)
                if value is not None:self.trace('DailyRewardShape',stage=field,format=type(value).__name__,count=len(value) if isinstance(value,(list,dict)) else 0)
        if result['status']=='confirmed':result['rewards']=rewards(reply,spec['projection'])
        self.next_step+=1;self.uncertain=False
        return copy.deepcopy(result)
