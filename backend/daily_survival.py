"""Reference checks for the local survival rules."""
from functools import lru_cache
from daily_runtime import Condition,config

STATS=('health','power','wisdom','charm','luck','smart')
QUESTIONS={int(r['id']):r for r in config('question')}

def transition(row,stats,option):
    attrs=row['attributeT'+str(option)].split(';');thresholds=row['attributV'+str(option)].split(';')
    if len(attrs)!=len(thresholds):raise Condition('StateUnverified')
    success=all(attr=='-1' or attr in STATS and stats[STATS.index(attr)]>=int(threshold) for attr,threshold in zip(attrs,thresholds))
    prefix='success' if success else 'fail'
    types=row[prefix+'RewardT'].split(';')[option-1].split(',')
    values=row[prefix+'RewardV'].split(';')[option-1].split(',')
    new=list(stats)
    if len(types)!=len(values):raise Condition('StateUnverified')
    for k,v in zip(types,values):
        if k in STATS:new[STATS.index(k)]=max(0,new[STATS.index(k)]+int(v))
    return int(row['integralSuc' if success else 'integralFail']),tuple(new)

def best_answers(questions,stats):
    if len(questions)>10 or any(q not in QUESTIONS for q in questions) or len(stats)!=6:raise Condition('StateUnverified')
    @lru_cache(maxsize=200000)
    def search(i,state):
        if i==len(questions) or state[0]<=0:return 0,()
        best=(-1,())
        for answer in range(1,5):
            score,next_state=transition(QUESTIONS[questions[i]],state,answer)
            following,path=search(i+1,next_state);candidate=(score+following,(answer,)+path)
            if candidate[0]>best[0]:best=candidate
        return best
    return search(0,tuple(stats))
