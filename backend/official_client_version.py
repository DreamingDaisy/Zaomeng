"""Resolve the save-entry version published by the official game client."""
import lzma
import re
import struct
from html.parser import HTMLParser
from urllib.parse import urljoin, urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
from xml.etree import ElementTree
import zlib


HOME = "https://www.4399.com/flash/zmhj.htm"
MAX_SWF = 16_000_000
MAX_EXPANDED = 32_000_000


def _official_url(url):
    parsed = urlsplit(url)
    if (parsed.scheme != "https" or not (parsed.hostname or "").endswith(".4399.com")
            or parsed.port not in (None, 443) or parsed.username is not None or parsed.password is not None):
        raise ValueError("Unexpected official resource URL")
    return url


class _OfficialRedirects(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return super().redirect_request(req, fp, code, msg, headers, _official_url(newurl))


def _fetch(url, limit):
    request = Request(_official_url(url), headers={
        "User-Agent": "Mozilla/5.0", "Referer": HOME, "Cache-Control": "no-cache",
    })
    with build_opener(_OfficialRedirects()).open(request, timeout=6) as response:
        _official_url(response.geturl())
        body = response.read(limit + 1)
    if len(body) > limit:
        raise ValueError("Official resource is too large")
    return body


class _MovieParameter(HTMLParser):
    def __init__(self):
        super().__init__()
        self.urls = set()

    def handle_starttag(self, tag, attrs):
        if tag == "param":
            attrs = dict(attrs)
            if (attrs.get("name") or "").lower() == "movie" and attrs.get("value"):
                self.urls.add(attrs["value"])


def _only(values):
    if len(values) != 1:
        raise ValueError("Official resource reference is missing or ambiguous")
    return next(iter(values))


def _inflate(data, limit, wbits):
    decoder = zlib.decompressobj(wbits)
    result = decoder.decompress(data, limit + 1)
    if len(result) > limit or not decoder.eof or decoder.unused_data:
        raise ValueError("Invalid compressed resource")
    return result


def _swf_body(data):
    if len(data) < 8:
        raise ValueError("Truncated SWF")
    size = int.from_bytes(data[4:8], "little") - 8
    if not 0 < size <= MAX_EXPANDED:
        raise ValueError("Invalid SWF length")
    signature = data[:3]
    if signature == b"FWS":
        body = data[8:]
    elif signature == b"CWS":
        body = _inflate(data[8:], size, zlib.MAX_WBITS)
    elif signature == b"ZWS":
        if len(data) < 17:
            raise ValueError("Truncated LZMA SWF")
        properties = data[12]
        dictionary = int.from_bytes(data[13:17], "little")
        if properties >= 9 * 5 * 5 or dictionary > 96_000_000:
            raise ValueError("Invalid LZMA SWF properties")
        # Flash ZWS uses raw LZMA1, and valid files can omit an end marker.
        decoder = lzma.LZMADecompressor(format=lzma.FORMAT_RAW, filters=[{
            "id": lzma.FILTER_LZMA1, "dict_size": max(dictionary, 4096),
            "lc": properties % 9, "lp": properties // 9 % 5, "pb": properties // 45,
        }])
        body = decoder.decompress(data[17:], max_length=size + 1)
        if decoder.unused_data:
            raise ValueError("Trailing LZMA SWF data")
    else:
        raise ValueError("Unrecognized SWF format")
    if len(body) != size:
        raise ValueError("SWF length mismatch")
    return body


def _notice_xml(config, activity_windows=None):
    calendar = {}
    data = config if config.startswith(b"mo2") else _swf_body(config)
    if len(data) < 5 or data[:3] != b"mo2":
        raise ValueError("Unrecognized game configuration")
    count = int.from_bytes(data[3:5], "big")
    offset = 5 + count * 4
    if not 1 <= count <= 4096 or offset > len(data):
        raise ValueError("Invalid game configuration table")
    sizes = struct.unpack_from(f">{count}I", data, 5)
    if not all(sizes) or offset + sum(sizes) != len(data):
        raise ValueError("Invalid game configuration entries")

    remaining = 128_000_000
    notice = None
    for size in sizes:
        entry = _inflate(data[offset:offset + size], min(remaining, MAX_EXPANDED), -zlib.MAX_WBITS)
        offset += size
        remaining -= len(entry)
        if len(entry) < 8:
            raise ValueError("Truncated game configuration entry")
        name_block = int.from_bytes(entry[:2], "big")
        name_size = int.from_bytes(entry[2:4], "big")
        if not 0 < name_size == name_block - 2 or name_block + 4 > len(entry):
            raise ValueError("Invalid game configuration entry name")
        name=entry[4:4 + name_size]
        if activity_windows is not None and name in (b"Activity.xml",b"ToolTopIcon.xml"):
            calendar[name]=entry[4+name_block:] if name not in calendar and entry[2+name_block:4+name_block]==b"\0\0" else None
        if name != b"Notice.xml":
            continue
        if notice is not None or entry[2 + name_block:4 + name_block] != b"\0\0":
            raise ValueError("Invalid or duplicate Notice.xml")
        notice = entry[4 + name_block:]
    if not notice:
        raise ValueError("Notice.xml missing from game configuration")
    if activity_windows is not None:
        from activity_calendar import parse
        activity_windows.clear()
        try:
            activity_windows.update(parse(calendar[b"Activity.xml"],calendar[b"ToolTopIcon.xml"]))
        except (KeyError, TypeError, ValueError, ElementTree.ParseError):
            pass  # A missing calendar must not prevent login.
    return notice


def _entry_version(xml):
    # EnterRecordCmd uses the first Notice record's ver, with its V removed
    # and the number multiplied by ten. Parse integral tenths exactly.
    record = ElementTree.fromstring(xml).find("./RECORD")
    value = (record.findtext("ver") or "") if record is not None else ""
    match = re.fullmatch(r"V([0-9]{1,8})(?:\.([0-9])0*)?", value.strip())
    if not match:
        raise ValueError("Invalid save-entry version in Notice.xml")
    version = int(match[1]) * 10 + int(match[2] or "0")
    if version <= 0:
        raise ValueError("Empty save-entry version in Notice.xml")
    return version


def resolve_entry_version(activity_windows=None):
    home = _fetch(HOME, 3_000_000)
    loaders = set(re.findall(rb"""game_url_arr\s*\[\s*4\s*\]\s*=\s*['"]([^'"]+)""", home))
    loader_url = _official_url(urljoin(HOME, _only(loaders).decode("ascii")))
    movie = _MovieParameter()
    movie.feed(_fetch(loader_url, 500_000).decode("utf-8", errors="replace"))
    movie.close()
    client_url = _official_url(urljoin(loader_url, _only(movie.urls)))
    body = _swf_body(_fetch(client_url, MAX_SWF))
    manifests = set(re.findall(rb"assets/data/gameresources[A-Za-z0-9_.-]*\.xml", body))
    manifest_url = _official_url(urljoin(client_url, _only(manifests).decode("ascii")))
    manifest = ElementTree.fromstring(_fetch(manifest_url, 2_000_000))
    configs = {item.findtext("url") for item in manifest.findall("./preload/item")
               if item.findtext("name") == "config"}
    config = _only(configs)
    if not config or not re.fullmatch(r"assets/[A-Za-z0-9_./-]+", config) or ".." in config.split("/"):
        raise ValueError("Invalid game configuration URL")
    config_url = _official_url(urljoin(client_url, config))
    return _entry_version(_notice_xml(_fetch(config_url, MAX_SWF), activity_windows))
