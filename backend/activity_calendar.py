"""Windows from the official web client's Activity.xml and ToolTopIcon.xml."""
from datetime import datetime, timedelta, timezone
from xml.etree import ElementTree as ET

CHINA = timezone(timedelta(hours=8))
# Match the entry title before following an activity id. Seasonal ids can change.
ICONS = {
    'sailing': ('btn_hhxb', '航海寻宝'),
    'maze': ('btn_mg', '迷宫寻宝'),
    'fishing': ('fishingPlay', '钓鱼'),
    'fish-notes': ('fishing', '垂钓小记'),
    'yuanxiao': ('yuanXiao', '元宵猜灯谜'),
    'eliminate': ('threeHit', '神马大作战'),
    'dragon-boat': ('btn_slz', '赛龙舟'),
}

def parse(activity, icons):
    entries = list(ET.fromstring(activity))
    buttons = list(ET.fromstring(icons))
    windows = {}
    targets = {'weekend-buff': ('451', '周末双倍')}
    for op, (name, label) in ICONS.items():
        matches = [r for r in buttons if r.findtext('name') == name and r.findtext('content') == label]
        if len(matches)==1 and matches[0].findtext('isClose')=='0':
            targets[op]=(matches[0].findtext('activityId'), label)
    for op,(key,label) in targets.items():
        items = [r for r in entries if r.findtext('id')==key]
        if not key or len(items)!=1:continue
        r=items[0]
        if op=='weekend-buff' and r.findtext('name')!=label:continue
        try:
            start,end=(datetime.strptime(r.findtext(k),'%Y/%m/%d-%H:%M:%S').replace(tzinfo=CHINA)
                       for k in ('shelfTime','underTime'))
            days=frozenset(int(i) for i in (r.findtext('week') or '').split(';'))
            if start<=end and days and days.issubset(range(7)):
                windows[op]=(label,start,end,days)
        except (ValueError,TypeError):
            continue
    return windows

def blocked(windows, operation, now=None):
    if operation not in ICONS and operation!='weekend-buff':return None
    if not windows or operation not in windows:
        return 'StateUnverified','未读取到当前官方活动档期，未提交操作。请重新进档后核对活动入口。'
    label,start,end,days=windows[operation]
    local=(now or datetime.now(CHINA)).astimezone(CHINA).replace(microsecond=0)
    if local<start:return 'NotOpen',f'{label}尚未开放，配置开始时间为 {start:%Y-%m-%d %H:%M}（北京时间）。'
    if local>end:return 'NotOpen',f'{label}本期已于 {end:%Y-%m-%d %H:%M} 结束，未提交操作。'
    if local.isoweekday()%7 not in days:
        names='、'.join('周'+'日一二三四五六'[i] for i in (1,2,3,4,5,6,0) if i in days)
        return 'NotOpen',f'{label}今日未开放，配置开放日为{names}（北京时间）。'
    # User's weekend-only restriction is narrower than the generic all-days row.
    if operation=='sailing' and local.isoweekday()<6:
        return 'NotOpen','航海按周末限制仅在周六、周日尝试（北京时间），本次未进入关卡。'
    return None
