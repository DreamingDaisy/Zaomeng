"""Offline, bounded Pomelo package/message/Pomelo-protobuf decoder.

No sockets, HTTP, credentials, process access, or side effects. Based on original
NetEase/pomelo-protocol and pomelonode/pomelo-protobuf sources saved alongside.
Accept only bytes already obtained through an authorized normal client session.
This module does not implement or bypass a server's authorization.
"""
from __future__ import annotations

import json
import math
import struct
from dataclasses import dataclass
from typing import Any, Mapping


class DecodeError(ValueError):
    pass


@dataclass(frozen=True)
class Package:
    type: int
    body: bytes


@dataclass(frozen=True)
class Message:
    type: int
    id: int
    route: str | int | None
    body: bytes
    compress_route: bool
    compress_gzip: bool


class PackageStream:
    """Preserves incomplete TCP frames; handles multiple packages per chunk."""
    def __init__(self, max_body: int = 16_000_000):
        if not 0 < max_body <= 0xffffff:
            raise ValueError("invalid package body limit")
        self.max_body = max_body
        self._pending = bytearray()

    def feed(self, chunk: bytes) -> list[Package]:
        self._pending.extend(chunk)
        result = []
        offset = 0
        while len(self._pending) - offset >= 4:
            kind = self._pending[offset]
            if kind not in (1, 2, 3, 4, 5):
                raise DecodeError("unknown package type")
            size = int.from_bytes(self._pending[offset + 1:offset + 4], "big")
            if size > self.max_body:
                raise DecodeError("package exceeds body limit")
            end = offset + 4 + size
            if end > len(self._pending):
                break
            result.append(Package(kind, bytes(self._pending[offset + 4:end])))
            offset = end
        if offset:
            del self._pending[:offset]
        if len(self._pending) > self.max_body + 4:
            raise DecodeError("pending package exceeds limit")
        return result

    def finish(self) -> None:
        if self._pending:
            raise DecodeError("incomplete final package")


class _Reader:
    def __init__(self, data: bytes):
        self.data = data
        self.offset = 0

    def take(self, size: int) -> bytes:
        if size < 0 or self.offset + size > len(self.data):
            raise DecodeError("truncated field")
        start = self.offset
        self.offset += size
        return self.data[start:self.offset]

    def varint(self, max_bytes: int = 5) -> int:
        result = 0
        for index in range(max_bytes):
            b = self.take(1)[0]
            result |= (b & 0x7f) << (index * 7)
            if not b & 0x80:
                return result
        raise DecodeError("unterminated or oversized varint")


def decode_message(data: bytes, route_names: Mapping[int, str] | None = None,
                   response_routes: Mapping[int, str] | None = None) -> Message:
    """Decode message framing only; caller explicitly chooses body decoder.

    RESPONSE has no route in its wire header. Resolve it using the original
    request ID -> route table. A PUSH may use handshake sys.dict's reverse map.
    Gzip flag is exposed, never silently expanded without a caller's limit.
    """
    reader = _Reader(data)
    flag = reader.take(1)[0]
    kind = (flag >> 1) & 7
    if kind not in (0, 1, 2, 3) or flag & 0xe0:
        raise DecodeError("unsupported message flag/type")
    compressed = bool(flag & 1)
    ident = reader.varint() if kind in (0, 2) else 0
    if ident > 0xffffffff:
        raise DecodeError("message ID exceeds 32 bits")
    route = None
    if kind in (0, 1, 3):
        if compressed:
            route = int.from_bytes(reader.take(2), "big")
            if route_names is not None:
                if route not in route_names:
                    raise DecodeError("unknown compressed route")
                route = route_names[route]
        else:
            route = reader.take(reader.take(1)[0]).decode("utf-8", "strict")
    elif response_routes is not None:
        if ident not in response_routes:
            raise DecodeError("response ID has no pending request route")
        route = response_routes[ident]
    return Message(kind, ident, route, data[reader.offset:], compressed, bool(flag & 0x10))


_SIMPLE = frozenset(("uInt32", "sInt32", "int32", "float", "double"))
_WIRE = {"uInt32": 0, "sInt32": 0, "int32": 0, "float": 5, "double": 1, "string": 2}


def parse_schema(raw: Mapping[str, Any]) -> dict[str, Any]:
    """Parse raw protoJSON ("optional uInt32 code": 1) like upstream Parser."""
    parsed: dict[str, Any] = {"__messages": {}, "__tags": {}}
    for key, value in raw.items():
        parts = key.split(" ")
        if len(parts) == 2 and parts[0] == "message":
            parsed["__messages"][parts[1]] = parse_schema(value)
        elif len(parts) == 3 and parts[0] in ("optional", "required", "repeated"):
            if not isinstance(value, int) or value < 1 or value in parsed["__tags"]:
                raise DecodeError("invalid or duplicate schema tag")
            parsed[parts[2]] = {"option": parts[0], "type": parts[1], "tag": value}
            parsed["__tags"][value] = parts[2]
    return parsed


class PomeloProtobuf:
    """Pomelo's JSON-described protobuf dialect, including count-prefixed arrays.

    Raw public protoJSON and already parsed handshake schemas are both accepted.
    Unknown tags fail closed: count-prefixed repeated numeric fields cannot be
    safely skipped as if they were standard protobuf length-delimited fields.
    """
    def __init__(self, schemas: Mapping[str, Any], *, max_depth: int = 64,
                 max_items: int = 1_000_000, max_body: int = 16_000_000):
        self.schemas = {
            route: self._normalize(schema) for route, schema in schemas.items()
        }
        self.max_depth = max_depth
        self.max_items = max_items
        self.max_body = max_body

    @staticmethod
    def _normalize(schema: Mapping[str, Any]) -> dict[str, Any]:
        if "__tags" not in schema:
            return parse_schema(schema)
        result = dict(schema)
        result["__tags"] = {int(k): v for k, v in schema["__tags"].items()}
        result["__messages"] = {
            k: PomeloProtobuf._normalize(v) for k, v in schema.get("__messages", {}).items()
        }
        return result

    def decode(self, route: str, data: bytes) -> dict[str, Any]:
        if route not in self.schemas:
            raise DecodeError("route has no protobuf schema")
        if len(data) > self.max_body:
            raise DecodeError("protobuf body exceeds limit")
        self._items = 0
        reader = _Reader(data)
        return self._message(reader, self.schemas[route], len(data), 0)

    def decode_body(self, route: str, data: bytes) -> Any:
        """Accept the live JSON envelope even when legacy protos are advertised.

        Current game gates advertise protoJSON but return JSON RPC bodies.
        A JSON object prefix cannot be a valid supported protobuf field head
        (0x7b is wire type 3). Malformed JSON never falls back to protobuf.
        """
        if len(data) > self.max_body:
            raise DecodeError("body exceeds limit")
        if data.lstrip(b" \t\r\n").startswith(b"{") or route not in self.schemas:
            return self._json_object(data)
        return self.decode(route, data)

    def _json_object(self, data: bytes) -> dict[str, Any]:
        def unique(pairs):
            result = {}
            for key, value in pairs:
                if key in result:
                    raise DecodeError("duplicate JSON field")
                result[key] = value
            return result

        def invalid_number(value):
            raise DecodeError("nonfinite JSON number")

        try:
            result = json.loads(data.decode("utf-8", "strict"), object_pairs_hook=unique,
                                parse_constant=invalid_number)
        except (ValueError, RecursionError) as error:
            raise DecodeError("invalid JSON body") from None
        if not isinstance(result, dict):
            raise DecodeError("JSON response must be an object")
        pending, items = [(result, 0)], 0
        while pending:
            value, depth = pending.pop()
            if depth > self.max_depth:
                raise DecodeError("JSON depth exceeds limit")
            if isinstance(value, float) and not math.isfinite(value):
                raise DecodeError("nonfinite JSON number")
            items += 1
            if items > self.max_items:
                raise DecodeError("JSON item limit exceeded")
            children = value.values() if isinstance(value, dict) else value if isinstance(value, list) else ()
            pending.extend((child, depth + 1) for child in children)
        return result

    def _count(self, amount: int = 1) -> None:
        self._items += amount
        if self._items > self.max_items:
            raise DecodeError("protobuf item limit exceeded")

    def _message(self, reader: _Reader, schema: Mapping[str, Any], end: int,
                 depth: int) -> dict[str, Any]:
        if depth > self.max_depth or end > len(reader.data):
            raise DecodeError("invalid message depth/length")
        result: dict[str, Any] = {}
        while reader.offset < end:
            self._count()
            head = reader.varint()
            tag, wire = head >> 3, head & 7
            name = schema["__tags"].get(tag)
            if name is None:
                raise DecodeError("unknown protobuf field tag")
            spec = schema[name]
            typ = spec["type"]
            if wire != _WIRE.get(typ, 2):
                raise DecodeError("protobuf wire type does not match schema")
            if spec["option"] == "repeated":
                array = result.setdefault(name, [])
                if typ in _SIMPLE:
                    count = reader.varint()
                    if count > self.max_items - self._items:
                        raise DecodeError("repeated count exceeds limit")
                    self._count(count)
                    array.extend(self._prop(reader, typ, schema, depth) for _ in range(count))
                else:
                    array.append(self._prop(reader, typ, schema, depth))
            else:
                result[name] = self._prop(reader, typ, schema, depth)
            if reader.offset > end:
                raise DecodeError("field exceeds enclosing message")
        return result

    def _prop(self, reader: _Reader, typ: str, schema: Mapping[str, Any], depth: int) -> Any:
        if typ in ("uInt32", "sInt32", "int32"):
            n = reader.varint()
            if n > 0xffffffff:
                raise DecodeError("32-bit integer overflow")
            return n if typ == "uInt32" else (-(n + 1) // 2 if n & 1 else n // 2)
        if typ == "float":
            return struct.unpack("<f", reader.take(4))[0]
        if typ == "double":
            return struct.unpack("<d", reader.take(8))[0]
        if typ == "string":
            return reader.take(reader.varint()).decode("utf-8", "strict")
        nested = schema["__messages"].get(typ) or self.schemas.get("message " + typ)
        if nested is None:
            raise DecodeError("unsupported or unresolved protobuf field type")
        length = reader.varint()
        return self._message(reader, nested, reader.offset + length, depth + 1)
