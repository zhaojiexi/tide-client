"""Check a signed Windows build locally, or publish it with --publish."""

import argparse
import ctypes
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.request import HTTPRedirectHandler, Request, build_opener
from tide_zip import build_zip


ROOT = Path(__file__).resolve().parents[1]
OWNER = "zhaojiexi"
REPOSITORY = f"{OWNER}/tide-client"
REPO = f"/repos/{REPOSITORY}"
WORKFLOW = ".github/workflows/release.yml"
ASSET = "TideMayhem-win-x64.exe"
UPDATE = "tide-update.json"
VERSION = r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)"


class ReleaseError(Exception):
    pass


def require(condition, message):
    if not condition:
        raise ReleaseError(message)


def git(*args, stdin=None):
    command = ["git", "-c", "safe.directory=" + ROOT.as_posix(), *args]
    result = subprocess.run(
        command, cwd=ROOT, capture_output=True, input=stdin, timeout=30,
        env={**os.environ, "GIT_TERMINAL_PROMPT": "0", "GCM_INTERACTIVE": "Never",
             "GCM_GUI_PROMPT": "0", "GIT_ASKPASS": ""},
    )
    require(result.returncode == 0, "Git 检查失败，请确认仓库、origin 和 GitHub 登录状态。")
    return result.stdout.decode("utf-8").strip()


def git_head():
    require(Path(git("rev-parse", "--show-toplevel")).resolve() == ROOT, "请在客户端仓库内执行。")
    require(git("branch", "--show-current") == "main", "只支持从 main 发布。")
    origin = git("remote", "get-url", "origin").removesuffix(".git")
    require(origin in {prefix + REPOSITORY for prefix in (
        "https://github.com/", "git@github.com:", "ssh://git@github.com/",
    )}, "origin 必须指向 " + REPOSITORY)
    require(not git("status", "--porcelain", "--untracked-files=all"), "请先提交工作区变更。")
    return git("rev-parse", "HEAD")


def file_version(path):
    api = ctypes.WinDLL("version")
    size = api.GetFileVersionInfoSizeW(str(path), None)
    require(size > 0, "无法读取 Windows 文件版本。")
    data = ctypes.create_string_buffer(size)
    require(api.GetFileVersionInfoW(str(path), 0, size, data), "无法读取 EXE 版本资源。")
    info = ctypes.POINTER(ctypes.c_uint32)()
    length = ctypes.c_uint()
    ok = api.VerQueryValueW(data, "\\", ctypes.byref(info), ctypes.byref(length))
    require(ok and length.value >= 16 and info[0] == 0xFEEF04BD, "EXE 文件版本格式异常。")
    return (info[2] >> 16, info[2] & 0xFFFF, info[3] >> 16, info[3] & 0xFFFF)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def local_build():
    version = (ROOT / "VERSION").read_text(encoding="utf-8-sig").strip()
    require(re.fullmatch(VERSION, version), "VERSION 需要三段数字。")
    path = ROOT / "bin" / "潮汐海斗.exe"
    exe = path.read_bytes()
    require(file_version(path) == (*map(int, version.split(".")), 0), "EXE 版本与 VERSION 不一致。")
    manifest = (path.parent / UPDATE).read_bytes()
    meta = json.loads(manifest.decode("utf-8-sig"))
    digest = sha256(exe)
    require(meta.get("version") == version and meta.get("size") == len(exe)
            and str(meta.get("sha256")).lower() == digest, "签名清单版本、大小或 SHA-256 不符。")
    require(isinstance(meta.get("signature"), str) and meta["signature"].strip(), "缺少更新签名。")
    archive = build_zip(exe)
    checksum = f"{digest}  {ASSET}\n{sha256(archive)}  Tide.zip\n".encode("ascii")
    return version, {ASSET: exe, "Tide.zip": archive, "SHA256SUMS.txt": checksum, UPDATE: manifest}


def credential():
    if os.environ.get("GITHUB_ACTIONS") == "true":
        token = os.environ.get("GITHUB_TOKEN", "")
        require(re.fullmatch(r"[!-~]+", token), "云端发布需要 GitHub Actions 的 GITHUB_TOKEN。")
        return token
    token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN")
    if not token:
        prompt = f"protocol=https\nhost=github.com\nusername={OWNER}\n\n".encode("ascii")
        fields = git("-c", "credential.interactive=false", "-c", "credential.helper=",
                     "-c", "credential.helper=manager", "credential", "fill", stdin=prompt)
        token = next((s[9:] for s in fields.splitlines() if s.startswith("password=")), "")
    require(re.fullmatch(r"[!-~]+", token), "需要 GitHub 发布凭据。")
    return token


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


class GitHub:
    def __init__(self, token):
        self.token = token
        self.opener = build_opener(NoRedirect())

    def request(self, method, path, body=None, *, upload=False, missing_ok=False):
        host = "uploads.github.com" if upload else "api.github.com"
        headers = {"Authorization": "Bearer " + self.token, "Accept": "application/vnd.github+json",
                   "User-Agent": "TideMayhem-release"}
        if upload:
            headers["Content-Type"] = "application/octet-stream"
        elif body is not None:
            headers["Content-Type"] = "application/json"
            body = json.dumps(body, ensure_ascii=False).encode()
        request = Request("https://" + host + path, data=body, method=method, headers=headers)
        for attempt in range(3):
            try:
                with self.opener.open(request, timeout=90) as response:
                    return json.loads(response.read() or b"null")
            except HTTPError as exc:
                if exc.code == 404 and missing_ok:
                    return None
                if exc.code < 500 or method != "GET" or attempt == 2:
                    raise ReleaseError(f"GitHub {method} 返回 HTTP {exc.code}，请核对权限和草稿后重试。") from None
            except (OSError, URLError, http.client.HTTPException):
                if method != "GET" or attempt == 2:
                    raise ReleaseError("GitHub 连接中断，可重新运行脚本核对现有发布状态。") from None
            time.sleep(2 ** attempt)


def verify_publisher(api, head):
    if os.environ.get("GITHUB_ACTIONS") != "true":
        require(api.request("GET", "/user")["login"].lower() == OWNER, "登录账号与仓库所有者不符。")
        return

    # The Actions token identifies an installation. Check the user who dispatched
    # the run and the user who requested this attempt against GitHub's own record.
    expected = {
        "GITHUB_REPOSITORY": REPOSITORY,
        "GITHUB_WORKFLOW_REF": f"{REPOSITORY}/{WORKFLOW}@refs/heads/main",
        "GITHUB_EVENT_NAME": "workflow_dispatch",
        "GITHUB_ACTOR": OWNER,
        "GITHUB_TRIGGERING_ACTOR": OWNER,
        "GITHUB_REF": "refs/heads/main",
        "GITHUB_SHA": head,
        "GITHUB_JOB": "publish",
        "TIDE_PUBLISH": "true",
    }
    for key, value in expected.items():
        require(os.environ.get(key) == value, f"云端发布条件不符，请核对 {key}。")
    run_id = os.environ.get("GITHUB_RUN_ID", "")
    attempt = os.environ.get("GITHUB_RUN_ATTEMPT", "")
    require(re.fullmatch(r"[1-9][0-9]*", run_id) and re.fullmatch(r"[1-9][0-9]*", attempt),
            "无法确认 GitHub Actions 运行编号。")
    run = api.request("GET", f"{REPO}/actions/runs/{run_id}")
    require(str(run.get("id")) == run_id and str(run.get("run_attempt")) == attempt
            and run.get("status") == "in_progress" and run.get("event") == "workflow_dispatch"
            and run.get("path") in (WORKFLOW, WORKFLOW + "@main", WORKFLOW + "@refs/heads/main")
            and run.get("head_branch") == "main" and run.get("head_sha") == head
            and (run.get("repository") or {}).get("full_name") == REPOSITORY
            and (run.get("head_repository") or {}).get("full_name") == REPOSITORY
            and (run.get("actor") or {}).get("login") == OWNER
            and (run.get("triggering_actor") or {}).get("login") == OWNER,
            "GitHub 未确认仓库所有者手动发起的当前主分支发布任务。")


def verify_target(api, tag, head):
    require(api.request("GET", REPO + "/git/ref/heads/main")["object"]["sha"] == head,
            "远端 main 与本地提交不一致。")
    existing = api.request("GET", REPO + "/git/ref/tags/" + tag, missing_ok=True)
    if existing:
        target = existing["object"]
        require(target["type"] == "commit" and target["sha"] == head, "同名标签已有其他目标，请人工核对。")


def find_draft(api, tag):
    page = 1
    draft = None
    version = tuple(map(int, tag[1:].split(".")))
    while True:
        releases = api.request("GET", REPO + f"/releases?per_page=100&page={page}")
        for release in releases:
            other = release["tag_name"]
            if other == tag:
                require(release["draft"] and draft is None, "该版本已发布或存在多个同名草稿。")
                draft = release
            if not release["draft"] and not release["prerelease"] and re.fullmatch("v?" + VERSION, other):
                require(tuple(map(int, other.removeprefix("v").split("."))) < version,
                        "已存在相同或更高的正式版本。")
        if len(releases) < 100:
            return draft
        page += 1


def check_asset(asset, name, data):
    require(asset["name"] == name and asset["state"] == "uploaded" and asset["size"] == len(data)
            and asset.get("digest") == "sha256:" + sha256(data), f"{name} 大小或校验值不符，暂停发布。")


def publish(api, version, head, files, notes):
    tag = "v" + version
    verify_publisher(api, head)
    require(api.request("GET", REPO)["full_name"].lower() == REPOSITORY, "远端仓库名称不符。")
    verify_target(api, tag, head)
    draft = find_draft(api, tag)
    if draft is None:
        draft = api.request("POST", REPO + "/releases", {
            "tag_name": tag, "target_commitish": head, "name": "潮汐海斗 " + tag,
            "body": notes, "draft": True, "prerelease": False,
        })
    path = REPO + f"/releases/{int(draft['id'])}"

    def draft_assets():
        current = api.request("GET", path)
        require(current["draft"] and not current["prerelease"] and current["tag_name"] == tag
                and current["target_commitish"] == head and current["body"] == notes,
                "现有草稿的版本、提交或说明不同，请到 GitHub 核对。")
        assets = {item["name"]: item for item in current["assets"]}
        require(assets.keys() <= files.keys(), "草稿包含其他附件，请人工核对。")
        return assets

    assets = draft_assets()
    for name, data in files.items():
        asset = assets.get(name)
        # GitHub can leave a zero-byte starter after a failed upload.
        if asset and asset["state"] == "starter" and asset["size"] == 0:
            api.request("DELETE", REPO + f"/releases/assets/{int(asset['id'])}")
            asset = None
        if not asset:
            asset = api.request("POST", path + "/assets?name=" + name, data, upload=True)
        check_asset(asset, name, data)
        print(f"已核对 {name}")

    require(git_head() == head, "发布过程中本地提交发生变化。")
    verify_target(api, tag, head)
    assets = draft_assets()
    require(assets.keys() == files.keys(), "草稿附件不完整。")
    for name, data in files.items():
        check_asset(assets[name], name, data)
    published = api.request("PATCH", path, {"draft": False, "prerelease": False, "make_latest": "true"})
    require(not published["draft"] and not published["prerelease"] and published["tag_name"] == tag,
            "请核对 GitHub 发布结果。")
    print(f"https://github.com/{REPOSITORY}/releases/tag/{tag}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--notes-file", type=Path, help="UTF-8 中文发布说明")
    parser.add_argument("--publish", action="store_true", help="联网上传并正式发布")
    args = parser.parse_args()
    head = git_head()
    version, files = local_build()
    notes = args.notes_file.read_text(encoding="utf-8-sig") if args.notes_file else ""
    if args.publish:
        require(notes.partition("\n")[0].rstrip() in (f"## 潮汐海斗 {version}", f"## 潮汐海斗 v{version}"),
                f"正式发布需要 --notes-file，首行应为「## 潮汐海斗 {version}」。")
    print(f"本地检查通过 v{version} · {head[:12]} · SHA-256 {sha256(files[ASSET])}")
    if args.publish:
        publish(GitHub(credential()), version, head, files, notes.strip())


if __name__ == "__main__":
    try:
        main()
    except ReleaseError as exc:
        sys.exit(str(exc))
    except (OSError, ValueError, KeyError, TypeError, AttributeError, subprocess.TimeoutExpired) as exc:
        sys.exit(f"检查或发布中断（{type(exc).__name__}），请检查本地文件、版本及 GitHub 状态。")
