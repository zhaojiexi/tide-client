"""Read the public stable Windows release for mirroring. Requires cryptography.

The caller decides where to store the verified bytes. This module neither signs
nor publishes files and has no credential, environment or URL options.
"""

import base64
from contextlib import closing
from dataclasses import dataclass
import hashlib
from http.client import HTTPException, HTTPSConnection
import json
from pathlib import Path
import re
import time
from urllib.parse import urljoin, urlsplit
from xml.etree import ElementTree
from tide_zip import build_zip

from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import padding, rsa


_RELEASES = "https://github.com/zhaojiexi/tide-client/releases"
_MANIFEST = _RELEASES + "/latest/download/tide-update.json"
_ASSET = "TideMayhem-win-x64.exe"
_HOSTS = {"github.com", "release-assets.githubusercontent.com",
          "objects.githubusercontent.com", "github-releases.githubusercontent.com"}
_MAX_MANIFEST = 8192
_MAX_EXE = 64 * 1024 * 1024
_PART = r"(?:0|[1-9][0-9]{0,4})"
_VERSION = re.compile(rf"{_PART}\.{_PART}\.{_PART}")


class ReleaseError(RuntimeError):
    """A download or validation failure. Never replace the existing mirror on error."""


def _version(value: str) -> tuple[int, ...]:
    if not isinstance(value, str) or not _VERSION.fullmatch(value):
        raise ReleaseError("Expected a canonical three-part release version")
    return tuple(map(int, value.split(".")))


def _download(url: str, limit: int, timeout: int) -> bytes:
    """Bound redirects, total elapsed time and body size, without proxies or cookies."""
    deadline = time.monotonic() + timeout

    def remaining() -> float:
        seconds = deadline - time.monotonic()
        if seconds <= 0:
            raise ReleaseError("GitHub release download timed out")
        return seconds

    try:
        for _ in range(5):
            parts = urlsplit(url)
            host = parts.hostname
            if (parts.scheme != "https" or host not in _HOSTS or parts.fragment or
                    parts.netloc.lower() not in {host, f"{host}:443"} or
                    (host == "github.com" and not parts.path.startswith("/zhaojiexi/tide-client/releases/"))):
                raise ReleaseError("Unexpected GitHub release redirect")
            path = parts.path + ("?" + parts.query if parts.query else "")
            with closing(HTTPSConnection(host, timeout=remaining())) as connection:
                connection.request("GET", path, headers={
                    "User-Agent": "TideMayhem-ReleaseMirror", "Cache-Control": "no-cache",
                    "Accept-Encoding": "identity",
                })
                with connection.getresponse() as response:
                    if response.status in (301, 302, 303, 307, 308) and response.getheader("Location"):
                        url = urljoin(url, response.getheader("Location"))
                        continue
                    if response.status != 200:
                        raise ReleaseError(f"GitHub release returned HTTP {response.status}")
                    length = response.getheader("Content-Length")
                    if length is not None and (not length.isascii() or not length.isdecimal()
                                               or not 0 < int(length) <= limit):
                        raise ReleaseError("Invalid GitHub release Content-Length")
                    body = bytearray()
                    while not response.isclosed():
                        seconds = remaining()
                        if connection.sock is not None:
                            connection.sock.settimeout(seconds)
                        chunk = response.read1(min(65536, limit + 1 - len(body)))
                        if not chunk:
                            break
                        body.extend(chunk)
                        if len(body) > limit:
                            raise ReleaseError("GitHub release asset exceeds size limit")
                    remaining()
                    if not body or (length is not None and len(body) != int(length)):
                        raise ReleaseError("Incomplete GitHub release asset")
                    return bytes(body)
    except (OSError, HTTPException, ValueError):
        # A release-asset redirect can contain a transient signed query string.
        raise ReleaseError("Could not download the public GitHub release") from None
    raise ReleaseError("Too many GitHub release redirects")


def _fields(pairs: list[tuple[str, object]]) -> dict:
    fields = dict(pairs)
    if len(fields) != len(pairs):
        raise ReleaseError("Duplicate manifest field")
    return fields


def _public_key(repo_root: Path) -> rsa.RSAPublicKey:
    xml = ElementTree.parse(repo_root / "native" / "update-key.xml").getroot()
    if xml.tag != "RSAKeyValue" or sorted(child.tag for child in xml) != ["Exponent", "Modulus"]:
        raise ReleaseError("Expected the repository RSA public key")

    def number(tag: str) -> int:
        return int.from_bytes(base64.b64decode(xml.findtext(tag), validate=True), "big")

    return rsa.RSAPublicNumbers(number("Exponent"), number("Modulus")).public_key()


@dataclass(frozen=True, slots=True)
class Release:
    version: str
    manifest: bytes
    size: int
    sha256: str

    def download(self) -> tuple[bytes, bytes]:
        """Download by the signed tag, never by a second lookup of latest."""
        exe = _download(f"{_RELEASES}/download/v{self.version}/{_ASSET}", self.size, 120)
        if len(exe) != self.size or hashlib.sha256(exe).hexdigest() != self.sha256:
            raise ReleaseError("EXE size or SHA-256 does not match the signed manifest")
        return exe, build_zip(exe)


def fetch_release(repo_root: Path, minimum: str = "0.1.7") -> Release | None:
    """Return None only for a *verified* stable release below the mirror floor."""
    floor = _version(minimum)
    raw = _download(_MANIFEST, _MAX_MANIFEST, 15)
    if not 0 < len(raw) <= _MAX_MANIFEST:
        raise ReleaseError("Invalid release manifest length")
    try:
        fields = json.loads(raw.decode("utf-8"), object_pairs_hook=_fields)
        if not isinstance(fields, dict) or set(fields) != {"version", "size", "sha256", "signature"}:
            raise ReleaseError("Unexpected release manifest fields")
        version, size, digest = fields["version"], fields["size"], fields["sha256"]
        number = _version(version)
        if type(size) is not int or not 0 < size <= _MAX_EXE:
            raise ReleaseError("Invalid EXE size")
        if not isinstance(digest, str) or not re.fullmatch("[a-f0-9]{64}", digest):
            raise ReleaseError("Invalid EXE SHA-256")
        signature = base64.b64decode(fields["signature"], validate=True)
        payload = f"TideMayhem|stable|win-x64|{_ASSET}|{version}|{size}|{digest}".encode("utf-8")
        _public_key(repo_root).verify(signature, payload, padding.PKCS1v15(), hashes.SHA256())
    except InvalidSignature:
        raise ReleaseError("Stable release signature verification failed") from None
    except (OSError, ValueError, TypeError, RecursionError, ElementTree.ParseError):
        raise ReleaseError("Malformed release manifest or public key") from None
    return Release(version, raw, size, digest) if number >= floor else None
