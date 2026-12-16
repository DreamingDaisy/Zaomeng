"""Bounded local match-three chooser for the original horse event."""
from daily_runtime import Condition,Uncertain,integer

def best_swap(pool):
    if not isinstance(pool,list) or not 3<=len(pool)<=12 or any(not isinstance(r,list) or len(r)!=len(pool[0]) for r in pool) or not 3<=len(pool[0])<=12:raise Condition('StateUnverified')
    if any(type(v) is not int or v<0 or v>100 for row in pool for v in row):raise Condition('StateUnverified')
    board=[r[:] for r in pool];h=len(board);w=len(board[0])
    def matched():
        cells=set()
        for y in range(h):
            for x in range(w):
                if x+2<w and board[y][x]==board[y][x+1]==board[y][x+2]:
                    end=x+3
                    while end<w and board[y][end]==board[y][x]:end+=1
                    cells.update((xx,y) for xx in range(x,end))
                if y+2<h and board[y][x]==board[y+1][x]==board[y+2][x]:
                    end=y+3
                    while end<h and board[end][x]==board[y][x]:end+=1
                    cells.update((x,yy) for yy in range(y,end))
        return len(cells)
    best=None
    for y in range(h):
        for x in range(w):
            for xx,yy in ((x+1,y),(x,y+1)):
                if xx>=w or yy>=h:continue
                board[y][x],board[yy][xx]=board[yy][xx],board[y][x]
                score=matched()
                board[y][x],board[yy][xx]=board[yy][xx],board[y][x]
                if best is None or score>best[0]:best=(score,{'oldPos':{'x':x,'y':y},'newPos':{'x':xx,'y':yy}})
    return best[1]

def play(j):
    info=j.ctx.query('scene.holidayHandler.getEliminateActInfo',{})
    if not isinstance(info.get('eliminateAct'),dict):raise Condition('NotOpen')
    reply=j.act('scene.holidayHandler.startEliminate',{'num':1})
    for _ in range(50):
        current=reply.get('curEliminate')
        if not isinstance(current,dict):raise Uncertain()
        if current.get('isWin') is True:
            j.read_rewards(reply);return
        if current.get('isWin') is False:raise Condition('ConditionNotMet')
        if integer(current.get('roleHp'))==0:raise Condition('ConditionNotMet')
        reply=j.act('scene.holidayHandler.useBallEliminate',best_swap(current.get('ballPool')))
    raise Uncertain()
