"""Compare prepared daily choices with the independent dungeon catalogs."""
from pathlib import Path
from collections import Counter
import csv
import json
import sys

project = Path(__file__).resolve().parents[1]
core = project / "src/DreamAssistant.Core/Data"
backend = project / "backend"
def read(path):
    return json.loads(path.read_text(encoding="utf-8"))

daily = read(backend/"daily-operations.json")
if daily != read(core/"daily-operations.json"):
    raise ValueError("前后端配置不同")
catalog = {t["id"]: t for t in read(core/"catalog.json")["tasks"]}
nightmares = {r["name"]:r for r in read(backend/"nightmare-execution-maps.json") if not r["continuation"]}
rohan = {r["mapId"]:r["name"] for r in read(backend/"rohan-execution-maps.json")}
rows=[]
for case in daily["cases"]:
    key=case["definitionId"]
    task=catalog[key]
    labels={f["key"]:next(o["text"].strip() for o in f["options"] if o["index"]==case[f["key"]] and not o["isSeparator"])
            for f in task["fields"] if f["type"]=="choice"}
    target=labels.get("target","")
    routes=case["battles"]
    rules=[]
    for route in routes:
        if route["countFromField"] is True:
            rules.append("输入次数")
        elif route["countFromField"] is False and route["count"]==1:
            rules.append("固定 1 次")
        else:
            raise ValueError((key,target,route["count"]))
    state="按配置执行"
    if not routes:
        state="无对应路线"
    elif key=="RCP-020":
        actual=rohan[routes[0]["phases"][0]]
        if actual!=target+("" if not case["mode"] else str(case["mode"]+1)+"阶"):
            state="原选择对应低阶"
    elif key=="RCP-032":
        expected=nightmares["噩梦"+target.replace("钟暑","钟晷")]
        if len(routes)!=1 or routes[0]["phases"]!=expected["phases"]:
            raise ValueError(target)
        state="独立副本补齐" if case["target"]==6 else "与独立副本一致"
    route_names=[" → ".join(daily["routeNames"][str(v)] for v in b["phases"]) for b in routes]
    rows.append([key,task["name"],target,labels.get("mode",""),state,"；".join(route_names),"；".join(rules)])
if len(rows)!=193 or len({tuple(row[:4]) for row in rows})!=len(rows):
    raise ValueError("组合遗漏或重复")
with Path(sys.argv[1]).open("w",encoding="utf-8-sig",newline="") as stream:
    writer=csv.writer(stream)
    writer.writerow(["方案项","任务","目标","所选阶数","核对结果","实际关卡顺序","各目标执行次数"])
    writer.writerows(rows)
print(Counter(r[4] for r in rows))
