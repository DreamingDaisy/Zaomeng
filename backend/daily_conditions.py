"""Public-client daily state checks; never infer success from a500 response."""
from material_trial import legacy_uint

def number(value):
    try:return legacy_uint(value)
    except ValueError:return None

def liveness_condition(spec,state):
    # EveryDayProxy35180/35181: tasks.isCompleted==1 is claimable;
    # daily and weekly rewards use different point totals and histories.
    if not isinstance(state,dict):return None
    route=spec['route'];identity=spec['body']['id']
    if route.endswith('getLivenessPoint'):
        tasks=state.get('tasks');row=None
        if isinstance(tasks,dict):row=tasks.get(str(identity),tasks.get(identity))
        elif isinstance(tasks,list):row=next((r for r in tasks if isinstance(r,dict) and number(r.get('id'))==identity),None)
        if isinstance(row,dict) and number(row.get('isCompleted')) is not None and number(row['isCompleted'])!=1:
            return 'ConditionNotMet','此活跃任务当前不可领取，未发送领取请求。'
    elif route.endswith('getReward'):
        weekly=spec['body']['type']==1
        history=state.get('weekRewardHistory' if weekly else 'dayRewardHistory')
        if isinstance(history,dict) and bool(history.get(str(identity),history.get(identity))):
            return 'AlreadyCompleted','此档活跃奖励已领取，已跳过。'
        points=number(state.get('activePoint' if weekly else 'dayActivePoint'))
        if points is not None and points<identity:
            return 'ConditionNotMet',('周' if weekly else '日')+'活跃度未达到此档要求，未发送领取请求。'
    return None

def rejected_condition(reply):
    texts=[str(reply.get(k,'')).lower() for k in ('error','message','msg') if isinstance(reply.get(k),str)]
    for markers,outcome,label in [
        (('已领取','已经领取','重复领取','已经完成','已完成'),'AlreadyCompleted','服务器确认已领取或已完成。'),
        (('未开放','未开启','未到开放','不在活动','活动已结束','活动结束'),'NotOpen','服务器确认当前未开放。'),
        (('次数不足','次数用完','体力不足','灵魂不足','点券不足'),'InsufficientResources','服务器确认可用资源或次数不足。')]:
        if any(marker in text for marker in markers for text in texts):return outcome,label
    from daily_runtime import rejection_reason
    return 'ConditionNotMet',rejection_reason(reply)
