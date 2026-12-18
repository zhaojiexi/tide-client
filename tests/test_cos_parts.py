"""Exercise multipart upload with an in-memory COS client only."""

from pathlib import Path
import sys
from threading import Barrier, Event, Lock
import unittest
from unittest.mock import Mock

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
from cos_parts import upload_parts  # noqa: E402


BUCKET = "example-1234567890"
KEY = "tide/Tide.zip"
TARGET = dict(Bucket=BUCKET, Key=KEY, UploadId="example-upload")
CONTENT = dict(ContentType="application/zip", CacheControl="no-cache",
               ContentDisposition='attachment; filename="Tide.zip"')
MIB = 1024 * 1024


class PartTests(unittest.TestCase):
    def setUp(self):
        self.client = Mock()
        self.client.create_multipart_upload.return_value = {"UploadId": TARGET["UploadId"]}

    def upload(self, data):
        return upload_parts(self.client, BUCKET, KEY, data, CONTENT)

    def test_four_workers_and_ordered_etags(self):
        barrier, second, lock = Barrier(4, timeout=5), Event(), Lock()
        chunks = [bytes([i]) * MIB for i in range(8)] + [b"tail"]
        seen, active, peak = {}, 0, 0

        def send(**fields):
            nonlocal active, peak
            number = fields.pop("PartNumber")
            body = fields.pop("Body")
            self.assertEqual(fields, dict(TARGET, EnableMD5=True))
            with lock:
                active += 1
                peak = max(peak, active)
            try:
                if number <= 4:
                    barrier.wait()
                if number == 1:
                    self.assertTrue(second.wait(5))
                with lock:
                    seen[number] = body
                if number == 2:
                    second.set()
                return {"ETag": f'"part-{number}"'}
            finally:
                with lock:
                    active -= 1

        self.client.upload_part.side_effect = send
        self.client.complete_multipart_upload.return_value = {"ETag": "complete"}
        self.assertEqual(self.upload(b"".join(chunks)), {"ETag": "complete"})
        self.assertEqual(peak, 4)
        self.assertEqual(seen, dict(enumerate(chunks, 1)))
        self.client.create_multipart_upload.assert_called_once_with(Bucket=BUCKET, Key=KEY, **CONTENT)
        parts = [{"PartNumber": i, "ETag": f'"part-{i}"'} for i in range(1, len(chunks) + 1)]
        self.client.complete_multipart_upload.assert_called_once_with(**TARGET, MultipartUpload={"Part": parts})
        self.client.abort_multipart_upload.assert_not_called()

    def test_initiation_denied_propagates_without_abort(self):
        denied = PermissionError("denied")
        self.client.create_multipart_upload.side_effect = denied
        with self.assertRaises(PermissionError) as caught:
            self.upload(b"fixture")
        self.assertIs(caught.exception, denied)
        self.client.upload_part.assert_not_called()
        self.client.complete_multipart_upload.assert_not_called()
        self.client.abort_multipart_upload.assert_not_called()

    def test_part_failure_survives_failed_cleanup(self):
        failure = TimeoutError("part timeout")
        self.client.upload_part.side_effect = failure
        self.client.abort_multipart_upload.side_effect = PermissionError("denied")
        with self.assertRaises(TimeoutError) as caught:
            self.upload(b"x" * (2 * MIB))
        self.assertIs(caught.exception, failure)
        self.client.complete_multipart_upload.assert_not_called()
        self.client.abort_multipart_upload.assert_called_once_with(**TARGET)

    def test_missing_etag_and_failed_completion_abort(self):
        self.client.upload_part.return_value = {}
        with self.assertRaises(ValueError):
            self.upload(b"fixture")
        self.client.complete_multipart_upload.assert_not_called()
        self.client.abort_multipart_upload.assert_called_once_with(**TARGET)
        self.client.reset_mock()
        self.client.upload_part.return_value = {"ETag": "part"}
        self.client.complete_multipart_upload.side_effect = OSError("failed")
        with self.assertRaises(OSError):
            self.upload(b"x" * MIB)
        self.assertEqual(self.client.upload_part.call_count, 1)
        self.client.abort_multipart_upload.assert_called_once_with(**TARGET)

    def test_empty_body_never_starts_upload(self):
        with self.assertRaises(ValueError):
            self.upload(b"")
        self.client.create_multipart_upload.assert_not_called()


if __name__ == "__main__":
    unittest.main()
