"""Compare quick mainline roots and offline linked areas, without assuming a mandatory path."""
import csv,json,sys
from pathlib import Path
import xml.etree.ElementTree as ET
project=Path(__file__).resolve().parents[1]
maps={m["mapId"]:m for m in json.loads((project/"backend/mainline-execution-maps.json").read_text(encoding="utf8"))}
source={int(r.findtext("id")):r for r in ET.parse(sys.argv[1]).getroot()}
rows=[]
links={}
previews={}
if sorted(k for k in source if 0<k<100)!=list(range(1,66)):raise ValueError("mainline coverage")
for i in range(1,66):
    root=source[i]
    boss=(root.findtext("bossName") or "").strip()
    reward=(root.findtext("dropName") or "").strip()
    if not boss or not reward or root.findtext("name")!=maps[i]["name"]:
        raise ValueError(f"missing or mismatched mainline details {i}")
    previews[i]=dict(Name=maps[i]["name"],Control=maps[i]["controlId"],Boss=boss,Reward=reward)
    children=sorted((k,r.findtext("name")) for k,r in source.items() if 1001<=k<=1051 and r.findtext("fromId")==str(i))
    names="、".join(f"{name} #{key}" for key,name in children)
    if names:links[str(i)]=names
    rows.append([i,root.findtext("name"),maps[i]["name"],maps[i]["controlId"],root.findtext("prevId"),root.findtext("nextId"),names,boss,reward])
with (project.parent/"造梦行囊_主线65关核对.csv").open("w",encoding="utf-8-sig",newline="") as stream:
    writer=csv.writer(stream)
    writer.writerow(["主线编号","配置名称","本地执行名称","独立按钮","配置前置","配置后续","关联区域（不代表必经）","BOSS","配置副本奖励（非实得）"])
    writer.writerows(rows)
(project/"src/DreamAssistant.Core/Data/mainline-links.json").write_text(json.dumps(links,ensure_ascii=False,indent=2),encoding="utf8")
(project/"src/DreamAssistant.Core/Data/mainline-previews.json").write_text(json.dumps(previews,ensure_ascii=False,indent=2),encoding="utf8")
print(len(links),[r[:3] for r in rows if r[1]!=r[2]])
