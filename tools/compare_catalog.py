"""Join the original controls to resolved routes from a successful core check."""
import argparse
import csv
import json
from collections import Counter
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("controls",type=Path)
parser.add_argument("results",type=Path)
parser.add_argument("output",type=Path)
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
catalog = json.loads((root / "src/DreamAssistant.Core/Data/catalog.json").read_text(encoding="utf8"))["buttons"]
with args.controls.open(encoding="utf-8-sig",newline="") as f:
    original = list(csv.DictReader(f))
check = json.loads((args.results / "checks-result.json").read_text(encoding="utf8"))
if not any(r["name"]=="all_catalog_destinations_are_mapped_without_reclassifying_survival" and r["passed"]
           for r in check["results"]):
    raise ValueError("Run the current core checks first")
routes = json.loads((args.results / "feature-areas.json").read_text(encoding="utf8"))
by_id = {b["originalControlId"]:b for b in catalog}
current = {b["originalControlId"]:b for b in routes}
source = {int(b["控件编号"]):b for b in original}
if not (len(original)==len(catalog)==len(routes)==len(source)==369 and source.keys()==by_id.keys()==current.keys()):
    raise ValueError("Missing or duplicate control IDs")
destinations = {"stage":"副本刷取","quick":"副本刷取","routine":"日常任务","inventory":"物资管理",
    "template":"日常任务","account":"账号存档","survival":"生存推衍","companions":"宠物坐骑",
    "stop":"运行监视","west":"副本刷取","farming-help":"副本刷取","treasure-help":"物资管理"}
rows=[]
for control, old in source.items():
    item=by_id[control]
    route=current[control]["destination"]
    page=route["page"]
    if item["originalName"]!=old["控件原名"] or current[control]["name"]!=item["name"]:
        raise ValueError(f"Control mismatch {control}")
    status = "入口已核对，执行待实机"
    if page=="survival":
        status="按要求排除"
    elif page in ("farming-help","treasure-help"):
        status="已补使用说明"
    elif page=="quick":
        status={369733213:"已核对皇宫 3006，当前经悬赏进入",369393079:"选关及奖励预览已核对，原版未见直接开始回调",
                371302663:"扩展位置，原版未见直接选关或开始回调",371302686:"扩展位置，原版未见直接选关或开始回调"}.get(control,"已接主线范围，解锁进度待实机")
    elif page=="account" and control not in (369412258,372144961):
        status="官方网页入口，登录方式依网页"
    elif page=="companions" and route.get("group","").startswith("捕捉"):
        status="前台识别，实景效果待核"
    elif page=="template":
        status="独立配置，执行待实机"
    elif page=="west":
        status="已接单次确认，未实测扣款"
    label=route["label"]
    if page=="quick" and route.get("slot",0)>0:
        label+=f" · 位置 {route['slot']}"
    if page=="stage":
        label=" / ".join(item["originalPath"]+[item["name"]])
    if page=="routine" and route["group"]!="九转炼丹":
        label=route["group"]+" / "+item["name"]
    rows.append([control,old["控件原名"],old["按钮标题"],item["name"],destinations[page],label,status,route["description"]])
with args.output.open("w",encoding="utf-8-sig",newline="") as f:
    writer=csv.writer(f)
    writer.writerow(["原版编号","控件原名","原版标题","当前名称","所在页面","打开位置","验证范围","操作说明"])
    writer.writerows(rows)
print(len(rows), Counter(r[6] for r in rows))
