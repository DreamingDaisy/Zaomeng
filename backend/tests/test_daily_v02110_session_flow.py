import copy,time,unittest,uuid,socket,threading
from unittest.mock import patch
import official_game_backend as b
import material_trial as m
from test_official_game_backend import FakeConnection, fixture_entry_version
from test_daily_operations import job,options,Context
from pomelo_codec import PackageStream,decode_message

class ResponseDeadlineTests(unittest.TestCase):
    def test_real_socket_timeout_preserves_connection_and_late_id_cannot_answer_next_rpc(self):
        client,server=socket.socketpair();client.settimeout(.1);server.settimeout(2);problems=[];received=[]
        def serve():
            try:
                parser=PackageStream();ready=[]
                def receive():
                    while not ready:ready.extend(parser.feed(server.recv(65536)))
                    return ready.pop(0)
                self.assertEqual(receive().type,1)
                server.sendall(b.package(1,b.compact({'code':200,'sys':{'heartbeat':0,'dict':{}}})))
                self.assertEqual(receive().type,2)
                first=decode_message(receive().body);received.append(first.route)
                second=decode_message(receive().body);received.append(second.route)
                # Deliberately deliver the first500 only while the second RPC
                # is waiting. Matching by arrival order would misattribute it.
                server.sendall(b.package(4,b'\x04'+b.varint(first.id)+b.compact({'code':500}))+b.package(4,b'\x04'+b.varint(second.id)+b.compact({'code':200})))
                server.recv(1)
            except Exception as error:problems.append(error)
            finally:server.close()
        thread=threading.Thread(target=serve);thread.start()
        connection=b.PomeloConnection('fixture.invalid',1,{}, {},socket_factory=lambda *a,**k:client)
        try:
            with self.assertRaises(b.RequestTimeout):connection.request(m.FINISH,{'dungeonId':60},timeout=.02)
            self.assertTrue(connection.connected)
            self.assertEqual(connection.request(m.BOSS,{},timeout=1),{'code':200})
            self.assertTrue(connection.connected);self.assertFalse(connection.retired)
            self.assertEqual(received,[m.FINISH,m.BOSS])
        finally:connection.close();thread.join(3)
        self.assertFalse(thread.is_alive());self.assertEqual(problems,[])

    def test_only_notice_timeout_may_continue_to_real_settlement(self):
        calls=[];trial=m.MaterialTrial();rid=str(uuid.uuid4())
        def send(route,body):
            calls.append(route)
            if route==m.CREATE:return {'code':200,'drops':{'id':60,'copyId':1,'newDrops':[]}}
            if route==m.SETTLE:return {'code':200}
            self.fail(route)
        def notice(route,body):calls.append(route);raise b.RequestTimeout('TimedOut')
        req=dict(runId=rid,mapId=60,doNotClear=True,allowPointCurrency=False)
        self.assertEqual(trial.begin(req,send,notice_send=notice)['status'],'entered')
        self.assertEqual(trial.settle(rid,send)['status'],'confirmed')
        self.assertEqual(calls,[m.CREATE,m.FINISH,m.SETTLE])
        trial.settle(rid,lambda *_:self.fail('settlement replay'))

    def test_creation_deadline_stays_unknown_and_does_not_replay(self):
        calls=[];trial=m.MaterialTrial();req=dict(runId=str(uuid.uuid4()),mapId=60,doNotClear=True,allowPointCurrency=False)
        def send(route,body):calls.append(route);raise b.RequestTimeout('TimedOut')
        self.assertEqual(trial.begin(req,send)['status'],'uncertain')
        self.assertEqual(trial.begin(req,lambda *_:self.fail('entry replay'))['status'],'uncertain')
        self.assertEqual(calls,[m.CREATE])

class SameConnectorReadbackTests(unittest.TestCase):
    def setUp(self):
        FakeConnection.created=[];FakeConnection.scene_id='object-for-slot-2';FakeConnection.reject=None
        self.session=b.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        self.session.connect({'uid':'123','userName':'synthetic','displayName':'测试','token':'TEST-ONLY','userAgent':'test-agent'})
        self.session.select(1);self.connection=self.session.connection
        original=self.connection.request
        self.connection.request=lambda r,body: {'code':200} if r==b.ROUTE_LEAVE else original(r,body)
    def tearDown(self):self.session.disconnect()

    def test_leave_save_preserves_account_and_can_enter_again(self):
        old = self.session.snapshot()
        self.session.inventory_actions.targets["fixture"] = object()
        self.session.alchemy.active = ("old",)
        result = self.session.command({"id":4,"command":"leave-save","rid":1})
        self.assertTrue(result["connected"])
        self.assertIsNone(result["resources"])
        self.assertIsNone(result["selectedRid"])
        self.assertEqual(result["account"],old["account"])
        self.assertEqual(result["saves"],old["saves"])
        self.assertFalse(self.session.inventory_actions.targets)
        self.assertIsNone(self.session.alchemy.active)
        self.assertFalse(self.session.daily_scene)
        self.assertEqual(self.session.select(1)["selectedRid"],1)
        self.assertIs(self.session.connection,self.connection)

    def test_leave_save_never_clears_a_different_save_or_reuses_uncertain_connection(self):
        for rid in (True,2,None):
            with self.assertRaises(b.BackendError):
                self.session.command({"id":4,"command":"leave-save","rid":rid})
        self.assertEqual(self.session.selected,1)
        self.connection.request=lambda r,body: {"code":500}
        with self.assertRaises(b.BackendError):
            self.session.command({"id":5,"command":"leave-save","rid":1})
        self.assertFalse(self.session.snapshot()["connected"])

    def test_inventory_refresh_projects_current_rows_and_slots_on_same_connector(self):
        original = self.connection.request
        calls = []
        stack_quantity = 150

        def receive(route, body):
            calls.append(route)
            reply = original(route, body)
            if route == b.ROUTE_SCENE:
                reply["curRecord"].update(
                    itemsBag={"itemCount": 3, "items": [
                        {"id": 110000003, "count": stack_quantity},
                        {"id": 119310001, "count": 2},
                    ]},
                    equipsBag={"itemCount": 5, "items": {
                        "equipment-entity": {"id": 200001002, "atk": 12.5, "hit": 2.75,
                                             "level": 0, "entityId": "private-entity"}
                    }},
                )
            return reply

        self.connection.request = receive
        first = self.session.command({"id": 4, "command": "inventory"})
        stack_quantity += 1
        fresh = self.session.command({"id": 5, "command": "inventory"})
        self.assertEqual(calls, [b.ROUTE_LEAVE, b.ROUTE_ENTRY, b.ROUTE_SCENE] * 2)
        self.assertEqual(fresh["session"]["selectedRid"], 1)
        items = fresh["inventory"]["items"]
        self.assertEqual((items["capacity"], items["used"]), (3, 2))
        self.assertEqual(first["inventory"]["items"]["rows"][0]["quantity"], 150)
        self.assertEqual([(r["name"], r["category"], r["quantity"]) for r in items["rows"]],
                         [("蜈蚣皮", "材料", 151), ("风廉麟甲制作书", "制作书", 2)])
        equipment = fresh["inventory"]["equipment"]["rows"][0]
        self.assertEqual(equipment["attributes"], {"atk": 13, "hit": 2.75})
        self.assertEqual(equipment["level"], 0)
        self.assertNotIn("private-entity", repr(fresh))

    def test_inventory_projection_distinguishes_missing_empty_and_unknown_capacity(self):
        from inventory_projection import project_inventory
        self.assertIsNone(project_inventory({})["items"])
        self.assertEqual(project_inventory({"itemsBag": {"itemCount": 8}})["items"],
                         {"capacity": 8, "used": 0, "rows": []})
        bag = project_inventory({"itemsBag": {"items": [{"id": 42, "count": "12"}]}})["items"]
        self.assertIsNone(bag["capacity"])
        self.assertEqual((bag["used"], bag["rows"][0]["quantity"]), (1, 12))
        self.assertIsNone(project_inventory({"itemsBag": {"items": [{"id": 42}]}})["items"])

    def test_nonempty_feathers_and_weekly_shop_purchases_follow_the_selected_scene(self):
        original = self.connection.request

        def receive(route, body):
            reply = original(route, body)
            if route == b.ROUTE_SCENE:
                reply["curRecord"].update(
                    featherBag={"itemCount": 60, "items": [
                        {"itemId": 691000001, "entityId": "fixture-private", "count": 2},
                        {"id": 692000001, "lock": 1},
                        {"itemId": 693000001, "level": 12},
                    ]},
                    weekBuyGoodsNum=[{"itemId": 120320007, "num": 1}],
                )
            return reply

        self.connection.request = receive
        result = self.session.command({"id": 4, "command": "inventory"})
        self.assertEqual(result["session"]["selectedRid"], 1)
        inventory = result["inventory"]
        feathers = inventory["feathers"]
        self.assertEqual((feathers["capacity"], feathers["used"]), (60, 3))
        self.assertEqual([(r["itemId"], r["quantity"], r["qualityCode"]) for r in feathers["rows"]],
                         [(691000001, 2, 1), (692000001, 1, 2), (693000001, 1, 3)])
        self.assertNotIn("fixture-private", repr(inventory))
        self.assertEqual(inventory["weeklyShopPurchases"], {120320007: 1})

    def test_weekly_shop_counts_distinguish_empty_missing_and_inconsistent_data(self):
        from inventory_projection import project_weekly_shop_purchases

        self.assertEqual(project_weekly_shop_purchases([]), {})
        row = {"itemId": "120320007", "num": "0"}
        self.assertEqual(project_weekly_shop_purchases([row]), {120320007: 0})
        for invalid in (None, {}, [row, row], [{"id": 120320007, "num": 1}], [{"itemId": 120320007}], [row | {"num": -1}]):
            self.assertIsNone(project_weekly_shop_purchases(invalid))

    def test_equipment_projection_preserves_catalog_quality_part_and_lock_states(self):
        from inventory_projection import project_inventory

        rows = project_inventory({'equipsBag': {'items': [
            {'id': 200001002, 'entityId': 'private-a'},
            {'id': 235000007, 'entityId': 'private-b', 'lock': '1'},
            {'id': 211011001, 'entityId': 'private-c', 'lock': False},
            {'id': 42, 'entityId': 'private-d', 'lock': 'unexpected'},
        ]}})['equipment']['rows']
        self.assertEqual([(r['qualityCode'], r['equipmentPart'], r['locked']) for r in rows],
                         [(0, 'weapon', False), (31, 'ornament', True), (1101, 'armor', False), (None, None, None)])
        self.assertNotIn('private-', repr(rows))

    def test_companion_actions_roundtrip_and_single_use(self):
        original=self.connection.request
        for mount in (False, True):
            field, group, label=("horseList","horses","mounts") if mount else ("petList","pets","pets")
            for player, action in enumerate(("release","first","second")):
                members=[dict(entityId="unit-a;同名",id=1000100 if mount else 2000100,status=0,lock=0),
                         dict(entityId="unit-b;同名",id=1000100 if mount else 2000100,status=0,lock=0)]
                calls=[]
                def receive(route,body):
                    if route.startswith("scene.animalHandler."):
                        calls.append((route,body))
                        if player:members[1]["status"]=player
                        else:members.pop(1)
                        return {"code":200,"entityId":"unit-b"}
                    reply=original(route,body)
                    if route==b.ROUTE_SCENE:
                        reply["curRecord"].update({field:{"itemCount":12,group:copy.deepcopy(members)},
                            "p1":{"kindName":"悟空","level":10},"p2":{"kindName":"八戒","level":10}})
                        reply.setdefault("user",{})["isPassword"]=0
                    return reply
                self.connection.request=receive
                bag=self.session.command({"id":4,"command":"inventory"})["inventory"][label]
                tag=bag["rows"][1]["comparisonTag"]
                key=bag["actions"][tag][action]
                self.assertNotIn("unit-b",str(bag))
                request={"id":5,"command":"inventory-action","actionKey":key}
                result=self.session.command(request)
                self.assertEqual(result["status"],"completed")
                after=result["inventory"][label]
                if player:self.assertEqual(after["actions"][tag],{"player":player})
                else:self.assertNotIn(tag,after["actions"])
                self.assertEqual(self.session.command(request)["status"],"stale")
                verb=("rideHorse" if mount else "fightPet") if player else ("freeHorse" if mount else "freePet")
                self.assertEqual(calls,[("scene.animalHandler."+verb,{"entityId":"unit-b",**({"pNum":player} if player else {})})])

    def test_companion_actions_require_current_individual_and_confirmed_change(self):
        from inventory_actions import InventoryActions,still_available,change_observed
        actions=InventoryActions()
        row={"id":1000100,"entityId":"a;小马","status":0,"lock":0}
        record={"_id":"mock","horseList":{"horses":[row],"itemCount":3}}
        def get(user={}):
            bag=actions.snapshot(1,record,user)["mounts"]
            return next(iter(bag.get("actions",{}).values()),{})
        self.assertNotIn("release",get({"isPassword":2}))
        for field,value in (("lock",1),("status",2),("equipments",{"items":[1]}),("petCrystal",[1])):
            record["horseList"]["horses"]=[row|{field:value}]
            self.assertNotIn("release",get())
        record["horseList"]["horses"]=[row,row|{"entityId":"a;重名"}]
        self.assertNotIn("release",get())
        record["horseList"]["horses"]=[row]
        old=get()["release"]
        current=get()["release"]
        self.assertIsNone(actions.take(old,1,record))
        self.assertIsNone(actions.take(current,2,record))
        target=actions.take(current,1,record)
        self.assertFalse(change_observed(target,record))
        self.assertFalse(change_observed(target,{}))
        self.assertFalse(still_available(target,record,{"isPassword":2}))
        row["level"]=7
        self.assertFalse(still_available(target,record,{}))

    def test_companion_bags_use_the_selected_record_and_do_not_export_entity_ids(self):
        original = self.connection.request

        def receive(route, body):
            reply = original(route, body)
            if route == b.ROUTE_SCENE:
                reply['curRecord']['petList'] = {'itemCount': 12, 'pets': [{
                    'id': 2000100, 'entityId': 'private-pet;小灰', 'level': '17',
                    'hpQualification': 204, 'atkQualification': 0, 'defQualification': -1,
                }]}
                reply['curRecord']['horseList'] = {'itemCount': 5, 'horses': {
                    'private-map-key': {'id': 1000100, 'entityId': 'private-mount', 'level': 7},
                }}
            return reply

        self.connection.request = receive
        result = self.session.command({'id': 4, 'command': 'inventory'})
        self.assertEqual(result['session']['selectedRid'], 1)
        pets = result['inventory']['pets']
        self.assertEqual((pets['used'], pets['capacity']), (1, 12))
        from inventory_projection import comparison_tag
        expected_scope=comparison_tag('capture',self.session.daily_scene['curRecord']['_id'])
        self.assertEqual(pets['comparisonScope'],expected_scope)
        self.assertEqual(pets['rows'][0], {
            'comparisonTag': comparison_tag(expected_scope,'pets','private-pet'),
            'speciesId': 2000100, 'name': '小灰', 'speciesName': '鼠仔', 'level': 17,
            'healthAptitude': 204, 'attackAptitude': 0, 'defenseAptitude': None,
            'potential': None, 'bone': None, 'spirit': None, 'isBaby': False,
        })
        mounts = result['inventory']['mounts']
        self.assertEqual(mounts['comparisonScope'],expected_scope)
        self.assertEqual(mounts['rows'][0]['comparisonTag'],comparison_tag(expected_scope,'horses','private-mount'))
        self.assertEqual((mounts['used'], mounts['capacity'], mounts['rows'][0]['name']), (1, 5, '玄武'))
        self.assertNotIn('private-', repr(result['inventory']))

    def test_companion_bags_distinguish_empty_from_unverified(self):
        from inventory_projection import project_inventory

        self.assertIsNone(project_inventory({})['pets'])
        self.assertIsNone(project_inventory({'petList': {'itemCount': 12}})['pets'])
        self.assertEqual(project_inventory({'petList': {'itemCount': 12, 'pets': []}})['pets'],
                         {'capacity': 12, 'used': 0, 'rows': []})
        row = {'id': 42, 'entityId': 'test-entity'}
        mount = project_inventory({'horseList': {'itemCount': 0, 'horses': [row]}})['mounts']
        self.assertEqual((mount['used'], mount['capacity'], mount['rows'][0]['level']), (1, None, None))
        same_prefix = [row | {'entityId': 'test-entity;' + name} for name in ('甲', '乙')]
        repeated = project_inventory({'horseList': {'horses': same_prefix}})['mounts']
        self.assertEqual((repeated['used'], [r['name'] for r in repeated['rows']]), (2, ['甲', '乙']))
        self.assertIsNone(project_inventory({'petList': {'pets': [row, row]}})['pets'])
        self.assertIsNone(project_inventory({'petList': {'pets': [row | {'entityId': ';样例'}]}})['pets'])

    def test_resource_reads_do_not_repeat_gate_auth_or_replace_connector(self):
        created=len(FakeConnection.created);token=self.session._token;tasks=self.session.daily_tasks
        calls=[];original=self.connection.request
        self.connection.request=lambda r,body:(calls.append(r) or original(r,body))
        for _ in range(4):self.assertTrue(self.session.read_resources(True)['connected'])
        self.assertEqual(calls,[b.ROUTE_LEAVE,b.ROUTE_ENTRY,b.ROUTE_SCENE]*4)
        self.assertEqual(len(FakeConnection.created),created)
        self.assertIs(self.session.connection,self.connection);self.assertIs(self.session.daily_tasks,tasks)
        self.assertEqual(self.session._token,token);self.assertEqual(self.session.selected,1)

    def test_entry_rejection_clears_scene_but_keeps_login_and_allows_selection_again(self):
        FakeConnection.reject=b.ROUTE_ENTRY;created=len(FakeConnection.created);self.session.daily_tasks.uncertain=True
        with self.assertRaisesRegex(b.BackendError,'EntryRejected'):self.session.read_resources(True)
        result=self.session.snapshot()
        self.assertTrue(result['connected']);self.assertIsNone(result['selectedRid'])
        self.assertEqual(len(result['saves']),3);self.assertIsNotNone(self.session._token)
        self.assertEqual(len(FakeConnection.created),created)
        FakeConnection.reject=None
        self.assertEqual(self.session.command({'command':'select','rid':1})['selectedRid'],1)
        self.assertFalse(self.session.daily_tasks.uncertain)

    def test_rejected_leave_does_not_sign_out_or_erase_scene(self):
        self.connection.request=lambda *_:{'code':500}
        with self.assertRaisesRegex(b.BackendError,'EntryRejected'):self.session.read_resources(True)
        self.assertTrue(self.session.snapshot()['connected']);self.assertEqual(self.session.selected,1)
        self.assertEqual(self.session.daily_scene['curRecord']['_id'],'object-for-slot-2')

    def test_completed_unknown_step_is_not_replayed_when_resources_are_recovered(self):
        tasks=self.session.daily_tasks;rid=str(uuid.uuid4())
        tasks.cache[rid]=( ('run','workflow',0),{'status':'uncertain'} );tasks.uncertain=True
        self.session.read_resources(True)
        self.assertIs(self.session.daily_tasks,tasks);self.assertFalse(tasks.uncertain)
        self.assertEqual(tasks.cache[rid][1]['status'],'uncertain')

class CompetitionNativeFlowTests(unittest.TestCase):
    def test_ten_free_rounds_refresh_only_once_and_add_no_settlement_sleep(self):
        for pet,identity in ((False,'BTN-370062311'),(True,'BTN-370062317')):
            c=Context();counter='petArenaChallengeNum' if pet else 'arenaChallengeNum';c.scene['user'][counter]=10
            refreshes=[];c.refresh=lambda:(refreshes.append(1) or c.resources)
            coin='petArenaCoin' if pet else 'arenaCoin';grant='addPetArenaCoin' if pet else 'addArenaCoin';end_count=[0]
            def reply(route,body):
                if route.startswith('rank.'):return {'code':200,'rivalInfo':[{'recordId':'fixture-rival','uid':23,'rid':2}]}
                if route.endswith('.endBattle'):
                    end_count[0]+=1;return {'code':200,grant:150,coin:150*end_count[0]}
                return {'code':200}
            c.reply=reply;j=job(identity,'action',c,options=options(challengeCountMode='available'));j.prepare()
            with patch('daily_competition.time.sleep') as sleep:
                results=[j.execute(n,str(uuid.uuid4())) for n in range(10)]
            sleep.assert_not_called()
            self.assertTrue(all(r['status']=='confirmed' for r in results),results)
            self.assertEqual(refreshes,[1]);self.assertEqual(j.competition_remaining,0)
            self.assertEqual(sum(r.endswith('getCurRecordRankInfo') for r,_ in c.calls),10 if pet else 1)
            self.assertEqual(sum(r.startswith('rank.') for r,_ in c.calls),10 if pet else 1)
            self.assertEqual(sum(r.endswith('.beginBattle') for r,_ in c.calls),10)
            self.assertEqual(sum(g['amount'] for r in results for g in r['gains']),1500)

    def test_rejected_notice_does_not_hide_confirmed_end_battle(self):
        c=Context();c.reply=lambda r,body:({'code':200,'rivalInfo':[{'recordId':'rival','uid':23,'rid':2}]} if r.startswith('rank.') else {'code':500} if r in ('scene.mapHandler.exit',m.FINISH) else {'code':200,'addArenaCoin':150})
        j=job('RCP-002',ctx=c);j.prepare();result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual(result['status'],'confirmed');self.assertEqual(result['gains'][0]['amount'],150)
        self.assertTrue(c.calls[-1][0].endswith('.endBattle'))

    def test_rejected_begin_has_no_settlement_or_resource_readback(self):
        c=Context();refreshes=[];c.refresh=lambda:(refreshes.append(1) or c.resources)
        c.reply=lambda r,body:({'code':200,'rivalInfo':[{'recordId':'rival','uid':23,'rid':2}]} if r.startswith('rank.') else {'code':500} if r.endswith('.beginBattle') else {'code':200})
        j=job('RCP-002',ctx=c);j.prepare();result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual(result['status'],'rejected');self.assertEqual(result['code'],500)
        self.assertEqual(refreshes,[1]);self.assertFalse(any(r.endswith('.endBattle') or r==m.FINISH for r,_ in c.calls))

class SpiralNotificationTests(unittest.TestCase):
    def test_all_six_targets_continue_after_notice_rejection_but_require_real_settlement(self):
        for target in (2008,2009,2010,2011,2012,2023):
            for final_code in (200,500):
                trial=m.MaterialTrial();calls=[]
                def send(route,body):
                    calls.append((route,copy.deepcopy(body)))
                    if route==m.CREATE:return {'code':200,'drops':{'id':body['mid'],'copyId':123,'newDrops':[]}}
                    if route in (m.FINISH,m.BOSS):return {'code':500}
                    if route==m.SETTLE:return {'code':final_code if trial.map_id==target else 200}
                    if route==m.SPECIAL_REWARD:return {'code':200,'add':{'items':[{'id':102000015,'count':2}]}}
                    raise AssertionError(route)
                resources={'observedAt':int(time.time()*1000),'values':{},'quotas':[dict(id=2007,poolId='quota:2007',remaining=5,used=0,limit=5,period='daily'),dict(id=2023,poolId='quota:2023',remaining=1,used=0,limit=1,period='daily')]}
                for mid in (2007,target):
                    rid=str(uuid.uuid4());request=dict(runId=rid,mapId=mid,doNotClear=True,allowPointCurrency=False)
                    self.assertEqual(trial.begin(request,send,resources)['status'],'entered')
                    result=trial.settle(rid,send)
                self.assertEqual(result['status'],'confirmed' if final_code==200 else 'uncertain')
                self.assertEqual(sum(r==m.SETTLE for r,_ in calls),2)
                self.assertEqual(sum(r==m.SPECIAL_REWARD for r,_ in calls),int(final_code==200))
                if final_code==200:self.assertEqual(result['drops'][0]['quantity'],2)
                trial.settle(rid,lambda *_:self.fail('duplicate settlement'))
