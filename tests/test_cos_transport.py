"""Exercise the real SDK request builder against mocked network transports."""
import os
import sys
import unittest
from pathlib import Path
from unittest.mock import MagicMock, patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import cos_publish as pub


class Transport(unittest.TestCase):
    host = "fixture-1234567890.cos.ap-shanghai.myqcloud.com"

    def setUp(self):
        with patch.dict(os.environ, {"TIDE_COS_SECRET_ID": "test-only", "TIDE_COS_SECRET_KEY": "test-only"}):
            self.store = pub.Cos(self.host)

    def test_sdk_gzip_and_anonymous_range(self):
        response = MagicMock(headers={})
        with patch.object(self.store.client, "send_request", return_value=response) as send, \
                patch.object(pub, "HTTPSConnection") as connect:
            conn = connect.return_value
            resp = conn.getresponse.return_value.__enter__.return_value
            resp.status = 206
            resp.getheader.return_value = "bytes 0-0/3"
            resp.read.return_value = b"a"
            self.store.put("data/example.json", b"abc", compressed=True)
            request = send.call_args.kwargs
            self.assertEqual(request["url"], "https://" + self.host + "/tide/data/example.json")
            self.assertEqual(request["method"], "PUT")
            self.assertEqual(request["headers"]["Content-Encoding"], "gzip")
            self.assertIn("Content-MD5", request["headers"])
            conn.request.assert_called_once_with("GET", "/tide/data/example.json",
                                                 headers={"Cache-Control": "no-cache", "Range": "bytes=0-0"})

    def test_zip_is_a_download_and_anonymous_denial_fails_closed(self):
        with patch.object(self.store.client, "send_request", return_value=MagicMock(headers={})) as send, \
                patch.object(pub, "HTTPSConnection") as connect:
            connect.return_value.getresponse.return_value.__enter__.return_value.status = 403
            with self.assertRaisesRegex(RuntimeError, "403"):
                self.store.put("Tide.zip", b"abc")
            headers = send.call_args.kwargs["headers"]
            self.assertIn("no-cache", headers["Cache-Control"])
            self.assertEqual(headers["Content-Type"], "application/zip")
            self.assertIn("attachment", headers["Content-Disposition"])

    def test_large_zip_uses_parts_and_checks_public_download(self):
        body = b"a" * (2 * 1024 * 1024)
        with patch("cos_parts.upload_parts") as upload, patch.object(pub, "HTTPSConnection") as connect:
            resp = connect.return_value.getresponse.return_value.__enter__.return_value
            resp.status, resp.read.return_value = 206, body[:1]
            resp.getheader.return_value = f"bytes 0-0/{len(body)}"
            self.store.put("Tide.zip", body)
            self.assertEqual(upload.call_args.args[1:4], (self.store.name, "tide/Tide.zip", body))
            self.assertEqual(upload.call_args.args[4]["ContentType"], "application/zip")
            resp.status = 403
            with self.assertRaisesRegex(RuntimeError, "403"):
                self.store.put("Tide.zip", body)


if __name__ == "__main__":
    unittest.main()
