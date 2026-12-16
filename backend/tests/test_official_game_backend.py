import copy
import hashlib
import json
import socket
import struct
import sys
import threading
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import official_game_backend as b
from pomelo_codec import PackageStream, PomeloProtobuf, decode_message


class CodecTests(unittest.TestCase):
    def test_original_upstream_encoder_fixtures(self):
        fixtures = json.loads((Path(__file__).parent / "upstream-synthetic-fixtures.json").read_text(encoding="utf-8"))
        _, schemas = b.load_schemas()
        encoder = b.RequestCodec({**schemas, **fixtures["extra"]})
        for case in fixtures["cases"]:
            with self.subTest(route=case["route"]):
                wire = encoder.encode_body(case["route"], case["value"])
                self.assertEqual(bytes.fromhex(case["hex"]), wire)
                self.assertEqual(case["value"], encoder.decode(case["route"], wire))

    def test_gate_uid_is_double_and_scene_is_object(self):
        client, _ = b.load_schemas()
        encoder = b.RequestCodec(client)
        self.assertEqual(b"\x09" + struct.pack("<d", 123), encoder.encode_body(b.ROUTE_GATE, {"uid": 123}))
        self.assertEqual(b"{}", encoder.encode_body(b.ROUTE_SCENE, {}))

    def test_required_and_nonfinite_rejected(self):
        client, _ = b.load_schemas()
        encoder = b.RequestCodec(client)
        for value in ({}, {"uid": float("nan")}, {"uid": True}):
            with self.assertRaises(b.BackendError):
                encoder.encode_body(b.ROUTE_GATE, value)

    def test_all_frame_split_points(self):
        data = b.package(1, b"{}") + b.package(2) + b.package(3)
        for index in range(len(data) + 1):
            parser = PackageStream()
            frames = parser.feed(data[:index]) + parser.feed(data[index:])
            parser.finish()
            self.assertEqual([(f.type, f.body) for f in frames], [(1, b"{}"), (2, b""), (3, b"")])

    def test_real_transport_dictionary_and_ack_order(self):
        client_socket, server_socket = socket.socketpair()
        client_socket.settimeout(1)
        server_socket.settimeout(3)
        client, server = b.load_schemas()
        problems = []

        def serve():
            try:
                parser, ready = PackageStream(), []

                def receive():
                    while not ready:
                        ready.extend(parser.feed(server_socket.recv(4096)))
                    return ready.pop(0)

                hello = receive()
                self.assertEqual(hello.type, 1)
                self.assertEqual(json.loads(hello.body)["sys"]["protoVersion"], 0)
                handshake = b.package(1, b.compact({"code": 200, "sys": {"dict": {b.ROUTE_GATE: 9}, "heartbeat": 0,
                    "protos": {"client": {b.ROUTE_GATE: client[b.ROUTE_GATE]}, "server": {b.ROUTE_GATE: server[b.ROUTE_GATE]}}}}))
                # Deliberately fragment the package header and JSON body.
                for offset in range(0, len(handshake), 3):
                    server_socket.sendall(handshake[offset:offset + 3])
                self.assertEqual(receive().type, 2)
                request = receive()
                self.assertEqual(request.type, 4)
                message = decode_message(request.body, {9: b.ROUTE_GATE})
                self.assertTrue(message.compress_route)
                self.assertEqual(json.loads(message.body), {"uid": 123})
                body = b.RequestCodec(server).encode_body(b.ROUTE_GATE, {"code": 200, "port": 3010, "host": "synthetic.invalid"})
                server_socket.sendall(b.package(4, b"\x04" + b.varint(message.id) + body))
                # Remain alive until the client explicitly disconnects.
                server_socket.recv(1)
            except Exception as error:
                problems.append(error)
            finally:
                server_socket.close()

        thread = threading.Thread(target=serve)
        thread.start()
        connection = b.PomeloConnection("synthetic.invalid", 1, client, server,
            socket_factory=lambda *args, **kwargs: client_socket)
        try:
            reply = connection.request(b.ROUTE_GATE, {"uid": 123})
            self.assertEqual(reply, {"code": 200, "port": 3010, "host": "synthetic.invalid"})
            self.assertEqual(connection.next_id, 1)
        finally:
            connection.close()
            thread.join(5)
        self.assertFalse(thread.is_alive())
        self.assertEqual(problems, [])

    def test_live_json_reply_with_advertised_protobuf_schema(self):
        _, schemas = b.load_schemas()
        decoder = PomeloProtobuf(schemas)
        for route in (b.ROUTE_GATE, b.ROUTE_AUTH, b.ROUTE_SCENE):
            with self.subTest(route=route):
                self.assertEqual(decoder.decode_body(route, b' {"code":200} '), {"code": 200})
        self.assertEqual(decoder.decode_body(b.ROUTE_GATE, b'{"code":500}'), {"code": 500})

    def test_json_envelopes_reject_duplicates_invalid_and_unbounded_data(self):
        _, schemas = b.load_schemas()
        decoder = PomeloProtobuf(schemas, max_depth=3, max_items=10)
        for data in (b'{"code":200,"code":500}', b'{"code":NaN}', b'{"x":Infinity}', b'{"x":1e999}',
                     b'{broken}', b'{"a":{"b":{"c":{"d":0}}}}', b'{"x":[0,1,2,3,4,5,6,7,8,9]}',
                     b'{"x":"\xff"}'):
            with self.subTest(data=data), self.assertRaises(ValueError):
                decoder.decode_body(b.ROUTE_GATE, data)
        with self.assertRaises(ValueError):
            decoder.decode_body('route.without.proto', b'[200]')


class PinTests(unittest.TestCase):
    def test_endpoint_rejects_local_and_unrelated_hosts(self):
        for host, port, gate in (("127.0.0.1", 3010, False), ("localhost", 3010, False),
                                 ("example.com", 3010, False), ("g1-zm4.4399zmxy.com.evil.invalid", 3010, False),
                                 (b.GATE_HOSTS[0], 443, True)):
            with self.subTest(host=host), self.assertRaises(b.BackendError):
                b.checked_endpoint(host, port, gate)

    def test_private_dns_result_rejected(self):
        with patch.object(socket, "getaddrinfo", return_value=[(socket.AF_INET, socket.SOCK_STREAM, 6, "", ("192.168.1.2", 3010))]):
            with self.assertRaisesRegex(b.BackendError, "EndpointRejected"):
                b.checked_endpoint(b.GATE_HOSTS[0], 3010, True)

    def test_proxy_synthetic_dns_only_for_approved_game_names(self):
        fake = (socket.AF_INET, socket.SOCK_STREAM, 6, "", ("198.18.0.151", 3010))
        with patch.object(socket, "getaddrinfo", return_value=[fake]):
            self.assertEqual(b.checked_endpoint(b.GATE_HOSTS[0], 3010, True), [fake])
            self.assertEqual(b.checked_endpoint("connector.4399zmxy.com", 3010), [fake])
            for host, port, gate in [("198.18.0.151",3010,False),("example.org",3010,False),
                                     (b.GATE_HOSTS[0],443,True),("evil.4399zmxy.com",3010,True)]:
                with self.subTest(host=host), self.assertRaisesRegex(b.BackendError,"EndpointRejected"):
                    b.checked_endpoint(host, port, gate)

    def test_proxy_synthetic_dns_rejects_mixed_or_private_results(self):
        def address(ip):
            return (socket.AF_INET, socket.SOCK_STREAM, 6, "", (ip,3010))
        for ip in ["127.0.0.1", "10.1.2.3", "169.254.1.1", "198.19.0.1", "224.0.0.1"]:
            for results in [[address(ip)],[address("198.18.0.151"),address(ip)]]:
                with self.subTest(ip=ip), patch.object(socket,"getaddrinfo",return_value=results):
                    with self.assertRaisesRegex(b.BackendError,"EndpointRejected"):
                        b.checked_endpoint(b.GATE_HOSTS[0],3010,True)

    def test_pin_failure_closes_before_application_data(self):
        class Fake:
            sent = False
            closed = False
            def settimeout(self, value): pass
            def connect(self, value): pass
            def getpeercert(self, binary_form): return b"different certificate"
            def close(self): self.closed = True
            def sendall(self, value): self.sent = True

        class Context:
            def set_ciphers(self, value): pass
            def wrap_socket(self, raw, server_hostname): return raw

        for addr in ("8.8.8.8", "198.18.0.151"):
            fake = Fake()
            with self.subTest(addr=addr), \
                 patch.object(socket, "getaddrinfo", return_value=[(socket.AF_INET, socket.SOCK_STREAM, 6, "", (addr, 3010))]), \
                 patch.object(socket, "socket", return_value=fake), patch.object(b.ssl, "SSLContext", return_value=Context()):
                with self.assertRaisesRegex(b.BackendError, "CertificatePinMismatch"):
                    b.open_pinned_socket(b.GATE_HOSTS[0], 3010, True)
                self.assertTrue(fake.closed)
                self.assertFalse(fake.sent)


def records():
    return {"code": 200, "user": {"records": [
        {"active": 0},
        {"active": 1, "data": {"_id": "object-for-slot-2", "p1": {"kindName": "测试角色", "level": 12}}},
        {"active": 3, "data": {"_id": "blocked", "p1": {"kindName": "暂停角色", "level": 20}}},
        {"active": 1, "data": {"_id": "object-for-slot-4", "p1": {"kindName": "测试角色2", "level": 30}}}
    ]}}


class FakeConnection:
    created = []
    scene_id = "object-for-slot-2"
    reject = None
    def __init__(self, *args, **kwargs):
        self.connected = True
        self.calls = []
        self.created.append(self)
    def request(self, route, body=None, timeout=20):
        self.calls.append((route, copy.deepcopy(body)))
        if route == self.reject:
            return {"code": 500, "error": "SERVER PRIVATE DATA"}
        if route == b.ROUTE_GATE:
            return {"code": 200, "host": "connector.4399zmxy.com", "port": 3010}
        if route == b.ROUTE_AUTH:
            return records()
        if route == b.ROUTE_ENTRY:
            return {"code": 200}
        if route == b.ROUTE_LEAVE:
            return {"code": 200}
        if route == b.ROUTE_SCENE:
            return {"code": 200, "curRecord": {"_id": self.scene_id}}
        raise AssertionError("Unexpected route")
    def close(self, error="Disconnected"):
        self.connected = False


def fixture_entry_version():
    return 731


class SessionTests(unittest.TestCase):
    def test_slot_time_uses_only_valid_per_record_milliseconds(self):
        times=[1700000000000, None, "1700000000000", True, 0, 1700000000, 99999999999999]
        user={"lastLoginTime":1700000000111,"records":[{"active":1,"data":{"logoutTime":value}} for value in times]}
        rows,_=b.record_summaries({"code":200,"user":user})
        self.assertEqual([row["lastLogoutMs"] for row in rows],[times[0]]+[None]*6)

    def setUp(self):
        FakeConnection.created = []
        FakeConnection.scene_id = "object-for-slot-2"
        FakeConnection.reject = None
        self.session = b.OfficialGameSession(FakeConnection, version_resolver=fixture_entry_version)
        self.request = {"uid": "123", "userName": "synthetic", "displayName": "测试账号", "token": "SYNTHETIC-SECRET", "userAgent": "test-agent"}
    def tearDown(self):
        self.session.disconnect()
    def test_explicit_empty_slots_never_become_selectable(self):
        result=self.session.connect(self.request)
        self.assertEqual(result["emptySlots"],[1])
        with self.assertRaises(b.BackendError):
            self.session.select(0)
        self.assertEqual(self.session.snapshot()["emptySlots"],[1])
        self.assertEqual(self.session.disconnect()["emptySlots"],[])

    def test_original_rid_preserved_and_suspension_respected(self):
        result = self.session.connect(self.request)
        self.assertEqual([s["rid"] for s in result["saves"]], [1, 2, 3])
        self.assertEqual([s["slot"] for s in result["saves"]], [2, 3, 4])
        self.assertFalse(result["saves"][1]["canEnter"])
        with self.assertRaisesRegex(b.BackendError, "SaveUnavailable"):
            self.session.select(2)
        self.assertIsNone(self.session.selected)
    def test_selection_requires_scene_and_uses_original_slot(self):
        self.session.connect(self.request)
        result = self.session.select(1)
        self.assertEqual(result["selectedRid"], 1)
        calls = FakeConnection.created[-1].calls
        self.assertEqual(calls[-2], (b.ROUTE_ENTRY, {"rid": 1, "ver": fixture_entry_version(), "userAgent": "test-agent"}))
        self.assertEqual(calls[-1], (b.ROUTE_SCENE, {}))
        self.assertEqual(result["protocolVersion"], fixture_entry_version())

    def test_official_resource_failure_leaves_login_usable_and_sends_no_entry(self):
        self.session.connect(self.request)
        connector = self.session.connection
        before = list(connector.calls)
        with patch.object(self.session, "version_resolver", side_effect=TimeoutError):
            with self.assertRaisesRegex(b.BackendError, "^EntryVersionUnavailable$"):
                self.session.select(1)
        self.assertTrue(self.session.snapshot()["connected"])
        self.assertIsNone(self.session.snapshot()["protocolVersion"])
        self.assertEqual(connector.calls, before)
        self.assertEqual(self.session.select(1)["selectedRid"], 1)

    def test_expired_version_is_read_again_before_leaving_current_save(self):
        self.session.connect(self.request)
        self.session.select(1)
        connector = self.session.connection
        before = list(connector.calls)
        self.session.entry_version_expires = 0
        with patch.object(self.session, "version_resolver", side_effect=OSError):
            with self.assertRaisesRegex(b.BackendError, "^EntryVersionUnavailable$"):
                self.session.read_resources(True)
        self.assertEqual(self.session.selected, 1)
        self.assertEqual(connector.calls, before)
        with patch.object(self.session, "version_resolver", return_value=732):
            result = self.session.read_resources(True)
        self.assertEqual(result["protocolVersion"], 732)
        self.assertEqual(connector.calls[-2][1]["ver"], 732)
        self.assertIs(self.session.connection, connector)

    def test_recovery_refreshes_stale_version_once_after_explicit_rejection(self):
        self.session.connect(self.request)
        self.session.select(1)
        connector = self.session.connection
        request = connector.request
        sent = []

        def receive(route, body):
            sent.append((route, body))
            if route == b.ROUTE_ENTRY and body["ver"] == fixture_entry_version():
                return {"code": 500, "msg": "客户端版本过低"}
            return request(route, body)

        with patch.object(connector, "request", side_effect=receive), \
                patch.object(self.session, "version_resolver", return_value=732) as resolve:
            self.assertEqual(self.session.read_resources(True)["selectedRid"], 1)
            resolve.assert_called_once_with()
        self.assertEqual([route for route, _ in sent], [b.ROUTE_LEAVE, b.ROUTE_ENTRY, b.ROUTE_ENTRY, b.ROUTE_SCENE])
        self.assertEqual([body["ver"] for route, body in sent if route == b.ROUTE_ENTRY], [731, 732])
        self.assertIs(self.session.connection, connector)

    def test_recovery_does_not_resend_same_rejected_version(self):
        self.session.connect(self.request)
        self.session.select(1)
        connector = self.session.connection
        request = connector.request

        def receive(route, body):
            if route == b.ROUTE_ENTRY:
                return {"code": 500, "msg": "客户端版本过低"}
            return request(route, body)

        with patch.object(connector, "request", side_effect=receive) as send, \
                patch.object(self.session, "version_resolver", wraps=fixture_entry_version) as resolve:
            with self.assertRaisesRegex(b.BackendError, "^EntryClientVersionRejected$"):
                self.session.read_resources(True)
            resolve.assert_called_once_with()
        self.assertEqual([call.args[0] for call in send.call_args_list], [b.ROUTE_LEAVE, b.ROUTE_ENTRY])
        self.assertTrue(self.session.snapshot()["connected"])
        self.assertIsNone(self.session.selected)
    def test_mismatched_scene_disconnects(self):
        self.session.connect(self.request)
        FakeConnection.scene_id = "wrong-object-id"
        with self.assertRaisesRegex(b.BackendError, "SceneIdentityUnverified"):
            self.session.select(1)
        self.assertFalse(self.session.snapshot()["connected"])
        self.assertIsNone(self.session._token)
    def test_entry_failure_never_enters_scene(self):
        self.session.connect(self.request)
        FakeConnection.reject = b.ROUTE_ENTRY
        with patch.object(b, "trace") as trace:
            with self.assertRaisesRegex(b.BackendError, "EntryRejected"):
                self.session.select(1)
            trace.assert_any_call("SaveEntryRejected", stage="save-entry", code=500, reason="UnclassifiedMessage")
            self.assertNotIn("SERVER PRIVATE DATA", repr(trace.call_args_list))
        self.assertNotIn(b.ROUTE_SCENE, [route for route, body in FakeConnection.created[-1].calls])
        self.assertFalse(self.session.snapshot()["connected"])
    def test_entry_failure_diagnostic_uses_only_fixed_reasons(self):
        for reply, reason in [({"code": 500, "msg": "客户端版本过低 private-value"}, "ClientVersion"),
                              ({"code": 500, "message": "Already logged in private-value"}, "ConcurrentSession"),
                              ({"code": 500}, "NoMessage")]:
            with self.subTest(reason=reason), patch.object(b, "trace") as trace:
                self.assertEqual(b.trace_save_entry_rejection(reply), reason)
                trace.assert_called_once_with("SaveEntryRejected", stage="save-entry", code=500, reason=reason)
    def test_entry_client_version_rejection_is_distinct_and_leaves_selection_unconfirmed(self):
        self.session.connect(self.request)
        connector = self.session.connection
        with patch.object(connector, "request", return_value={"code": 500, "error": "版本过低"}) as request:
            with self.assertRaisesRegex(b.BackendError, "^EntryClientVersionRejected$"):
                self.session.select(1)
            self.assertEqual(request.call_count, 1)
            self.assertEqual(request.call_args.args[0], b.ROUTE_ENTRY)
        self.assertIsNone(self.session.selected)
    def test_authorization_rejection_not_relabelled_success(self):
        FakeConnection.reject = b.ROUTE_AUTH
        with self.assertRaisesRegex(b.BackendError, "GameAuthorizationRejected"):
            self.session.connect(self.request)
        self.assertFalse(self.session.snapshot()["connected"])
        self.assertIsNone(self.session._token)
    def test_refresh_requires_new_scene(self):
        self.session.connect(self.request)
        self.session.select(1)
        result = self.session.refresh()
        self.assertIsNone(result["selectedRid"])
        self.assertTrue(result["connected"])
    def test_second_role_starts_fresh_connector(self):
        self.session.connect(self.request)
        self.session.select(1)
        first = self.session.connection
        FakeConnection.scene_id = "object-for-slot-4"
        self.assertEqual(self.session.select(3)["selectedRid"], 3)
        self.assertFalse(first.connected)
        self.assertIsNot(self.session.connection, first)
    def test_summary_does_not_contain_token_or_database_id(self):
        result = self.session.connect(self.request)
        text = json.dumps(result)
        self.assertNotIn("SYNTHETIC-SECRET", text)
        self.assertNotIn("object-for-slot", text)
        self.session.disconnect()
        self.assertIsNone(self.session._token)
        self.assertIsNone(self.session._agent)
    def test_snapshot_observes_lost_socket(self):
        self.session.connect(self.request)
        self.session.connection.close()
        result = self.session.snapshot()
        self.assertFalse(result["connected"])
        self.assertEqual(result["saves"], [])
        self.assertIsNone(result["account"])
    def test_no_arbitrary_game_commands(self):
        with self.assertRaisesRegex(b.BackendError, "InvalidRequest"):
            self.session.command({"command": "execute", "route": "anything"})
    def test_empty_display_and_large_exact_uid_are_valid(self):
        self.request.update({"uid": "9007199254740991", "displayName": ""})
        result = self.session.connect(self.request)
        self.assertEqual(result["account"], {"uid": "9007199254740991", "displayName": ""})
        gate_request = FakeConnection.created[0].calls[0]
        self.assertEqual(gate_request, (b.ROUTE_GATE, {"uid": 9007199254740991}))
    def test_uid_larger_than_javascript_exact_range_rejected(self):
        self.request["uid"] = "9007199254740992"
        with self.assertRaisesRegex(b.BackendError, "InvalidRequest"):
            self.session.connect(self.request)
        self.assertEqual(FakeConnection.created, [])


if __name__ == "__main__":
    unittest.main()
