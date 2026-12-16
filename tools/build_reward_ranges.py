"""Join the pinned local public configuration tables for offline display only."""
import csv, hashlib, json, struct, sys, zlib
from pathlib import Path
import xml.etree.ElementTree as ET

project=Path(__file__).resolve().parents[1]
output=project/"src/DreamAssistant.Core/Data"
raw=Path(sys.argv[1]).read_bytes()
digest=hashlib.sha256(raw).hexdigest()
quality=json.loads((project/"backend/pet-quality.json").read_text(encoding="utf8"))
if raw[:3]!=b"mo2" or digest!=quality["sourceSha256"]:
    raise ValueError("Configuration does not match the local pet quality snapshot")
count=int.from_bytes(raw[3:5],"big")
pos=5+count*4
tables={}
for size in struct.unpack_from(f">{count}I",raw,5):
    entry=zlib.decompress(raw[pos:pos+size],-15)
    pos+=size
    n=int.from_bytes(entry[:2],"big")
    name=entry[4:2+n].decode()
    if name not in ("Dungeon.xml","Reward.xml","TaskType.xml","Prop.xml","Equipment.xml","Magicweapon.xml","Pet.xml","Horse.xml"):continue
    if name=="Equipment.xml":
        equipment_digest=hashlib.sha256(entry[4+n:]).hexdigest()
    rows=[{c.tag:c.text for c in r} for r in ET.fromstring(entry[4+n:])]
    tables[name]={r["id"]:r for r in rows}
    if len(tables[name])!=len(rows):raise ValueError(name)
if pos!=len(raw):raise ValueError("incomplete configuration")
tasks=json.loads((project/"backend/daily-config-tasktype.json").read_text(encoding="utf8"))
rewards={}
report=[]
wanted={}
wanted_report=[]
for q in tasks:
    if q["taskClass"] not in ("1","2","3","4"):continue
    task=tables["TaskType.xml"][q["id"]]
    ids={row[f"rewardId{i}"] for row in (q,task) for i in range(1,8)}
    if len(ids)!=1 or task["name"]!=q["name"] or task["taskClass"]!=q["taskClass"]:raise ValueError(q["id"])
    reward=tables["Reward.xml"][ids.pop()]
    items=[]
    for key,num in zip(reward["itemId"].split(";"),reward["num"].split(";"),strict=True):
        if key==num=="-1":continue
        if int(num)<1:raise ValueError(key)
        items.append(dict(Id=int(key),Name=tables["Prop.xml"][key]["name"],Count=int(num)))
    equip=reward["equipId"]
    if equip!="-1":items.append(dict(Id=int(equip),Name=tables["Equipment.xml"][equip]["name"],Count=None))
    group={"1":"side","2":"daily","3":"normal","4":"shenyu"}[q["taskClass"]]
    target=wanted if group in ("normal","shenyu") else rewards
    main=task["dungeonId"]
    if main!=q["dungeonId"] or (task.get("dungeonIds") or "")!=(q.get("dungeonIds") or ""):
        raise ValueError(("task location",q["id"]))
    extra=(task.get("dungeonIds") or "").split(";")
    places=[dict(Id=int(mid),Name=tables["Dungeon.xml"][mid]["name"]) for mid in
            dict.fromkeys([main]+[m for m in extra if m])]
    if not all(p["Name"] for p in places):raise ValueError(q["id"])
    target[q["id"]]=dict(DungeonId=int(main),Locations=places,TaskName=q["name"],RewardId=int(reward["id"]),Group=group,Souls=int(reward["spirit"]),Experience=int(reward["exp"]),Items=items)
    (wanted_report if target is wanted else report).append([q["id"],q["name"],group,reward["id"],reward["spirit"],reward["exp"],
        "、".join(f"{x['Name']} #{x['Id']}"+(f" × {x['Count']}" if x["Count"] else "（装备）") for x in items),
        f"{places[0]['Name']} #{main}","、".join(f"{x['Name']} #{x['Id']}" for x in places[1:]),
        "手动目标，地点仅供参考" if group in ("side","daily") and task["taskType"] not in ("0","1","3","9","10") else "按主地点配置"])
palace=[]
for row in tasks:
    if row["taskClass"]!="3":continue
    task=tables["TaskType.xml"][row["id"]]
    if task["dungeonId"]!=row["dungeonId"]:raise ValueError(row["id"])
    if task["dungeonId"]=="3006":
        if task["name"]!="守卫太宗" or task["targetId"]!="3006":raise ValueError(row["id"])
        palace.append(row["id"])
        if wanted[row["id"]]["DungeonId"]!=3006:raise ValueError(row["id"])
if sum(len(row["Locations"])>1 for row in rewards.values())!=12:raise ValueError("alternate locations")
if len(palace)!=19:raise ValueError("palace coverage")
def ranges(row,pet):
    keys=["hpQualification","atkQualification","defQualification"]
    if pet:keys+=["capacity","bone","wakan"]
    pairs=[list(map(int,row[k].split(";"))) for k in keys]
    if not all(len(x)==2 and 0<=x[0]<=x[1] for x in pairs):raise ValueError(row["id"])
    return dict(Minimum=[x[0] for x in pairs],Maximum=[x[1] for x in pairs])
limits={}
pets=tables["Pet.xml"]
for pet in pets.values():
    if pet["name"] not in ("鼠仔","兔仔","猴丸","炎马","雪团","鱼丸","孤犬"):continue
    target=pets[pet["devPetId"]]["name"]
    tag="Baby" if quality["isBaby"][pet["id"]] else "Normal"
    limits.setdefault(target,{})[tag]=ranges(pet,True)
for horse in tables["Horse.xml"].values():
    if horse["name"] in ("熊山君","金毛吼","青鬃狮王","小羊驼","烈焰羊驼"):
        limits[horse["name"]]=dict(Normal=ranges(horse,False))
if len(rewards)!=176 or len(limits)!=12 or sum("Baby" in v for v in limits.values())!=7:raise ValueError("coverage")
if len(wanted)!=189 or sum(r["Group"]=="normal" for r in wanted.values())!=169:raise ValueError("wanted coverage")
import re
def backend(filename):
    return json.loads((project/"backend"/filename).read_text(encoding="utf8"))
items=backend("inventory-catalog.json")["items"]
icons={}
for key,row in tables["Prop.xml"].items():
    if items[key][0]!=row["name"] or not row["resourceId"].isdecimal() or int(row["resourceId"])<=0:raise ValueError(key)
    icons[key]=int(row["resourceId"])
if len(icons)!=2689 or icons.keys()!=items.keys():raise ValueError("item resources")
sale_prices={}
for key,row in tables["Prop.xml"].items():
    if row["isSell"] not in ("0","1"):raise ValueError(key)
    if row["isSell"]=="1" and len(key)==9 and key.startswith("1"):
        price=int(row["price"])
        if price<=0:raise ValueError(key)
        sale_prices[key]=price
if len(sale_prices)!=1147:raise ValueError("prop sale coverage")
(project/"backend/item-sale-prices.json").write_text(json.dumps(sale_prices,sort_keys=True,indent=2),encoding="utf8")
gear_names=backend("inventory-catalog.json")["equipment"]
gear_icons={}
for table in ("Equipment.xml","Magicweapon.xml"):
    for key,row in tables[table].items():
        if key in gear_icons or key in icons or gear_names[key][0]!=row["name"] or not row["resourceId"].isdecimal() or int(row["resourceId"])<=0:
            raise ValueError(key)
        gear_icons[key]=int(row["resourceId"])
if len(gear_icons)!=801 or gear_icons.keys()!=gear_names.keys() or set(gear_icons.values()) & set(icons.values()):
    raise ValueError("equipment resources")
portraits={}
for table,field,names in [("Pet.xml","petHeadIcon",{p["id"]:p["name"] for p in backend("daily-config-pet.json")}),
                          ("Horse.xml","challengeIcon",backend("mount-names.json"))]:
    if tables[table].keys()!=names.keys():raise ValueError(table)
    for key,row in tables[table].items():
        if key in portraits or names[key]!=row["name"] or not re.fullmatch(r"[0-9]+(?:V[0-9]+)?\.png",row[field]):raise ValueError(key)
        portraits[key]=row[field]
if len(portraits)!=202:raise ValueError("companion resources")
for name,data in [("gear-icons",dict(sorted(gear_icons.items()))),("item-icons",dict(sorted(icons.items()))),("companion-icons",portraits),("wanted-rewards",wanted),("quest-rewards",rewards),("capture-ranges",limits)]:
    (output/(name+".json")).write_text(json.dumps(data,ensure_ascii=False,indent=2),encoding="utf8")
with (project.parent/"造梦行囊_176项任务奖励对照.csv").open("w",encoding="utf-8-sig",newline="") as stream:
    writer=csv.writer(stream)
    writer.writerow(["任务编号","名称","分组","奖励编号","配置灵魂","配置经验","物品与装备","主地点","其他候选地点","地点用途"])
    writer.writerows(report)
with (project.parent/"造梦行囊_189项悬赏奖励对照.csv").open("w",encoding="utf-8-sig",newline="") as stream:
    writer=csv.writer(stream)
    writer.writerow(["悬赏编号","名称","分组","奖励编号","配置灵魂","配置经验","物品与装备","主地点","其他候选地点","地点用途"])
    writer.writerows(wanted_report)
print(len(rewards),len(wanted),len(limits),digest)

craft=json.loads((output/"crafting-recipes.json").read_text(encoding="utf8"))
if craft["sourceSha256"]["Equipment.xml"]!=equipment_digest:raise ValueError("Equipment source mismatch")
keys="hpMax mpMax atk phyDef magRes hit dodge critical reHP reMP suckBlood backLash lucky reduceMagDef guardian toughness soulCritical soulToughness soulAtk soulPhydef".split()
labels="生命 魔法 攻击 防御 魔抗 命中 闪避 暴击 回血 回魔 吸血 反伤 幸运 破魔 守护 韧性 魂击率 魂御率 灵魂攻击 灵魂防御".split()
gear={}
summary=[]
for recipe in craft["recipes"]:
    if recipe["kind"]!="equipment":continue
    key=str(recipe["resultItemId"])
    row=tables["Equipment.xml"][key]
    if row["name"]!=recipe["name"] or key in gear:raise ValueError(key)
    fixed=(row["sureAttr"] or "").split(";") if row["sureAttr"] else []
    random=(row["randomT"] or "").split(";") if row["randomT"] else []
    rolls=int(row["randomNum"] or 0)
    permitted=set(fixed+random) if random or fixed else {k for k in keys if row[k]!="0"}
    if not permitted or not permitted.issubset(keys) or not 0<=rolls<=len(random):raise ValueError(key)
    stats={}
    record=[recipe["id"],key,row["name"],rolls]
    for k in keys:
        if k not in permitted:
            record.append("")
            continue
        lo,hi=map(float,row[k].split(";"))
        if not 0<lo<=hi:raise ValueError((key,k))
        stats[k]=dict(Min=lo,Max=hi,Random=k in random)
        record.append(("随机 " if k in random else "")+row[k].replace(";","–"))
    gear[key]=dict(Stats=stats,Rolls=rolls)
    summary.append(record)
if len(gear)!=310:raise ValueError("equipment coverage")
(output/"gear-limits.json").write_text(json.dumps(gear,ensure_ascii=False,indent=2),encoding="utf8")
with (project.parent/"造梦行囊_310件打造属性对照.csv").open("w",encoding="utf-8-sig",newline="") as stream:
    writer=csv.writer(stream)
    writer.writerow(["制作书编号","装备编号","名称","随机属性数"]+labels)
    writer.writerows(summary)
print(len(gear),"equipment",sum(g["Rolls"]>0 for g in gear.values()),"random")
