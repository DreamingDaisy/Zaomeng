"""One user-selected JiuZhuan action per turn. Never buy an extra entry."""
from time import monotonic
from inventory_projection import uint, project_bag

START = "scene.holidayHandler.startJiuZhuan"
STEP = "scene.holidayHandler.addJiuZhuanDan"
SYNC = "scene.holidayHandler.syncActTime"
MASK = frozenset((0,1,4,5,6,11,30,35,36,37,40,41))


def entry_status(record):
    activity = record.get("jiuZhuanAct")
    if not isinstance(activity, dict):
        return "unknown"
    current = activity.get("curEliminate")
    if current is not None and not isinstance(current, dict):
        return "unknown"
    if current:
        flag = current.get("isTest", 0)
        if type(flag) not in (bool, int) or flag not in (0, 1):
            return "unknown"
        if not flag:
            return "resume"
    used = uint(activity.get("count"))
    return "unknown" if used is None else "free" if used == 0 else "used"


def reward_balance(record):
    bag = project_bag(record.get("itemsBag"), False)
    if bag is None:
        return None
    return sum(row["quantity"] for row in bag["rows"] if row["itemId"] == 105200006)


def stopped(status, score=0, reward=None, known=False):
    return dict(cells=[], next=0, water=0, score=score, remainingMs=0, status=status, reward=reward, scoreKnown=known)


def parse_turn(reply, practice):
    activity = reply.get("jiuZhuanAct")
    if not isinstance(activity, dict):
        return stopped("unknown")
    known = reply.get("score") is not None
    score = uint(reply.get("score"), 2147483647) if known else 0
    end = reply.get("isEnd", 0)
    if score is None or type(end) not in (bool, int) or end not in (0, 1):
        return stopped("unknown")
    if end:
        reward = reply.get("reward")
        amount = None
        if not practice and isinstance(reward, dict) and uint(reward.get("id")) == 105200006:
            amount = uint(reward.get("count"))
        return stopped("ended", score, amount, known)
    current = activity.get("curEliminate")
    if not isinstance(current, dict) or current.get("isTest", 0) not in (0,1) or bool(current.get("isTest")) != practice:
        return stopped("unknown")
    pool = current.get("ballPool")
    tier = uint(current.get("nextId"), 9)
    used = uint(current.get("jingDanNum", 0), 3)
    ms = uint(current.get("ut"), 300000)
    if (not isinstance(pool, list) or len(pool) != 7 or not tier or used is None or ms is None or
            any(not isinstance(row, list) or len(row) != 6 for row in pool)):
        return stopped("unknown")
    cells = []
    for row in pool:
        for v in row:
            if len(cells) in MASK:
                cells.append(0)
            elif type(v) is int and v <= 9:
                cells.append(max(-1, v))
            else:
                return stopped("unknown")
    return dict(cells=cells, next=tier, water=3-used, score=score, remainingMs=ms, status="playing", reward=None, scoreKnown=known)


class AlchemySession:
    def __init__(self):
        self.active = None

    def play(self, record, kind, position, send):
        identity = record.get("_id")
        if not identity:
            return stopped("unknown")
        deadline = None
        if kind in ("practice", "free", "resume"):
            act = record.get("jiuZhuanAct")
            current = act.get("curEliminate") if isinstance(act, dict) else None
            if current is not None and not isinstance(current, dict):
                return stopped("unknown")
            if current:
                flag = current.get("isTest", 0)
                if type(flag) not in (bool, int) or flag not in (0, 1):
                    return stopped("unknown")
            state = entry_status(record)
            ongoing = state=="resume"
            if kind == "resume":
                if not ongoing:
                    return stopped("no-game")
                route, args = SYNC, {}
            else:
                if ongoing:
                    return stopped("resume-required")
                if kind == "free" and state!="free":
                    return stopped("no-free")
                route, args = START, ({"isTest": 1} if kind == "practice" else {})
            practice = kind == "practice"
        elif kind in ("move", "finish"):
            if self.active is None or self.active[0] != identity:
                return stopped("no-game")
            _, practice, turn, deadline = self.active
            route, args = STEP, {}
            if kind == "move":
                if (type(position) is not int or not 0 <= position < 42 or position in MASK or
                        turn["cells"][position] not in (0,-1) or turn["cells"][position] == -1 and not turn["water"]):
                    return stopped("illegal")
                if monotonic() < deadline:
                    args = {"pos": {"x": position % 6, "y": position // 6}}
        else:
            return stopped("illegal")
        self.active = None
        reply = send(route, args)
        if not isinstance(reply, dict) or type(reply.get("code")) is not int:
            return stopped("unknown")
        if reply["code"] != 200:
            return stopped("rejected")
        if kind == "resume" and reply.get("isEnd", 0) == 0:
            # The save-wide score is unrelated to the ongoing alchemy round.
            reply = {"jiuZhuanAct": dict(act, curEliminate=dict(current, ut=reply.get("ut"))),
                     "score": reply.get("score",current.get("score"))}
        result = parse_turn(reply, practice)
        if kind in ("free","resume"):
            result["rewardBefore"] = reward_balance(record)
        if result["status"] == "playing":
            if not args and kind in ("finish","move"):
                return stopped("unknown")
            now = monotonic()
            if deadline is not None:
                result["remainingMs"] = min(result["remainingMs"], max(0,round((deadline-now)*1000)))
            self.active = (identity, practice, result, now + result["remainingMs"]/1000)
        return result
