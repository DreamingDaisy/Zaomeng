import lzma
import struct
import unittest
from unittest.mock import patch
import zlib

from test_official_game_backend import FakeConnection
import official_client_version as version
import official_game_backend as backend


def config_with_versions(first, second="V99.9"):
    xml = f"<DATA><RECORD><ver>{first}</ver></RECORD><RECORD><ver>{second}</ver></RECORD></DATA>"
    entries = []
    for name, body in [(b"Unrelated.xml", b"<other/>"), (b"Notice.xml", xml.encode())]:
        encoder = zlib.compressobj(wbits=-zlib.MAX_WBITS)
        plain = struct.pack(">HH", len(name) + 2, len(name)) + name + b"\0\0" + body
        entries.append(encoder.compress(plain) + encoder.flush())
    sizes = b"".join(struct.pack(">I", len(entry)) for entry in entries)
    return b"mo2" + struct.pack(">H", len(entries)) + sizes + b"".join(entries)


def swf(body, signature=b"ZWS"):
    header = signature + b"\x11" + struct.pack("<I", len(body) + 8)
    if signature == b"FWS":
        return header + body
    if signature == b"CWS":
        return header + zlib.compress(body)
    dictionary = 2 * 1024 * 1024
    compressed = lzma.compress(body, format=lzma.FORMAT_RAW, filters=[{
        "id": lzma.FILTER_LZMA1, "dict_size": dictionary, "lc": 3, "lp": 0, "pb": 2,
    }])
    return header + struct.pack("<IBI", len(compressed), 0x5d, dictionary) + compressed


class OfficialClientVersionTests(unittest.TestCase):
    def setUp(self):
        origin = "https://sda.4399.com/example/"
        self.config_url = origin + "assets/data/rotating-config.swf"
        self.responses = {
            version.HOME: f"game_url_arr[4] = '{origin}previous-release-a.htm';".encode(),
            origin + "previous-release-a.htm": b"<param VALUE='previous-release.swf' NAME='movie'>",
            origin + "previous-release.swf": swf(b"assets/data/gameresourcesLatest.xml"),
            origin + "assets/data/gameresourcesLatest.xml":
                b"<root><preload><item><name>config</name><url>assets/data/rotating-config.swf</url></item></preload></root>",
            self.config_url: config_with_versions("V59.0"),
        }

    def fetch(self, url, limit):
        return self.responses[url]

    def test_version_changes_without_a_code_or_filename_change(self):
        FakeConnection.created = []
        FakeConnection.reject = None
        FakeConnection.scene_id = "object-for-slot-2"
        session = backend.OfficialGameSession(FakeConnection)
        self.addCleanup(session.disconnect)
        login = {"uid": "123", "userName": "fixture", "displayName": "", "token": "fixture", "userAgent": "fixture"}
        with patch.object(version, "_fetch", side_effect=self.fetch) as fetch:
            self.assertIsNone(session.connect(login)["protocolVersion"])
            fetch.assert_not_called()
            self.assertEqual(session.select(1)["protocolVersion"], 590)
            self.assertEqual(session.connection.calls[-2][1]["ver"], 590)
            self.responses[self.config_url] = config_with_versions("V100.3")
            session.entry_version_expires = 0
            self.assertEqual(session.read_resources(True)["protocolVersion"], 1003)
            self.assertEqual(session.connection.calls[-2][1]["ver"], 1003)

    def test_config_can_be_raw_or_swf_wrapped(self):
        config = config_with_versions("V59.1")
        for signature in (b"FWS", b"CWS", b"ZWS"):
            with self.subTest(signature=signature), patch.object(version, "_fetch", side_effect=self.fetch):
                self.responses[self.config_url] = swf(config, signature)
                self.assertEqual(version.resolve_entry_version(), 591)

    def test_first_notice_must_have_a_valid_version(self):
        for invalid in ("", "V0.0", "V59.15", "V59.0beta", "VNaN"):
            with self.subTest(invalid=invalid), patch.object(version, "_fetch", side_effect=self.fetch):
                self.responses[self.config_url] = config_with_versions(invalid)
                with self.assertRaises(ValueError):
                    version.resolve_entry_version()
        with self.assertRaises(ValueError):
            version._entry_version(b"<DATA><RECORD/><RECORD><ver>V99.9</ver></RECORD></DATA>")

    def test_truncated_or_trailing_config_is_rejected(self):
        config = config_with_versions("V59.0")
        for malformed in (config[:10], config[:-1], config + b"\x00"):
            with self.subTest(size=len(malformed)), self.assertRaises(ValueError):
                version._notice_xml(malformed)

    def test_loader_rejects_unofficial_and_non_https_urls_before_fetch(self):
        for url in ("https://sda.4399.com.example.org/loader.htm", "http://sda.4399.com/loader.htm"):
            with self.subTest(url=url), patch.object(version, "_fetch", side_effect=self.fetch) as fetch:
                self.responses[version.HOME] = f"game_url_arr[4]='{url}';".encode()
                with self.assertRaises(ValueError):
                    version.resolve_entry_version()
                fetch.assert_called_once_with(version.HOME, 3_000_000)
