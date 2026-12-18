"""Optional multipart upload for in-memory Tide release artifacts."""

from concurrent.futures import ThreadPoolExecutor, as_completed
from contextlib import suppress

PART_SIZE = 1024 * 1024


def upload_parts(client, bucket, key, body, content):
    """Upload the complete object key, preserving COS metadata and SDK errors."""
    if not 0 < len(body) <= 10_000 * PART_SIZE:
        raise ValueError("Expected between 1 and 10000 nonempty COS parts")
    target = {"Bucket": bucket, "Key": key}
    # No session exists to abort when initiation is denied.
    upload_id = client.create_multipart_upload(**target, **content)["UploadId"]
    if not upload_id:
        raise ValueError("Missing COS upload ID")
    target["UploadId"] = upload_id

    def send(offset):
        number = offset // PART_SIZE + 1
        reply = client.upload_part(**target, PartNumber=number, EnableMD5=True,
                                   Body=body[offset:offset + PART_SIZE])
        if not reply.get("ETag"):
            raise ValueError("Missing COS part ETag")
        return {"PartNumber": number, "ETag": reply["ETag"]}

    try:
        with ThreadPoolExecutor(max_workers=4) as workers:
            jobs = [workers.submit(send, offset) for offset in range(0, len(body), PART_SIZE)]
            try:
                parts = [job.result() for job in as_completed(jobs)]
            finally:
                for job in jobs:
                    job.cancel()
        parts.sort(key=lambda part: part["PartNumber"])
        return client.complete_multipart_upload(**target, MultipartUpload={"Part": parts})
    except BaseException:
        # The pool has drained, so no in-flight part can race the abort.
        with suppress(Exception):
            client.abort_multipart_upload(**target)
        raise
