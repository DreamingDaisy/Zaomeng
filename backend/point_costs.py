"""Fixed original ticket rules, separate from free quotas and stamina."""
import json
from pathlib import Path
from resource_projection import number

RULES={row['mapId']:row for row in json.loads(Path(__file__).with_name('point-execution-rules.json').read_text(encoding='utf-8'))}
assert len(RULES)==79 and all(r['mapId']==r['quotaId'] and 0<r['cost']<=10000 for r in RULES.values())

def price_for(rule,mid):
    price=RULES.get(mid)
    return price['cost'] if price and price['quotaId']==rule.get('quotaId',mid) and price['poolId']==rule.get('quotaPool') and price['limit']==rule.get('quotaLimit') and price['period']==rule.get('quotaPeriod','daily') else None

def observe_charge(reply,before,expected):
    """CreateBattleCmd25570 consumes reply.gem (zero is valid), not bag totals.
    Missing free reply.gem is supported; a paid request requires readback.
    A changed fee is recorded, then the caller settles once and stops.
    """
    after=number(reply.get('gem')) if isinstance(reply,dict) else None
    before=number(before)
    if after is None or before is None:
        return (None,'unknown',after) if expected else (0,'free',after)
    if after>before:return None,'unknown',after
    spent=before-after
    return spent,('confirmed' if expected else 'free') if spent in (0,expected) else 'mismatch',after
