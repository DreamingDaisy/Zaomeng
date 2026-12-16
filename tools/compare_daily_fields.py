"""Compare the legacy controls with the core-generated independent daily plan."""
import csv
import json
import sys
from pathlib import Path

source, defaults, destination = map(Path, sys.argv[1:])
with source.open(encoding="utf-8-sig", newline="") as stream:
    controls = [row for row in csv.DictReader(stream) if row["助手方案项"] != "RCP-007"]
tasks = json.loads(defaults.read_text(encoding="utf8"))["tasks"]
catalog = json.loads((Path(__file__).resolve().parents[1]/"src/DreamAssistant.Core/Data/catalog.json").read_text(encoding="utf8"))
fields = {f["originalControlId"]: (t["id"], f) for t in catalog["tasks"] for f in t["fields"]}
fields[372553732] = ("BTN-370062323", {"key":"enabled","options":[]})
sequence = [row["助手方案项"] for row in sorted((r for r in controls if r["类型"]=="选择框"),
                                            key=lambda r:int(r["原版调度次序"]))]
if len(sequence)!=34 or sequence!=[task["definitionId"] for task in tasks]:
    raise ValueError("日常顺序不一致")
results = []
for row in controls:
    control=int(row["控件编号"])
    owner, field=fields[control]
    pos=sequence.index(owner)
    task=tasks[pos]
    key=field["key"]
    value=int(task["enabled"]) if key=="enabled" else task["values"][key]
    expected=int(row["原版重置值"])
    labels=" | ".join(str(o["index"])+"="+o["text"] for o in field["options"])
    if owner!=row["助手方案项"] or expected!=value or labels!=row["原版下拉选项_保持编号"]:
        raise ValueError(row["控件原名"])
    results.append([pos+1,owner,key,control,row["控件原名"],expected,value,labels])
if len(set(r[3] for r in results))!=len(results) or len(results)!=75 or len({(r[1],r[2]) for r in results})!=sum(len(t["values"])+1 for t in tasks):
    raise ValueError("重复或缺失字段")
with destination.open("w",encoding="utf-8-sig",newline="") as stream:
    report=csv.writer(stream)
    report.writerow(["当前顺序","方案项","字段","控件编号","原版控件","原版重置值","程序默认值","原版与程序一致的选项编号及文字"])
    report.writerows(sorted(results))
print("34 项顺序和 75 个字段的编号、初值、选项一致。")
