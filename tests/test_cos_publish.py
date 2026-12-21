"""Offline channel tests. No COS SDK, network, credentials or real executables."""

import gzip
import hashlib
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import cos_publish as pub  # noqa: E402


class FakeStore:
    def __init__(self, current=None, fail=None):
        self.objects = dict(current or {})
        self.writes = []
        self.fail = fail

    def current(self, key):
        return self.objects.get(key)

    def put(self, key, body, *, compressed=False):
        self.writes.append((key, body, compressed))
        if key == self.fail:
            raise OSError("simulated upload failure")
        self.objects[key] = body


def fixture(directory, seq):
    directory.mkdir(exist_ok=True)
    header = dict(schema=1, patch="16.24", date="2026-12-17", publicDate="2026-12-17",
                  build=1797562326339, publicSeq=seq)
    body = json.dumps(dict(header, heroes={"1": {}}, items={"2": "item"},
                           augments={"3": {}}, matches=123)).encode()
    doc = dict(header, file="stats.json", size=len(body), sha256=hashlib.sha256(body).hexdigest())
    raw = json.dumps(doc).encode()
    (directory / "stats.json").write_bytes(body)
    (directory / "manifest.json").write_bytes(raw)
    return doc, raw, body


class PublishTests(unittest.TestCase):
    def test_log_only_known_service_codes(self):
        error = Mock()
        error.get_status_code.return_value = 403
        for code in ("AccessDenied", "InvalidAccessKeyId", "SignatureDoesNotMatch"):
            error.get_error_code.return_value = code
            self.assertEqual(pub.safe_failure(error), "HTTP 403 " + code)
        error.get_error_code.return_value = "unknown-secret-header"
        self.assertEqual(pub.safe_failure(error), "HTTP 403 CosServiceError")
        self.assertEqual(pub.safe_failure(OSError("private-url")), "OSError")
        client_error = type("CosClientError", (Exception,), {})
        self.assertEqual(pub.safe_failure(client_error("private-url: The write operation timed out")),
                         "CosClientError: write timeout")

    def setUp(self):
        root = Path(self.enterContext(TemporaryDirectory()))
        self.enterContext(patch.object(pub, "ROOT", root))
        self.bundled = root / "data"
        self.upstream = root / "upstream"
        fixture(self.bundled, 2)
        self.doc, self.raw, self.body = fixture(self.upstream, 3)
        self.key = f"data/{self.doc['sha256']}.json"

    def test_data_only_never_fetches_or_changes_a_release(self):
        (pub.ROOT / "cos-domain.txt").write_text("example-123.cos.ap-shanghai.myqcloud.com")
        store = FakeStore({pub.RELEASE: b"original", "Tide.zip": b"unchanged"})
        args = ["cos_publish.py", "--data", str(self.upstream), "--publish", "--data-only"]
        with patch.object(sys, "argv", args), patch.object(pub, "Cos", return_value=store), \
                patch.dict(sys.modules, {"cos_release": None}):
            pub.main()
            pub.main()  # Retrying a successful collection is a no-op.
        self.assertEqual([key for key, _, _ in store.writes], [self.key, pub.DATA])
        self.assertEqual(store.objects[pub.RELEASE], b"original")
        self.assertEqual(store.objects["Tide.zip"], b"unchanged")

    def test_precommit_batch_guard(self):
        (pub.ROOT / "cos-domain.txt").write_text("unused")
        args = ["cos_publish.py", "--data", str(self.upstream), "--baseline", str(self.bundled)]
        with patch.object(sys, "argv", args):
            pub.main()
            fixture(self.bundled, 3)
            pub.main()
            fixture(self.bundled, 4)
            with self.assertRaisesRegex(ValueError, "decrease"):
                pub.main()
        with self.assertRaisesRegex(ValueError, "Conflicting snapshot"):
            pub.check_batch(self.doc, self.doc | {"sha256": "0" * 64})

    def test_repository_snapshot_and_corruption(self):
        doc, raw, body = pub.snapshot(ROOT / "data")
        self.assertEqual(json.loads(raw), doc)
        self.assertEqual(hashlib.sha256(body).hexdigest(), doc["sha256"])
        (self.upstream / "stats.json").write_bytes(b"!" + self.body[1:])
        store = FakeStore()
        with self.assertRaises(ValueError):
            pub.publish_data(store, self.upstream)
        self.assertEqual(store.writes, [])

    def test_newer_revision_from_either_source_and_manifest_last(self):
        for upstream_seq in (1, 3):
            with self.subTest(upstream_seq=upstream_seq):
                fixture(self.upstream, upstream_seq)
                winner = self.bundled if upstream_seq == 1 else self.upstream
                doc, raw, body = pub.snapshot(winner)
                store = FakeStore()
                pub.publish_data(store, self.upstream)
                (key, zipped, compressed), last = store.writes
                self.assertTrue(compressed)
                self.assertEqual(gzip.decompress(zipped), body)
                self.assertEqual(key, f"data/{hashlib.sha256(body).hexdigest()}.json")
                self.assertEqual(last, ("data/manifest.json", raw, False))
                self.assertEqual(doc["publicSeq"], max(2, upstream_seq))
                pub.publish_data(store, self.upstream)
                self.assertEqual(len(store.writes), 2)

    def test_failed_data_upload_preserves_channel(self):
        old = (self.bundled / "manifest.json").read_bytes()
        store = FakeStore({pub.DATA: old}, fail=self.key)
        with self.assertRaises(OSError):
            pub.publish_data(store, self.upstream)
        self.assertEqual(store.objects, {pub.DATA: old})

    def test_repair_cannot_downgrade_or_overwrite_conflicting_revision(self):
        for change in ({"publicSeq": 4}, {"sha256": "0" * 64}):
            with self.subTest(change=change):
                store = FakeStore({pub.DATA: json.dumps(self.doc | change).encode()})
                with self.assertRaises(ValueError):
                    pub.publish_data(store, self.upstream, repair=True)
                self.assertEqual(store.writes, [])

    def test_release_order_skip_and_failure(self):
        exe, archive = b"inert fixture", b"archive fixture"
        info = dict(version="0.1.10", sha256=hashlib.sha256(exe).hexdigest())
        release = Mock(**info, manifest=json.dumps(info).encode())
        release.download.return_value = exe, archive
        old = json.dumps(info | {"version": "0.1.9"}).encode()
        store = FakeStore({pub.RELEASE: old})
        pub.publish_release(store, None)
        self.assertEqual(store.writes, [])
        pub.publish_release(store, release)
        checks = (f"{info['sha256']}  TideMayhem-win-x64.exe\n"
                  f"{hashlib.sha256(archive).hexdigest()}  Tide.zip\n").encode("ascii")
        self.assertEqual(store.writes, [
            ("releases/v0.1.10/SHA256SUMS.txt", checks, False),
            ("releases/v0.1.10/TideMayhem-win-x64.exe", exe, False),
            ("Tide.zip", archive, False),
            ("releases/tide-update.json", release.manifest, False),
        ])
        pub.publish_release(store, release)
        release.download.assert_called_once_with()
        for fail in (store.writes[0][0], store.writes[1][0], "Tide.zip"):
            with self.subTest(fail=fail):
                broken = FakeStore({pub.RELEASE: old}, fail=fail)
                with self.assertRaises(OSError):
                    pub.publish_release(broken, release)
                self.assertEqual(broken.current(pub.RELEASE), old)
        newer = FakeStore({pub.RELEASE: json.dumps(info | {"version": "0.2.0"}).encode()})
        with self.assertRaises(ValueError):
            pub.publish_release(newer, release, repair=True)
        self.assertEqual(newer.writes, [])

    def test_policies_are_limited_to_tide_prefix(self):
        host = "fixture-1234567890.cos.ap-shanghai.myqcloud.com"
        policies = pub.policies(host)
        for name, actions in (("bucket-read", ["name/cos:GetObject"]),
                              ("cam-publish", ["name/cos:GetObject", "name/cos:PutObject"]),
                              ("cam-publish-multipart", ["name/cos:GetObject", "name/cos:PutObject",
                               "name/cos:InitiateMultipartUpload", "name/cos:UploadPart",
                               "name/cos:CompleteMultipartUpload", "name/cos:AbortMultipartUpload"])):
            rule, = policies[name]["statement"]
            target = "qcs::cos:ap-shanghai:uid/1234567890:fixture-1234567890/tide/*"
            self.assertEqual("principal" in rule, name == "bucket-read")
            if name == "bucket-read":
                self.assertEqual(rule["principal"], {"qcs": ["qcs::cam::anyone:anyone"]})
            self.assertEqual((rule["resource"], rule["action"]), ([target], actions))
        with self.assertRaises(ValueError):
            pub.policies(host + "/other/")


if __name__ == "__main__":
    unittest.main()
