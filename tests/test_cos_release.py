"""Offline checks for the public Release mirror. Never run a downloaded program."""

import hashlib
from io import BytesIO
import json
from pathlib import Path
import sys
import unittest
from unittest.mock import MagicMock, patch
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import cos_release as mirror  # noqa: E402


# Public v0.1.2 manifest. Tests exercise the same verification as the client
# using only the repository's public key, with no signing operation in CI.
OLD = {
    "version": "0.1.2",
    "size": 4793856,
    "sha256": "28fa953b882931ed6d7ce2e5141ba82042fc4c7c5301e2485c387b842fb32ee4",
    "signature": (
        "wUJOWUu9MP49nvAASVHUy/iBqi/CrdLprE3gZDn22DUan/vXkKJy/yiOKIJBM7WelB7YHNAO1h//bYKL"
        "mQ5Y946zjT+pBxr3sNzzPH1tzsiYx0z3nSdMWnFy8dFOw9VP+Z8qAahUZUTWtdDxv+8riYzXqekzSWKi"
        "Bn2pDjMVYJgVktt4CwJQqfDRoXZrgoE+t/gS6OcMq5h1Qpuji1p7V2K5kohI21Gmn0kW7yggjzIWC/Pg"
        "WT2E2UjSewMkSOLzV90Bcmirpjrfx/yLtSUNiSGgtIxk6JbnYGwhs54SW1wU4bIZwURVC8oOaHFcqYyv"
        "VJIquEnod4pONw/akDU5O5x2gU8sbM5OqzrJIDz/uFOEC5HV8qRh/zgFPRqowRjpakvH2p+nH64BJF0i"
        "eD2l93FCksFXshaWcMLwvpWEtzwBgXeqQCL1JvzO+UaeWmhxF3t1yyRsQ3jjPU8zoaj1yTdskEIJJv/j"
        "B8LzIW2c4YYUy3nHP4ipRjx1STilBtPB"
    ),
}
RAW = json.dumps(OLD, separators=(",", ":")).encode()


class ReleaseTests(unittest.TestCase):
    def test_signed_old_release_is_skipped_before_package_download(self):
        with patch.object(mirror, "_download", return_value=RAW) as fetch:
            self.assertIsNone(mirror.fetch_release(ROOT))
            fetch.assert_called_once_with(
                "https://github.com/zhaojiexi/tide-client/releases/latest/download/tide-update.json",
                8192, 15,
            )
            release = mirror.fetch_release(ROOT, "0.1.2")
            self.assertEqual((release.version, release.manifest), ("0.1.2", RAW))
            self.assertEqual((release.size, release.sha256), (OLD["size"], OLD["sha256"]))
            self.assertIsNone(mirror.fetch_release(ROOT, "0.1.10"))

    def test_invalid_or_unsigned_data_must_not_be_silently_skipped(self):
        for change in (
            {"size": True}, {"size": 0}, {"size": 67108865}, {"size": OLD["size"]+1},
            {"version": "0.01.2"}, {"version": "0.1.2-beta"}, {"version": "0.1.2.0"},
            {"version": "0.1.7"}, {"sha256": "0"*64}, {"signature": "bad!"},
            {"signature": "A"*512}, {"url": "https://example.invalid/"},
        ):
            with self.subTest(fields=list(change)), patch.object(
                    mirror, "_download", return_value=json.dumps(OLD | change).encode()):
                with self.assertRaises(mirror.ReleaseError):
                    mirror.fetch_release(ROOT)
        for data in (b"", b"{", b"x"*8193, b'{"size":10,' + RAW[1:]):
            with patch.object(mirror, "_download", return_value=data):
                with self.assertRaises(mirror.ReleaseError):
                    mirror.fetch_release(ROOT)

    def test_package_checks_and_deterministic_zip(self):
        sample = b"inert fixture, never executed"
        release = mirror.Release("0.1.7", b"", len(sample), hashlib.sha256(sample).hexdigest())
        for invalid in (sample[:-1], sample+b"!", b"!" + sample[1:]):
            with patch.object(mirror, "_download", return_value=invalid):
                with self.assertRaises(mirror.ReleaseError):
                    release.download()
        with patch.object(mirror, "_download", return_value=sample) as fetch:
            exe, archive = release.download()
            fetch.assert_called_once_with(
                "https://github.com/zhaojiexi/tide-client/releases/download/v0.1.7/TideMayhem-win-x64.exe",
                len(sample), 120,
            )
            self.assertEqual((exe, archive), release.download())
        with ZipFile(BytesIO(archive)) as z:
            self.assertEqual(z.namelist(), ["潮汐海斗.exe", "中文使用说明.txt"])
            self.assertEqual(z.read("潮汐海斗.exe"), sample)
            text = z.read("中文使用说明.txt").decode("utf-8-sig")
            for word in ("解压", "开机自动启动", "取消勾选", "实战识别", "风险"):
                self.assertIn(word, text)

    def test_redirect_validation_before_second_request(self):
        for target in ("http://github.com/file", "https://github.com.evil.invalid/file",
                       "https://user@github.com/zhaojiexi/tide-client/releases/file",
                       "https://github.com:444/zhaojiexi/tide-client/releases/file",
                       "https://github.com/other/tide-client/releases/file", "file:///tmp/a"):
            with self.subTest(target=target), patch.object(mirror, "HTTPSConnection") as connect:
                response = connect.return_value.getresponse.return_value.__enter__.return_value
                response.status = 302
                response.getheader.return_value = target
                with self.assertRaises(mirror.ReleaseError):
                    mirror.fetch_release(ROOT)
                self.assertEqual(connect.call_count, 1)

    def test_streamed_size_limits_and_truncated_downloads(self):
        for length, chunks in ((None, [b"1234", b"56"]), ("6", []), ("5", [b"12", b""])):
            with self.subTest(length=length), patch.object(mirror, "HTTPSConnection") as connect:
                response = MagicMock(status=200)
                response.getheader.return_value = length
                response.isclosed.return_value = False
                response.read1.side_effect = chunks
                connect.return_value.getresponse.return_value.__enter__.return_value = response
                with self.assertRaises(mirror.ReleaseError):
                    mirror._download(mirror._MANIFEST, 5, 15)


if __name__ == "__main__":
    unittest.main()
