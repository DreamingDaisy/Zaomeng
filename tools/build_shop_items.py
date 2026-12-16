"""Build the shop display data from the project's catalog and the local Prop.xml export."""
import json,sys,xml.etree.ElementTree as ET
from pathlib import Path
root=Path(__file__).resolve().parents[1]
data=root/"src/DreamAssistant.Core/Data"
items=json.loads((root/"backend/inventory-catalog.json").read_text(encoding="utf8"))["items"]
props={row.findtext("id"):row for row in ET.parse(sys.argv[1]).getroot()}
icons={}
for key,row in props.items():
    icon=row.findtext("resourceId","")
    if key not in items or row.findtext("name")!=items[key][0] or not icon.isdecimal() or int(icon)<=0:
        raise ValueError(key)
    icons[key]=int(icon)
if len(icons)!=2685:raise ValueError(len(icons))
current=json.loads((data/"item-icons.json").read_text(encoding="utf8"))
if len(current)!=2689 or not icons.items()<=current.items():raise ValueError("check full Prop.xml with build_reward_ranges.py")
icons=current
print("Mapped",len(icons),"item resources")
result={}
for offer in json.loads((data/"shop-preview.json").read_text(encoding="utf8"))["offers"]:
    key=str(offer["itemId"])
    name,kind,text=items[key][:3]
    prop=props[key]
    icon=prop.findtext("resourceId")
    if not (name==offer["name"]==prop.findtext("name") and icon.isdecimal() and int(icon)>0):
        raise ValueError(key)
    if not text.strip():
        if not (name.startswith("3级") and name.endswith("石") and prop.findtext("attributeT4")=="inject"):
            raise ValueError(key)
        kind="宝石"
        text=name[2:-1]+" · 配置值 "+prop.findtext("attributV1")
    result[key]=[name,kind,text]
if len(result)!=72:raise ValueError(len(result))
(data/"shop-items.json").write_text(json.dumps({"items":result},ensure_ascii=False,indent=2),encoding="utf8")
print("Matched",len(result),"shop items")
