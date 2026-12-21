"""Publish only validated public Tide artifacts. No credential is embedded in the app."""
import argparse
import gzip
import hashlib
import json
import logging
import os
import re
import sys
from contextlib import closing
from datetime import date
from http.client import HTTPSConnection
from io import BytesIO
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
HOST = re.compile(r"([a-z0-9][a-z0-9-]{0,49}-([0-9]{5,15}))\.cos\.([a-z]{2}-[a-z0-9-]{2,32})\.myqcloud\.com")
PREFIX = "tide/"
DATA = "data/manifest.json"
RELEASE = "releases/tide-update.json"
EXE = "TideMayhem-win-x64.exe"


def safe_failure(error):
    # A service exception may include request headers and signed URLs. Only
    # expose documented fixed codes, never its message, headers or arguments.
    status = getattr(error, "get_status_code", lambda: None)()
    code = getattr(error, "get_error_code", lambda: None)()
    known = ("AccessDenied", "InvalidAccessKeyId", "SignatureDoesNotMatch",
             "InvalidSecurity", "NoSuchBucket", "NoSuchKey", "RequestTimeTooSkewed",
             "ExpiredToken", "InvalidToken", "InvalidArgument", "FileAlreadyExists",
             "UserSuspend", "RequestExpired", "InvalidDigest", "BadDigest",
             "RequestTimeout", "IncompleteBody", "InvalidPart", "InvalidPartOrder",
             "NoSuchUpload", "EntityTooSmall", "EntityTooLarge", "InvalidContentLength",
             "InvalidRequest", "InvalidURI", "MalformedXML", "InvalidHeader", "SlowDown")
    if type(status) is int:
        return f"HTTP {status} " + (code if code in known else "CosServiceError")
    if type(error).__name__ == "CosClientError":
        message = str(error).lower()
        for marker, reason in (("write operation timed out", "write timeout"),
                               ("read timed out", "read timeout"),
                               ("connect timeout", "connection timeout"),
                               ("timed out", "network timeout"),
                               ("connection reset", "connection reset"),
                               ("sslerror", "TLS error")):
            if marker in message:
                return "CosClientError: " + reason
    return str(error) if type(error) in (ValueError, RuntimeError) else type(error).__name__


def bucket(host):
    match = HOST.fullmatch(host)
    if not match or len(host) > 128 or len(match[1]) > 63:
        raise ValueError("Expected the default public COS bucket domain, without path or credentials")
    return match.groups()


def policies(host):
    name, appid, region = bucket(host)
    # Both COS resources use uid/ followed by the numeric APPID, not a UIN.
    resource = f"qcs::cos:{region}:uid/{appid}:{name}/{PREFIX}*"
    public = {"effect": "allow", "action": ["name/cos:GetObject"],
              "resource": [resource],
              "principal": {"qcs": ["qcs::cam::anyone:anyone"]}}
    publisher = {"effect": "allow", "action": ["name/cos:GetObject", "name/cos:PutObject"],
                 "resource": [resource]}
    multipart = dict(publisher, action=publisher["action"] + [
        "name/cos:InitiateMultipartUpload", "name/cos:UploadPart",
        "name/cos:CompleteMultipartUpload", "name/cos:AbortMultipartUpload"])
    return {name: {"version": "2.0", "statement": [rule]}
            for name, rule in (("bucket-read", public), ("cam-publish", publisher),
                               ("cam-publish-multipart", multipart))}


class Cos:
    def __init__(self, host):
        from qcloud_cos import CosConfig, CosS3Client
        self.name, _, region = bucket(host)
        self.host = host
        sid = os.environ.get("TIDE_COS_SECRET_ID", "").strip()
        key = os.environ.get("TIDE_COS_SECRET_KEY", "").strip()
        if not sid or not key:
            raise RuntimeError("Set both repository Actions secrets before publishing")
        # Large PUTs from hosted runners may take longer than the SDK's 30 s.
        # Give a transfer time to finish and bound the total retry budget.
        logging.getLogger("qcloud_cos").setLevel(logging.CRITICAL)
        self.client = CosS3Client(CosConfig(SecretId=sid, SecretKey=key, Region=region,
                                            Scheme="https", AllowRedirects=False, Timeout=210), retry=1)

    def current(self, key):
        from qcloud_cos.cos_exception import CosServiceError
        print("Checking", PREFIX + key, flush=True)
        try:
            obj = self.client.get_object(Bucket=self.name, Key=PREFIX + key)
        except CosServiceError as error:
            if error.get_status_code() == 404 and error.get_error_code() == "NoSuchKey":
                return None
            raise
        with closing(obj["Body"].get_raw_stream()) as stream:
            raw = stream.read(32769)
        if len(raw) > 32768:
            raise ValueError("Oversize COS manifest")
        return raw

    def put(self, key, body, *, compressed=False):
        fixed = key in {DATA, RELEASE, "Tide.zip"}
        content = {"ContentType": "application/json" if key.endswith(".json") else "application/octet-stream",
                   "CacheControl": "no-cache, max-age=0, must-revalidate" if fixed else "public, max-age=31536000, immutable"}
        if compressed:
            content["ContentEncoding"] = "gzip"
        if key == "Tide.zip":
            content.update(ContentType="application/zip", ContentDisposition='attachment; filename="Tide.zip"')
        print("Uploading", PREFIX + key, len(body), "bytes", flush=True)
        if len(body) >= 2 * 1024 * 1024:
            from cos_parts import upload_parts
            from qcloud_cos.cos_exception import CosServiceError
            try:
                upload_parts(self.client, self.name, PREFIX + key, body, content)
            except CosServiceError as error:
                if error.get_status_code() != 403 or error.get_error_code() != "AccessDenied":
                    raise
                print("Multipart permission missing, using standard PutObject", flush=True)
                self._single(key, body, content)
        else:
            self._single(key, body, content)
        print("Checking public download", PREFIX + key, flush=True)
        # Check unauthenticated access, not just the publisher's permissions.
        # Only read the first byte of large files to avoid recurring egress.
        small = key in {DATA, RELEASE}
        with closing(HTTPSConnection(self.host, timeout=15)) as conn:
            headers = {"Cache-Control": "no-cache"}
            if not small:
                headers["Range"] = "bytes=0-0"
            conn.request("GET", "/" + PREFIX + key, headers=headers)
            with conn.getresponse() as resp:
                if small:
                    ok = resp.status == 200 and resp.read(len(body) + 1) == body
                else:
                    ok = (resp.status == 206 and resp.read(2) == body[:1]
                          and resp.getheader("Content-Range") == f"bytes 0-0/{len(body)}")
                if not ok:
                    raise RuntimeError(f"Public download check failed for {key} (HTTP {resp.status})")
        print("Verified", key, len(body), "bytes")

    def _single(self, key, body, content):
        with BytesIO(body) as stream:
            self.client.put_object(Bucket=self.name, Key=PREFIX + key, Body=stream, EnableMD5=True, **content)


def rank(doc):
    if (doc["schema"] != 1 or doc["file"] != "stats.json" or
            not re.fullmatch(r"[0-9]{1,5}\.[0-9]{1,5}", doc["patch"]) or
            not re.fullmatch(r"[0-9a-f]{64}", doc["sha256"]) or
            not all(type(doc[k]) is int and doc[k] >= 0 for k in ("build", "publicSeq", "size"))
            or not 0 < doc["size"] <= 32 * 1024 * 1024):
        raise ValueError("Invalid snapshot manifest")
    return (tuple(map(int, doc["patch"].split("."))), date.fromisoformat(doc["date"]),
            date.fromisoformat(doc["publicDate"]), doc["build"], doc["publicSeq"])


def snapshot(directory):
    raw = (directory / "manifest.json").read_bytes()
    if len(raw) > 32768:
        raise ValueError("Oversize data manifest")
    doc = json.loads(raw)
    rank(doc)
    path = directory / "stats.json"
    if path.stat().st_size != doc["size"]:
        raise ValueError("Snapshot size mismatch")
    body = path.read_bytes()
    if hashlib.sha256(body).hexdigest() != doc["sha256"]:
        raise ValueError("Snapshot SHA-256 mismatch")
    stats = json.loads(body)
    if (any(stats[k] != doc[k] for k in ("schema", "patch", "date", "publicDate", "build", "publicSeq"))
            or not all(isinstance(stats[k], dict) and stats[k] for k in ("heroes", "augments", "items"))
            or type(stats["matches"]) is not int or stats["matches"] <= 0):
        raise ValueError("Snapshot content mismatch")
    return doc, raw, body


def check_batch(doc, prior):
    if rank(prior) > rank(doc):
        raise ValueError("Refusing to decrease the published data batch")
    if rank(prior) == rank(doc) and prior["sha256"] != doc["sha256"]:
        raise ValueError("Conflicting snapshot; increase the collector revision first")


def publish_data(store, directory, repair=False):
    upstream = snapshot(directory)
    bundled = snapshot(ROOT / "data")
    # Some local builds carry a newer collector revision of the same ARAMKit
    # batch. Never replace that snapshot with a less complete copy.
    doc, raw, body = max((upstream, bundled), key=lambda item: rank(item[0]))
    old = store.current(DATA)
    if old is not None:
        prior = json.loads(old)
        check_batch(doc, prior)
        if rank(prior) == rank(doc) and not repair:
            print("Statistics already current", doc["date"])
            return
    store.put("data/" + doc["sha256"] + ".json", gzip.compress(body, compresslevel=6, mtime=0), compressed=True)
    store.put(DATA, raw)


def publish_release(store, release, repair=False):
    if release is None:
        print("No signed COS-capable stable release yet. Leaving the ZIP and client channel untouched.")
        return
    old = store.current(RELEASE)
    if old is not None:
        previous = json.loads(old)
        if tuple(map(int, previous["version"].split("."))) > tuple(map(int, release.version.split("."))):
            raise ValueError("Refusing to downgrade the public release")
        if previous["version"] == release.version:
            if previous["sha256"] != release.sha256:
                raise ValueError("Version already published with a different executable")
            if not repair and old == release.manifest:
                print("Client already current", release.version)
                return
    exe, archive = release.download()
    # A small, versioned checksum file confirms write and anonymous read
    # access before uploading the large Windows artifacts. Publish pointers last.
    checksums = (f"{release.sha256}  {EXE}\n"
                 f"{hashlib.sha256(archive).hexdigest()}  Tide.zip\n").encode("ascii")
    store.put(f"releases/v{release.version}/SHA256SUMS.txt", checksums)
    store.put(f"releases/v{release.version}/{EXE}", exe)
    store.put("Tide.zip", archive)
    store.put(RELEASE, release.manifest)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--data", type=Path, help="Directory from the tide-data checkout")
    parser.add_argument("--baseline", type=Path, help="Reject a stale or conflicting candidate before committing it")
    parser.add_argument("--publish", action="store_true", help="Perform real writes to the configured bucket")
    parser.add_argument("--data-only", action="store_true", help="Sync statistics without checking or publishing a client release")
    parser.add_argument("--repair", action="store_true", help="Re-send the current version even when manifests match")
    parser.add_argument("--policies", type=Path, help="Export the two scoped console policies without connecting")
    args = parser.parse_args()
    host = (ROOT / "cos-domain.txt").read_text("utf-8-sig").strip()
    if args.policies:
        docs = policies(host)
        args.policies.mkdir(exist_ok=True, parents=True)
        for name, policy in docs.items():
            (args.policies / (name + ".json")).write_text(json.dumps(policy, indent=2) + "\n", encoding="utf-8")
        print(f"https://{host}/tide/Tide.zip")
        return
    if not args.data:
        parser.error("--data is required")
    if args.baseline:
        check_batch(snapshot(args.data)[0], snapshot(args.baseline)[0])
    if not args.publish:
        print("Validated snapshots:", snapshot(args.data)[0]["date"], snapshot(ROOT / "data")[0]["date"])
        return
    if host == "disabled":
        raise RuntimeError("Configure cos-domain.txt before publishing")
    store = Cos(host)
    failed = False
    tasks = [("statistics", lambda: publish_data(store, args.data, args.repair))]
    if not args.data_only:
        from cos_release import fetch_release
        tasks.insert(0, ("client", lambda: publish_release(store, fetch_release(ROOT), args.repair)))
    for name, task in tasks:
        try:
            task()
        except Exception as exc:
            print(f"::error::COS {name} failed: {safe_failure(exc)}", file=sys.stderr)
            failed = True
    if failed:
        sys.exit(1)


if __name__ == "__main__":
    main()
