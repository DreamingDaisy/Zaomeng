"""Normal game login transport, controlled by the desktop app over private stdio.

Only the four normal login/list/entry routes are exposed. This worker never reads
browser profiles or credentials. A short-lived game grant arrives through stdin,
is held in process memory, and is erased from references on disconnect. Output
contains UI summaries and fixed diagnostic codes, never protocol response text.
"""
from __future__ import annotations

import hashlib
from uuid import uuid4
import hmac
import ipaddress
import json
import lzma
import math
import queue
import re
import socket
import ssl
import struct
import sys
import threading
import time
from pathlib import Path
from xml.etree.ElementTree import ParseError

from official_client_version import resolve_entry_version
from pomelo_codec import DecodeError, PackageStream, PomeloProtobuf, decode_message
from resource_projection import project_resources
from inventory_actions import InventoryActions, SELL_EQUIPMENT, change_observed, sale_protected, still_available
from shop_exchange import Exchange
from crafting_actions import Craft, Dismantle, MAKE, COMPOSE, DISMANTLE, mark_product
import alchemy
import west_reward
from material_trial import MaterialTrial, CREATE as ROUTE_CREATE, SETTLE as ROUTE_SETTLE, FINISH as ROUTE_FINISH, BOSS as ROUTE_BOSS, SPECIAL_REWARD as ROUTE_SPECIAL_REWARD
from daily_tasks import DailyTasks, FLOWS as DAILY_FLOWS
from material_trial import EXTRA_ROUTES
from daily_runtime import ROUTES as DAILY_ROUTES

PIN = "6830A0B72ABBA68C9802DB0774AD90E93899074A61E85308D82765EA2DAC24F1"
ENTRY_VERSION_TTL = 300
MAX_BODY = 4_000_000
GATE_HOSTS = tuple("g%d-zm4.4399zmxy.com" % i for i in range(1, 7))
GATE_PORTS = (3010, 3011, 3012)
ROUTE_GATE = "gate.gateHandler.queryEntry"
ROUTE_AUTH = "connector.entryHandler.auth"
ROUTE_ENTRY = "connector.entryHandler.entry"
ROUTE_SCENE = "scene.playerHandler.enterScene"
ROUTE_LEAVE = "connector.entryHandler.recordLeave"
CREATE_SLOT = "connector.roleHandler.createRecord"
DELETE_SLOT = "connector.roleHandler.deleteRecord"
SLOT_ROLES = {2001:"孙悟空",2002:"唐三藏",2003:"猪八戒",2004:"沙悟净",2005:"小白龙",20001:"玉兔儿",20002:"哪吒"}
ALLOWED_ROUTES = frozenset((CREATE_SLOT, DELETE_SLOT, ROUTE_GATE, ROUTE_AUTH, ROUTE_ENTRY, ROUTE_SCENE, ROUTE_LEAVE, ROUTE_CREATE, ROUTE_FINISH, ROUTE_SETTLE, ROUTE_BOSS, ROUTE_SPECIAL_REWARD, SELL_EQUIPMENT)) | EXTRA_ROUTES | DAILY_ROUTES | frozenset(s['route'] for f in DAILY_FLOWS.values() for s in f['steps'])


ALLOWED_ROUTES = ALLOWED_ROUTES | frozenset((MAKE, COMPOSE, DISMANTLE, alchemy.START, alchemy.STEP, alchemy.SYNC, west_reward.BUY))

class BackendError(Exception):
    """Errors deliberately contain stable codes, without raw server data."""

class RequestTimeout(BackendError, TimeoutError):
    """One response timed out; this does not by itself close the connector."""


# Installed only by main(), never by codec/unit-test imports. Every caller
# supplies fixed event names and bounded counts; no payload or identity is used.
trace = lambda event, **details: None


def trace_save_entry_rejection(reply):
    if not isinstance(reply, dict):
        trace("SaveEntryRejected", stage="save-entry", reason="InvalidReply")
        return "InvalidReply"

    # Return fixed classifications. Error text may contain account identifiers.
    fields = [value[:512].casefold() for key in ("error", "message", "msg", "reason")
              if isinstance(value := reply.get(key), str) and value.strip()]
    classifications = (
        ("ClientVersion", ("版本过低", "版本过旧", "版本错误", "版本不符", "版本不一", "版本不匹配",
                           "版本有更新", "版本已更新", "客户端版本", "游戏版本", "更新客户端", "请更新游戏",
                           "client version", "version mismatch", "wrong version", "version too old")),
        ("ConcurrentSession", ("重复登录", "异地登录", "已在其他地方", "已经登录", "存档正在使用", "already logged in")),
        ("SessionExpired", ("登录已过期", "授权已过期", "会话已过期", "session expired", "login expired")),
        ("SaveUnavailable", ("存档不存在", "存档已封禁", "存档被封", "存档被冻结", "存档已锁定", "record not found")),
        ("Maintenance", ("维护中", "停机维护", "under maintenance")),
    )
    reason = "UnclassifiedMessage" if fields else "NoMessage"
    for label, markers in classifications:
        if any(marker in field for field in fields for marker in markers):
            reason = label
            break
    trace("SaveEntryRejected", stage="save-entry", code=reply.get("code"), reason=reason)
    return reason


def install_diagnostics():
    events = []
    lock = threading.Lock()
    started = time.monotonic()
    path = Path(__file__).resolve().parent.parent / "UserData" / "Diagnostics" / "protocol-wire.json"
    def record(event, **details):
        item = {"event": event, "elapsedMs": int((time.monotonic()-started)*1000)}
        for name, value in details.items():
            if name in ("route", "reason", "format", "stage", "errorType") and isinstance(value, str):
                item[name] = value[:96]
            elif name in ("bytes", "code", "count", "mapId") and type(value) is int and 0 <= value <= 10000000:
                item[name] = value
            elif name == "clientVersion" and type(value) is int and 0 < value <= 2147483647:
                item[name] = value
        with lock:
            events.append(item)
            del events[:-600]
            try:
                path.parent.mkdir(parents=True, exist_ok=True)
                temporary = path.with_suffix(".tmp")
                temporary.write_text(json.dumps({"revision": "0.21.10-session-flow", "events": events}, indent=2), encoding="utf-8")
                temporary.replace(path)
            except OSError:
                pass
    return record


def compact(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")


def varint(value):
    if type(value) is not int or not 0 <= value <= 0xffffffff:
        raise BackendError("ProtocolInvalid")
    result = bytearray()
    while value > 127:
        result.append((value & 127) | 128)
        value >>= 7
    result.append(value)
    return bytes(result)


def package(kind, body=b""):
    if len(body) > MAX_BODY or kind not in (1, 2, 3, 4, 5):
        raise BackendError("ProtocolInvalid")
    return bytes((kind,)) + len(body).to_bytes(3, "big") + body


class RequestCodec(PomeloProtobuf):
    """Encoder for negotiated Pomelo protoJSON, including its repeated dialect."""
    def encode_body(self, route, value):
        if route not in self.schemas:
            return compact(value)
        result = self._encode(self.schemas[route], value, 0)
        if len(result) > MAX_BODY:
            raise BackendError("ProtocolInvalid")
        return result

    def _encode(self, schema, value, depth):
        if depth > 32 or not isinstance(value, dict):
            raise BackendError("ProtocolInvalid")
        result = bytearray()
        for name, spec in schema.items():
            if name.startswith("__"):
                continue
            if name not in value:
                if spec.get("option") == "required":
                    raise BackendError("ProtocolInvalid")
                continue
            typ, tag = spec["type"], spec["tag"]
            wire = {"uInt32": 0, "int32": 0, "sInt32": 0, "float": 5, "double": 1}.get(typ, 2)
            head = varint((tag << 3) | wire)
            values = value[name] if spec["option"] == "repeated" else [value[name]]
            if not isinstance(values, list) or len(values) > 10000:
                raise BackendError("ProtocolInvalid")
            if spec["option"] == "repeated" and typ in ("uInt32", "int32", "sInt32", "float", "double"):
                if values:
                    result.extend(head + varint(len(values)))
                for item in values:
                    result.extend(self._scalar(schema, typ, item, depth))
            else:
                for item in values:
                    result.extend(head + self._scalar(schema, typ, item, depth))
        return bytes(result)

    def _scalar(self, schema, typ, value, depth):
        if typ == "uInt32":
            return varint(value)
        if typ in ("int32", "sInt32"):
            if type(value) is not int or not -2147483648 <= value <= 2147483647:
                raise BackendError("ProtocolInvalid")
            return varint((value << 1) ^ (value >> 31))
        if typ in ("float", "double"):
            if type(value) not in (int, float) or not math.isfinite(value):
                raise BackendError("ProtocolInvalid")
            return struct.pack("<f" if typ == "float" else "<d", value)
        if typ == "string":
            if not isinstance(value, str):
                raise BackendError("ProtocolInvalid")
            data = value.encode("utf-8")
        else:
            nested = schema.get("__messages", {}).get(typ) or self.schemas.get("message " + typ)
            if nested is None:
                raise BackendError("ProtocolInvalid")
            data = self._encode(nested, value, depth + 1)
        return varint(len(data)) + data


def load_schemas():
    root = Path(__file__).resolve().parent
    return (json.loads((root / "clientProtos.json").read_text(encoding="utf-8-sig")),
            json.loads((root / "serverProtos.json").read_text(encoding="utf-8-sig")))


def checked_endpoint(host, port, gate=False):
    if not isinstance(host, str) or len(host) > 253 or type(port) is not int or not 1 <= port <= 65535:
        raise BackendError("EndpointRejected")
    if gate:
        if host not in GATE_HOSTS or port not in GATE_PORTS:
            raise BackendError("EndpointRejected")
    else:
        try:
            if not ipaddress.ip_address(host).is_global:
                raise BackendError("EndpointRejected")
        except ValueError:
            if not re.fullmatch(r"[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?", host) or not host.lower().endswith(".4399zmxy.com"):
                raise BackendError("EndpointRejected")
    try:
        addresses = socket.getaddrinfo(host, port, type=socket.SOCK_STREAM)
    except OSError:
        raise BackendError("GatewayUnreachable") from None
    # Some TUN DNS resolvers (including FlClash) return a synthetic IPv4
    # address for a hostname. Only the pinned game transport uses this path.
    # Numeric referrals must still be globally routable, never synthetic.
    resolved = [ipaddress.ip_address(a[4][0]) for a in addresses]
    fake_pool = ipaddress.ip_network("198.18.0.0/16")
    trusted_name = gate or host.lower().endswith(".4399zmxy.com")
    if (trusted_name and resolved and all(ip in fake_pool for ip in resolved)
            and all(a[0] == socket.AF_INET and a[4][1] == port for a in addresses)):
        return addresses
    if not resolved or any(not ip.is_global or ip.is_multicast for ip in resolved):
        raise BackendError("EndpointRejected")
    return addresses


def open_pinned_socket(host, port, gate=False, timeout=5):
    addresses = checked_endpoint(host, port, gate)
    raw = None
    for family, kind, proto, _, address in addresses:
        try:
            candidate = socket.socket(family, kind, proto)
            candidate.settimeout(timeout)
            candidate.connect(address)
            raw = candidate
            break
        except OSError:
            candidate.close()
    if raw is None:
        raise BackendError("GatewayUnreachable")
    # This context is used ONLY by the approved game socket, never HTTPS or the
    # official web login. The pin is checked before ANY application bytes or UID.
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname = False
    context.verify_mode = ssl.CERT_NONE
    context.set_ciphers("DEFAULT:@SECLEVEL=1")
    try:
        tls = context.wrap_socket(raw, server_hostname=host)
        digest = hashlib.sha256(tls.getpeercert(binary_form=True)).hexdigest().upper()
        if not hmac.compare_digest(digest, PIN):
            tls.close()
            raise BackendError("CertificatePinMismatch")
        tls.settimeout(1)
        return tls
    except BackendError:
        raise
    except (OSError, ssl.SSLError):
        raw.close()
        raise BackendError("TlsUnavailable") from None


class PomeloConnection:
    def __init__(self, host, port, client, server, gate=False, socket_factory=open_pinned_socket):
        self.socket = socket_factory(host, port, gate=gate)
        self.client = RequestCodec(client, max_body=MAX_BODY)
        self.server = PomeloProtobuf(server, max_body=MAX_BODY)
        self.routes = {}
        self.reverse = {}
        self.west_observation = None
        self.pending = {}
        self.retired = {}
        self.pending_lock = threading.Lock()
        self.write_lock = threading.Lock()
        self.closed = threading.Event()
        self.handshake = queue.Queue(maxsize=1)
        self.next_id = 0
        self.heartbeat = 0
        self.heartbeat_due = None
        self.last_receive = time.monotonic()
        self.error = "Disconnected"
        self.thread = threading.Thread(target=self._read, daemon=True)
        self.thread.start()
        try:
            self._send(package(1, compact({"sys": {"version": "0.1.6b", "type": "pomelo-flash-tcp", "pomelo_version": "0.7.x", "protoVersion": 0}, "user": {}})))
            result = self.handshake.get(timeout=12)
            if isinstance(result, BackendError):
                raise result
            if not isinstance(result, dict) or result.get("code") != 200:
                raise BackendError("HandshakeRejected")
            system = result.get("sys")
            if not isinstance(system, dict):
                raise BackendError("ProtocolInvalid")
            routes = system.get("dict") or {}
            if not isinstance(routes, dict) or len(routes) > 10000 or any(not isinstance(k, str) or type(v) is not int or not 0 <= v <= 65535 for k, v in routes.items()) or len(set(routes.values())) != len(routes):
                raise BackendError("ProtocolInvalid")
            self.routes, self.reverse = routes, {v: k for k, v in routes.items()}
            negotiated = system.get("protos")
            if negotiated:
                if not isinstance(negotiated, dict) or not isinstance(negotiated.get("client"), dict) or not isinstance(negotiated.get("server"), dict):
                    raise BackendError("ProtocolInvalid")
                self.client = RequestCodec(negotiated["client"], max_body=MAX_BODY)
                self.server = PomeloProtobuf(negotiated["server"], max_body=MAX_BODY)
            beat = system.get("heartbeat", 0)
            if type(beat) not in (int, float) or not math.isfinite(beat) or not 0 <= beat <= 3600:
                raise BackendError("ProtocolInvalid")
            self.heartbeat = float(beat)
            self._send(package(2))
        except queue.Empty:
            self.close("TimedOut")
            raise BackendError("TimedOut") from None
        except Exception:
            self.close("ProtocolInvalid")
            raise

    @property
    def connected(self):
        return not self.closed.is_set()

    def _send(self, data):
        if self.closed.is_set():
            raise BackendError(self.error)
        try:
            with self.write_lock:
                self.socket.sendall(data)
        except OSError:
            self.close("Disconnected")
            raise BackendError("Disconnected") from None

    def request(self, route, body=None, timeout=20):
        if route not in ALLOWED_ROUTES:
            raise BackendError("RouteRejected")
        body = body or {}
        with self.pending_lock:
            self.next_id += 1
            ident = self.next_id
            target = queue.Queue(maxsize=1)
            self.pending[ident] = (route, target)
        try:
            compressed = route in self.routes
            encoded_route = self.routes[route].to_bytes(2, "big") if compressed else bytes((len(route.encode("utf-8")),)) + route.encode("utf-8")
            # The current live gate advertises a legacy uid/double schema but
            # accepts JSON requests. A protobuf request elicits JSON code 500.
            # Use the verified normal routing format; never retry an account
            # authorization or scene-entry request under a different encoding.
            encoded_body = compact(body) if route == ROUTE_GATE else self.client.encode_body(route, body)
            trace("RequestSent", route=route, format="json" if encoded_body.startswith(b"{") else "protobuf", bytes=len(encoded_body))
            self._send(package(4, bytes((int(compressed),)) + varint(ident) + encoded_route + encoded_body))
            try:
                result = target.get(timeout=timeout)
            except queue.Empty:
                with self.pending_lock:
                    self.pending.pop(ident,None)
                    self.retired[ident]=route
                    if len(self.retired)>1024:self.retired.pop(next(iter(self.retired)))
                trace('RequestTimedOut',route=route)
                raise RequestTimeout("TimedOut") from None
            if isinstance(result, BackendError):
                raise result
            return result
        finally:
            with self.pending_lock:
                self.pending.pop(ident, None)

    def notice(self,route,body):
        # Native generic worker: bossDead500ms, finishDungeon200ms.
        if route not in (ROUTE_BOSS,ROUTE_FINISH):raise BackendError('RouteRejected')
        return self.request(route,body,timeout=0.5 if route==ROUTE_BOSS else 0.2)

    def _read(self):
        stream = PackageStream(MAX_BODY)
        try:
            while not self.closed.is_set():
                now = time.monotonic()
                if self.heartbeat_due is not None and now >= self.heartbeat_due:
                    self.heartbeat_due = None
                    self._send(package(3))
                if self.heartbeat and now - self.last_receive > max(30, self.heartbeat * 3):
                    raise BackendError("HeartbeatTimeout")
                try:
                    data = self.socket.recv(65536)
                except socket.timeout:
                    continue
                if not data:
                    raise BackendError("Disconnected")
                self.last_receive = time.monotonic()
                for frame in stream.feed(data):
                    if frame.type == 1:
                        self.handshake.put_nowait(json.loads(frame.body.decode("utf-8")))
                    elif frame.type == 3:
                        if self.heartbeat:
                            self.heartbeat_due = time.monotonic() + self.heartbeat
                    elif frame.type == 5:
                        raise BackendError("SessionKicked")
                    elif frame.type == 4:
                        message = decode_message(frame.body, self.reverse)
                        if message.compress_gzip:
                            raise BackendError("ProtocolInvalid")
                        if message.type == 2:
                            with self.pending_lock:
                                item = self.pending.get(message.id)
                                retired=self.retired.pop(message.id,None)
                            if item is None:
                                if not 0<message.id<=self.next_id:raise BackendError("ProtocolInvalid")
                                trace('LateResponseIgnored' if retired else 'DuplicateResponseIgnored',route=retired or 'retired-request')
                                continue
                            try:
                                decoded = self.server.decode_body(item[0], message.body)
                            except DecodeError as error:
                                # DecodeError messages in this codec are fixed
                                # descriptions, never a server payload excerpt.
                                trace("BodyDecodeFailed", route=item[0], reason=str(error), bytes=len(message.body))
                                raise
                            trace("ResponseDecoded", route=item[0], format="json" if message.body.lstrip().startswith(b"{") else "protobuf", bytes=len(message.body), code=decoded.get("code", 0) if isinstance(decoded, dict) else 0)
                            try:item[1].put_nowait(decoded)
                            except queue.Full:trace('DuplicateResponseIgnored',route=item[0])
                        elif message.type == 3:
                            observation = self.west_observation
                            if observation and message.route == "onSendRecord":
                                try:
                                    observation.accept(self.server.decode_body(message.route, message.body))
                                except (DecodeError, ValueError, TypeError):
                                    pass
                        else:
                            raise BackendError("ProtocolInvalid")
        except BackendError as error:
            trace("ConnectionClosed", reason=str(error))
            self.close(str(error))
        except (OSError, ValueError, TypeError, KeyError, queue.Full, DecodeError) as error:
            trace("TransportFailed", errorType=type(error).__name__)
            self.close("ProtocolInvalid")

    def close(self, error="Disconnected"):
        if self.closed.is_set():
            return
        self.error = error
        self.closed.set()
        try:
            self.socket.shutdown(socket.SHUT_RDWR)
        except OSError:
            pass
        self.socket.close()
        try:
            self.handshake.put_nowait(BackendError(error))
        except queue.Full:
            pass
        with self.pending_lock:
            targets = [item[1] for item in self.pending.values()]
        for target in targets:
            try:
                target.put_nowait(BackendError(error))
            except queue.Full:
                pass


def plain(value, maximum, required=True):
    if not isinstance(value, str) or len(value) > maximum or any(ord(c) < 32 for c in value) or (required and not value):
        raise BackendError("InvalidRequest")
    return value


def record_summaries(response):
    if not isinstance(response, dict) or response.get("code") != 200:
        raise BackendError("GameAuthorizationRejected")
    user = response.get("user")
    if not isinstance(user, dict) or not isinstance(user.get("records"), list) or len(user["records"]) > 100:
        raise BackendError("RecordsUnavailable")
    public, identities = [], {}
    for rid, record in enumerate(user["records"]):
        if not isinstance(record, dict) or type(record.get("active")) is not int:
            raise BackendError("ProtocolInvalid")
        if record["active"] == 0:
            continue
        data = record.get("data")
        if not isinstance(data, dict):
            raise BackendError("RecordsUnavailable")
        names, levels = [], []
        for key in ("p1", "p2"):
            player = data.get(key)
            if player is None:
                continue
            if not isinstance(player, dict):
                raise BackendError("ProtocolInvalid")
            name = plain(player.get("kindName", ""), 128, False)
            level = player.get("level")
            if name:
                names.append(name + (" Lv." + str(level) if type(level) is int and 0 <= level <= 100000 else ""))
            if type(level) is int and 0 <= level <= 100000:
                levels.append(level)
        object_id = data.get("_id")
        if object_id is not None:
            plain(object_id, 128)
        identities[rid] = object_id
        # Only the record-level timestamp belongs to this slot.
        exited = data.get("logoutTime")
        if type(exited) is not int or not 946684800000 <= exited <= int(time.time()*1000)+5000:
            exited = None
        public.append({"rid": rid, "slot": rid + 1, "characterName": " / ".join(names) or "存档 " + str(rid + 1),
                       "lastLogoutMs": exited, "level": max(levels) if levels else None, "canEnter": record["active"] != 3,
                       "status": "blocked" if record["active"] == 3 else "available"})
    return public, identities


class OfficialGameSession:
    def __init__(self, connection_factory=PomeloConnection, *, version_resolver=resolve_entry_version):
        self.factory = connection_factory
        self.version_resolver = version_resolver
        self.activity_windows = {} if version_resolver is resolve_entry_version else None
        self.entry_version = None
        self.entry_version_expires = 0
        self.client_schemas, self.server_schemas = load_schemas()
        self.connection = None
        self.account = None
        self.saves = []
        self.empty_slots = []
        self.slot_actions = {}
        self.identities = {}
        self.selected = None
        self._token = None
        self._agent = None
        self.stage = "idle"
        self.resources = None
        self.material_trial = MaterialTrial(trace)
        self.daily_tasks = DailyTasks(trace)
        self.daily_scene = {}
        self.alchemy = alchemy.AlchemySession()
        self.inventory_actions = InventoryActions()
        self.inventory_sales_protected = True

    def snapshot(self):
        connected = self.connection is not None and self.connection.connected and self.account is not None
        return {"connected": connected, "account": self.account if connected else None,
                "slotActions": self.slot_actions.copy() if connected and self.selected is None else {},
                "emptySlots": self.empty_slots if connected else [],
                "saves": self.saves if connected else [], "selectedRid": self.selected if connected else None,
                "protocolVersion": self.entry_version,
                "resources": self.resources if connected and self.selected is not None else None}

    def disconnect(self):
        self.alchemy = alchemy.AlchemySession()
        self.daily_tasks = DailyTasks(trace)
        self.daily_scene = {}
        self.inventory_actions = InventoryActions()
        self.inventory_sales_protected = True
        if self.connection is not None:
            self.connection.close()
        self.connection, self.account = None, None
        self.empty_slots = []
        self.slot_actions = {}
        self.saves, self.identities, self.selected = [], {}, None
        self._token, self._agent = None, None
        self.entry_version, self.entry_version_expires = None, 0
        self.resources = None
        self.material_trial = MaterialTrial(trace)
        return self.snapshot()

    def connect(self, request):
        self.disconnect()
        uid = plain(request.get("uid"), 16)
        # The original gate schema uses a double, not a 32-bit integer. Retain
        # exact numeric identity within the official page's JavaScript range.
        if not uid.isascii() or not uid.isdigit() or not 0 < int(uid) <= 9007199254740991:
            raise BackendError("InvalidRequest")
        plain(request.get("userName"), 256)
        display = plain(request.get("displayName"), 256, False)
        token = plain(request.get("token"), 16384)
        if token.lstrip().startswith(("<", "Error:")):
            raise BackendError("InvalidRequest")
        agent = plain(request.get("userAgent"), 1024)
        self._token, self._agent = token, agent
        self.account = {"uid": uid, "displayName": display}
        try:
            self._authenticate()
            return self.snapshot()
        except Exception:
            self.disconnect()
            raise

    def _authenticate(self):
        if self.account is None or self._token is None:
            raise BackendError("NotConnected")
        if self.connection:
            self.connection.close()
        self.empty_slots = []
        self.slot_actions = {}
        self.connection, self.saves, self.identities, self.selected = None, [], {}, None
        self.resources = None
        self.material_trial = MaterialTrial(trace)
        gate = None
        last_error = "GatewayUnreachable"
        # Ports are all public original-client choices. Bounded fallback does
        # not proceed past a certificate mismatch or protocol rejection.
        for index in range(6):
            host, port = GATE_HOSTS[index], GATE_PORTS[index % len(GATE_PORTS)]
            try:
                self.stage = "gate-handshake"
                trace("Stage", stage=self.stage)
                gate = self.factory(host, port, self.client_schemas, self.server_schemas, gate=True)
                break
            except BackendError as error:
                last_error = str(error)
                if last_error not in ("GatewayUnreachable", "TlsUnavailable", "TimedOut", "Disconnected"):
                    raise
        if gate is None:
            raise BackendError(last_error)
        try:
            self.stage = "gate-query"
            trace("Stage", stage=self.stage)
            endpoint = gate.request(ROUTE_GATE, {"uid": int(self.account["uid"])})
            if not isinstance(endpoint, dict) or endpoint.get("code") != 200:
                raise BackendError("GatewayRejected")
            host, port = endpoint.get("host"), endpoint.get("port")
            # Connectors are trusted only as referrals from the pinned gate.
            # The connector performs the same pin check before sending token.
            self.stage = "connector-handshake"
            trace("Stage", stage=self.stage)
            self.connection = self.factory(host, port, self.client_schemas, self.server_schemas)
        finally:
            gate.close()
        self.stage = "game-auth"
        trace("Stage", stage=self.stage)
        response = self.connection.request(ROUTE_AUTH, {"token": self._token, "userAgent": self._agent})
        self.stage = "record-list"
        trace("Stage", stage=self.stage)
        self.saves, self.identities = record_summaries(response)
        self.empty_slots = [i+1 for i,record in enumerate(response["user"]["records"]) if record["active"]==0]
        self.inventory_sales_protected = sale_protected(response["user"])
        self.slot_actions = {str(slot):uuid4().hex for slot in self.empty_slots}
        password = response["user"].get("isPassword")
        if type(password) is int and password in (0,1) and not self.inventory_sales_protected:
            for row in self.saves:
                rid=row["rid"]
                if (row["canEnter"] and self.identities.get(rid) and
                        response["user"]["records"][rid]["active"]==1 and row["level"] is not None):
                    self.slot_actions[str(rid+1)]=uuid4().hex
        trace("RecordsAccepted", count=len(self.saves))

    def change_slot(self, request):
        # Explicit slot and single-use consent tied to this signed-in list. Never retry a write.
        if set(request)!={"id","command","slot","key","roles","confirmation"}:
            raise BackendError("InvalidRequest")
        slot,roles,token=request["slot"],request["roles"],request["key"]
        if (type(slot) is not int or not 1<=slot<=100 or not isinstance(token,str) or
                not isinstance(roles,list) or len(roles)>2 or any(type(k) is not int or k not in SLOT_ROLES for k in roles) or
                request["confirmation"]!=("确认创建" if roles else "确认删除")):
            raise BackendError("InvalidRequest")
        if (self.selected is not None or not self.snapshot()["connected"] or self.material_trial.status in ("entered","uncertain")):
            raise BackendError("OperationInProgress")
        def outcome(status):
            return {"status":status,"session":self.snapshot()}
        if self.slot_actions.get(str(slot))!=token or bool(roles)!=(slot in self.empty_slots):
            return outcome("stale")
        rid=slot-1
        previous=self.identities.get(rid)
        def summary():
            return next((s for s in self.saves if s["rid"]==rid),None)
        original=summary()
        if not roles and (not previous or not original or not original["canEnter"]):
            return outcome("stale")
        self.slot_actions.clear()
        self.refresh()
        if (str(slot) not in self.slot_actions or self.identities.get(rid)!=previous or summary()!=original or
                bool(roles)!=(slot in self.empty_slots) or not roles and self.inventory_sales_protected):
            return outcome("stale")
        body={"rid":rid}
        if roles:
            body.update(isNewPlayer=True,roleId1=roles[0])
            if len(roles)==2:body["roleId2"]=roles[1]
        self.slot_actions.clear()
        try:
            reply=self.connection.request(CREATE_SLOT if roles else DELETE_SLOT,body)
        except (BackendError,OSError,ValueError):
            reply=None
        self.refresh()
        if not isinstance(reply,dict) or type(reply.get("code")) is not int:
            return outcome("uncertain")
        if reply["code"]!=200:
            return outcome("rejected")
        if roles:
            row=summary()
            names=[name.split(" Lv.")[0] for name in row["characterName"].split(" / ")] if row else []
            verified=(row and row["canEnter"] and self.identities.get(rid) and names==[SLOT_ROLES[k] for k in roles])
        else:
            verified=slot in self.empty_slots and previous not in self.identities.values()
        return outcome("completed" if verified else "uncertain")

    def refresh(self):
        try:
            self._authenticate()
            return self.snapshot()
        except Exception:
            self.disconnect()
            raise

    def _resolve_entry_version(self, *, fresh=False):
        if not fresh and self.entry_version is not None and time.monotonic() < self.entry_version_expires:
            return self.entry_version
        self.stage = "entry-version"
        self.entry_version, self.entry_version_expires = None, 0
        try:
            version = self.version_resolver(self.activity_windows) if self.activity_windows is not None else self.version_resolver()
            if type(version) is not int or not 0 < version <= 2147483647:
                raise ValueError("Invalid entry version")
        except (OSError, ValueError, ParseError, lzma.LZMAError, struct.error) as error:
            trace("EntryVersionUnavailable", stage=self.stage, errorType=type(error).__name__)
            raise BackendError("EntryVersionUnavailable") from None
        self.entry_version = version
        self.entry_version_expires = time.monotonic() + ENTRY_VERSION_TTL
        trace("EntryVersionResolved", stage=self.stage, clientVersion=version)
        return version

    def _request_entry(self, connection, rid, version, *, refresh_rejected=False):
        self.stage = "save-entry"
        if isinstance(connection, PomeloConnection):
            connection.west_observation = west_reward.WeeklyObservation(self.identities.get(rid))
        trace("Stage", stage=self.stage, clientVersion=version)
        result = connection.request(ROUTE_ENTRY, {"rid": rid, "ver": version, "userAgent": self._agent})
        if isinstance(result, dict) and result.get("code") == 200:
            return
        reason = trace_save_entry_rejection(result)
        if reason != "ClientVersion" or type(result.get("code")) is not int:
            raise BackendError("EntryRejected")
        self.entry_version, self.entry_version_expires = None, 0
        if refresh_rejected:
            updated = self._resolve_entry_version(fresh=True)
            if updated != version:
                self._request_entry(connection, rid, updated)
                return
        raise BackendError("EntryClientVersionRejected")

    def select(self, rid):
        self.inventory_actions = InventoryActions()
        if not self.snapshot()["connected"]:
            raise BackendError("NotConnected")
        if type(rid) is not int or not any(s["rid"] == rid and s["canEnter"] for s in self.saves):
            raise BackendError("SaveUnavailable")
        if self.selected == rid:
            return self.snapshot()
        version = self._resolve_entry_version(fresh=True)
        if self.selected is not None:
            # A clean, normally authorized connector avoids inheriting the
            # previous role's scene and always reloads the current records.
            self.refresh()
            if not any(s["rid"] == rid and s["canEnter"] for s in self.saves):
                raise BackendError("SaveUnavailable")
        try:
            self._request_entry(self.connection, rid, version)
            self.stage = "scene-entry"
            trace("Stage", stage=self.stage)
            scene = self.connection.request(ROUTE_SCENE, {})
            if not isinstance(scene, dict) or scene.get("code") != 200:
                raise BackendError("SceneRejected")
            current = scene.get("curRecord")
            expected = self.identities.get(rid)
            if not expected or not isinstance(current, dict) or current.get("_id") != expected:
                raise BackendError("SceneIdentityUnverified")
            self.selected = rid
            # Private, memory-only gameplay state for bounded daily workflows.
            # It is never placed in a snapshot, diagnostic, export or journal.
            self.daily_scene = {'curRecord':current,'user':scene.get('user',{})}
            self.resources = project_resources(scene, rid, int(time.time()*1000))
            self.daily_tasks.uncertain=False
            self.material_trial=MaterialTrial(trace)
            return self.snapshot()
        except Exception:
            # Once entry has been requested, an uncertain scene must not be
            # reused as a verified role, even if the next operation is a retry.
            self.disconnect()
            raise

    def leave_save(self, rid):
        if (type(rid) is not int or self.selected != rid or not self.snapshot()["connected"]
                or not self.identities.get(rid) or self.daily_scene.get("curRecord", {}).get("_id") != self.identities[rid]):
            raise BackendError("SaveUnavailable")
        if self.material_trial.status in ("entered","uncertain") or self.daily_tasks.uncertain:
            raise BackendError("OperationInProgress")
        try:
            reply = self.connection.request(ROUTE_LEAVE, {})
            if not isinstance(reply,dict) or reply.get("code") != 200:
                raise BackendError("LeaveUnconfirmed")
        except (BackendError, OSError, ValueError):
            self.disconnect()
            raise
        self.selected = self.resources = None
        self.daily_scene = {}
        self.inventory_actions = InventoryActions()
        self.alchemy = alchemy.AlchemySession()
        self.daily_tasks = DailyTasks(trace)
        self.material_trial = MaterialTrial(trace)
        if isinstance(self.connection, PomeloConnection):
            self.connection.west_observation = None
        return self.snapshot()

    def reenter_daily_phase(self):
        """Explicit record recovery on the existing connector.

        Native callers use this only on an offline branch. Healthy linked
        dungeon phases must not leave/re-enter the record between copies.
        No authentication fallback or uncertain-operation replay is allowed.
        """
        if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
        rid=self.selected;expected=self.identities.get(rid);connection=self.connection
        if not expected or self.daily_scene.get('curRecord',{}).get('_id')!=expected:raise BackendError('SceneIdentityUnverified')
        version = self._resolve_entry_version()
        left = False
        try:
            trace('Stage',stage='daily-record-leave')
            reply=connection.request(ROUTE_LEAVE,{})
            if not isinstance(reply,dict) or reply.get('code')!=200:raise BackendError('EntryRejected')
            left = True
            self.selected=None;self.daily_scene={};self.resources=None
            self._request_entry(connection, rid, version, refresh_rejected=True)
            scene=connection.request(ROUTE_SCENE,{})
            if not isinstance(scene,dict) or scene.get('code')!=200:raise BackendError('SceneRejected')
            current=scene.get('curRecord')
            if not isinstance(current,dict) or current.get('_id')!=expected:
                self.disconnect()
                raise BackendError('SceneIdentityUnverified')
            self.selected=rid;self.daily_scene={'curRecord':current,'user':scene.get('user',{})}
            self.resources=project_resources(scene,rid,int(time.time()*1000))
            if self.connection is not connection or self.identities.get(rid)!=expected or self.daily_scene.get('curRecord',{}).get('_id')!=expected:raise BackendError('SceneIdentityUnverified')
            trace('Stage',stage='daily-record-reentered')
            return self.resources
        except Exception:
            # A rejected gameplay/readback request is not a lost login. Keep
            # the authorized connector and save list. If recordLeave already
            # succeeded, only the scene confirmation is invalidated.
            if left:self.selected=None;self.daily_scene={};self.resources=None
            raise

    def read_resources(self, refresh=False):
        if not self.snapshot()["connected"] or self.selected is None:
            raise BackendError("SaveUnavailable")
        if refresh:
            if self.material_trial.status == 'entered':raise BackendError('OperationInProgress')
            # Native recovery0x431dc8 uses recordLeave/entry/enterScene on
            # the existing connector. Resource reads must not tear down a
            # healthy login and repeat gate/connector authentication.
            trace("Stage", stage="resource-same-connector")
            self.reenter_daily_phase()
            self.daily_tasks.uncertain = False
            if self.material_trial.status == 'uncertain':self.material_trial=MaterialTrial(trace)
            trace("Stage", stage="resource-readback")
        return self.snapshot()

    def capture_west_counter(self):
        observation = getattr(self.connection, "west_observation", None)
        if observation is not None:
            self.daily_scene["curRecord"] = observation.merge(self.daily_scene["curRecord"], 0.6)

    def inventory_view(self):
        return self.inventory_actions.snapshot(self.selected, self.daily_scene["curRecord"],
                                               self.inventory_user())

    def inventory_user(self):
        return {"isPassword": 2} if self.inventory_sales_protected else self.daily_scene["user"]

    def execute_inventory_action(self, key, *, west=False):
        def result(status, inventory=None):
            return {"session": self.snapshot(), "status": status, "inventory": inventory}

        if self.material_trial.status == "uncertain":
            raise BackendError("OperationInProgress")
        if not self.snapshot()["connected"] or self.selected is None:
            raise BackendError("SaveUnavailable")
        record = self.daily_scene["curRecord"]
        target = self.inventory_actions.take(key, self.selected, record)
        if target is None or isinstance(target, west_reward.Purchase) != west:
            return result("stale")
        try:
            self.reenter_daily_phase()
        except (BackendError, OSError, ValueError):
            return result("not-sent")
        if west:
            self.capture_west_counter()
        if not still_available(target, self.daily_scene["curRecord"], self.inventory_user()):
            return result("stale", self.inventory_view())

        route, body = target.request()
        points_before = self.daily_scene["user"].get("gem") if isinstance(target, (Exchange, Craft, Dismantle)) else None
        try:
            reply = self.connection.request(route, body)
        except (BackendError, OSError, ValueError):
            return result("uncertain")
        if not isinstance(reply, dict) or type(reply.get("code")) is not int:
            return result("uncertain")
        if reply["code"] != 200:
            return result("rejected")

        try:
            self.reenter_daily_phase()
            if isinstance(target, west_reward.Purchase):
                self.capture_west_counter()
                confirmed = target.confirmed(reply, self.daily_scene["curRecord"], self.daily_scene["user"])
                return result("completed" if confirmed else "accepted", self.inventory_view())
            if isinstance(target, Craft):
                view = self.inventory_view()
                ok = (self.daily_scene["user"].get("gem") == points_before and
                      mark_product(target, self.daily_scene["curRecord"], view, self.inventory_actions.targets))
                return result("completed" if ok else "accepted", view)
            confirmed = change_observed(target, self.daily_scene["curRecord"])
            if isinstance(target, Dismantle):
                confirmed = confirmed and self.daily_scene["user"].get("gem") == points_before
            if isinstance(target, Exchange):
                confirmed = (confirmed and reply.get("goodsId", target.goods) == target.goods
                             and reply.get("goodsNum", 1) == 1
                             and self.daily_scene["user"].get("gem") == points_before)
            return result("completed" if confirmed else "accepted", self.inventory_view())
        except (BackendError, OSError, ValueError):
            return result("accepted")

    def command(self, request):
        name = request.get("command")
        if self.daily_tasks.uncertain and name not in ('state','list','resources','daily-step','disconnect') and not(name=='select' and self.selected is None):
            raise BackendError('OperationInProgress')
        if self.material_trial.status == 'entered' and name not in ('state','list','resources','material-settle','disconnect','material-begin') and not(name=='select' and self.selected is None):
            raise BackendError('OperationInProgress')
        if name == "connect":
            return self.connect(request)
        if name in ("list", "state"):
            return self.snapshot()
        if name == "refresh":
            return self.refresh()
        if name == "change-slot":
            return self.change_slot(request)
        if name == "select":
            return self.select(request.get("rid"))
        if name == "leave-save":
            if set(request) != {"id", "command", "rid"}:
                raise BackendError("InvalidRequest")
            return self.leave_save(request["rid"])
        if name == "resources":
            if type(request.get("refresh",False)) is not bool: raise BackendError("InvalidRequest")
            return self.read_resources(request.get("refresh",False))
        if name == "alchemy":
            kind = request.get("operation")
            if kind not in ("practice", "free", "resume", "move", "finish") or set(request) - {"id", "command", "operation", "position"}:
                raise BackendError("InvalidRequest")
            if not self.snapshot()["connected"] or self.selected is None or self.material_trial.status == "uncertain":
                raise BackendError("SaveUnavailable")
            if kind in ("practice","free","resume"):
                self.reenter_daily_phase()
                self.alchemy = alchemy.AlchemySession()
                self.inventory_actions = InventoryActions()
            record = self.daily_scene.get("curRecord", {})
            if record.get("_id") != self.identities.get(self.selected):
                raise BackendError("SceneIdentityUnverified")
            return self.alchemy.play(record, kind, request.get("position"), self.connection.request)
        if name == "inventory":
            if set(request) - {"id", "command"}:
                raise BackendError("InvalidRequest")
            self.stage = "inventory"
            self.reenter_daily_phase()
            self.capture_west_counter()
            return {"session": self.snapshot(),
                    "inventory": self.inventory_view()}
        if name == "west-reward":
            key = request.get("actionKey")
            if (set(request) != {"id","command","actionKey","confirmedPoints"} or
                    type(request["confirmedPoints"]) is not int or request["confirmedPoints"] != 400 or
                    not isinstance(key,str) or not re.fullmatch(r"[0-9a-f]{32}", key)):
                raise BackendError("InvalidRequest")
            self.stage = name
            return self.execute_inventory_action(key, west=True)
        if name == "inventory-action":
            key = request.get("actionKey")
            if set(request) - {"id", "command", "actionKey"} or not isinstance(key, str) or not re.fullmatch(r"[0-9a-f]{32}", key):
                raise BackendError("InvalidRequest")
            self.stage = name
            return self.execute_inventory_action(key)
        if name == 'daily-step':
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.stage = 'daily-step'
            result=self.daily_tasks.execute(request,self.connection.request,self)
            return {'session':self.snapshot(),'daily':result}
        if name == 'daily-prepare':
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.stage='daily-prepare'
            workflow=self.daily_tasks.prepare(request,self)
            return {'session':self.snapshot(),'workflow':workflow}
        if name == 'wanted-overview':
            if set(request)-{'id','command'}:raise BackendError('InvalidRequest')
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.read_resources(True)
            from daily_quests import wanted_overview
            from daily_runtime import Context,Condition,Uncertain
            try:groups=wanted_overview(Context(self))
            except (Condition,Uncertain):raise BackendError('ResourceUnverified')
            return {'session':self.snapshot(),'wanted':groups}
        if name == 'daily-overview':
            if set(request)-{'id','command'}:raise BackendError('InvalidRequest')
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.read_resources(True)
            from daily_quests import overview,daily_quota
            from daily_runtime import Context,Condition
            try:rows=overview(Context(self))
            except Condition:raise BackendError('ResourceUnverified')
            return {'session':self.snapshot(),'quests':rows,'questQuota':daily_quota(Context(self))}
        if name == 'daily-pets':
            if set(request)-{'id','command'}:raise BackendError('InvalidRequest')
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            self.read_resources(True)
            from daily_competition import pets
            from daily_runtime import Context,Condition
            try:rows=pets(Context(self))
            except Condition:raise BackendError('ResourceUnverified')
            return {'session':self.snapshot(),'pets':rows}
        if name in ("material-begin","material-settle"):
            if not self.snapshot()["connected"] or self.selected is None:
                raise BackendError("SaveUnavailable")
            self.stage = name
            trace("Stage",stage=name)
            trial = self.material_trial.begin(request,self.connection.request,self.resources,notice_send=getattr(self.connection,'notice',self.connection.request)) if name=="material-begin" else self.material_trial.settle(request.get("runId"),self.connection.request)
            trace("TrialResult",stage=trial['status'],reason=trial['error'] or 'None')
            # Include the same public session identity for the C# boundary check.
            return {"session":self.snapshot(),"trial":trial}
        if name == 'activity-resolve':
            if not self.snapshot()['connected'] or self.selected is None:raise BackendError('SaveUnavailable')
            mid=self.material_trial.resolve_activity(request,self.connection.request)
            return {'session':self.snapshot(),'mapId':mid}
        if name == "disconnect":
            return self.disconnect()
        raise BackendError("InvalidRequest")


def main():
    global trace
    if hasattr(sys.stdin, "reconfigure"):
        sys.stdin.reconfigure(encoding="utf-8")
        sys.stdout.reconfigure(encoding="utf-8", newline="\n")
    if len(sys.argv) == 2 and sys.argv[1] == "--probe":
        print(json.dumps(public_probe(), separators=(",", ":")))
        return
    trace = install_diagnostics()
    trace("WorkerStarted")
    session = OfficialGameSession()
    try:
        while True:
            line = sys.stdin.readline(65537)
            if not line:
                break
            ident = None
            request = None
            try:
                if len(line) > 65536 or not line.endswith("\n"):
                    break
                request = json.loads(line)
                if not isinstance(request, dict):
                    raise BackendError("InvalidRequest")
                ident = request.get("id")
                if type(ident) is not int or not 0 < ident <= 2147483647:
                    raise BackendError("InvalidRequest")
                result = session.command(request)
                reply = {"id": ident, "ok": True, "result": result, "error": None}
            except BackendError as error:
                trace("CommandFailed", reason=str(error), stage=session.stage)
                reply = {"id": ident, "ok": False, "result": None, "error": str(error)}
            except (ValueError, TypeError, KeyError, OverflowError, OSError) as error:
                trace("CommandFailed", errorType=type(error).__name__, stage=session.stage)
                reply = {"id": ident, "ok": False, "result": None, "error": "ProtocolInvalid"}
            except Exception:
                reply = {"id": ident, "ok": False, "result": None, "error": "InternalError"}
            finally:
                if isinstance(request, dict):
                    request.clear()
            # Avoid retaining the request line containing the grant between commands.
            line = None
            output = compact(reply)
            if len(output) > 1_000_000:
                output = compact({"id": ident, "ok": False, "result": None, "error": "ResponseTooLarge"})
            sys.stdout.write(output.decode("utf-8") + "\n")
            sys.stdout.flush()
    finally:
        session.disconnect()


def public_probe():
    """Credential-free connectivity check. No UID, token, or RPC is sent."""
    connection = None
    try:
        client, server = load_schemas()
        connection = PomeloConnection(GATE_HOSTS[0], GATE_PORTS[0], client, server, gate=True)
        return {"pinMatched": True, "handshakeAccepted": True,
                "routeCount": len(connection.routes), "clientSchemaCount": len(connection.client.schemas),
                "serverSchemaCount": len(connection.server.schemas), "error": None}
    except BackendError as error:
        return {"pinMatched": False, "handshakeAccepted": False, "error": str(error)}
    except Exception:
        return {"pinMatched": False, "handshakeAccepted": False, "error": "ProtocolInvalid"}
    finally:
        if connection is not None:
            connection.close()


if __name__ == "__main__":
    main()


