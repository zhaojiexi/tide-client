"""Offline release authorization tests. No GitHub, credentials or real EXE required."""

import os
from pathlib import Path
import sys
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import release  # noqa: E402


HEAD = "a" * 40
ENV = {
    "GITHUB_ACTIONS": "true", "GITHUB_REPOSITORY": "zhaojiexi/tide-client",
    "GITHUB_WORKFLOW_REF": "zhaojiexi/tide-client/.github/workflows/release.yml@refs/heads/main",
    "GITHUB_EVENT_NAME": "workflow_dispatch", "GITHUB_REF": "refs/heads/main",
    "GITHUB_ACTOR": "zhaojiexi", "GITHUB_TRIGGERING_ACTOR": "zhaojiexi",
    "GITHUB_JOB": "publish", "GITHUB_SHA": HEAD, "TIDE_PUBLISH": "true",
    "GITHUB_RUN_ID": "321", "GITHUB_RUN_ATTEMPT": "2",
}
RUN = {
    "id": 321, "run_attempt": 2, "status": "in_progress", "event": "workflow_dispatch",
    "path": ".github/workflows/release.yml", "head_branch": "main", "head_sha": HEAD,
    "actor": {"login": "zhaojiexi"}, "triggering_actor": {"login": "zhaojiexi"},
    "repository": {"full_name": "zhaojiexi/tide-client"},
    "head_repository": {"full_name": "zhaojiexi/tide-client"},
}


class PublisherTests(unittest.TestCase):
    @patch.dict(os.environ, ENV, clear=True)
    def test_run_verified_without_personal_account_endpoint(self):
        for suffix in ("", "@main", "@refs/heads/main"):
            with self.subTest(suffix=suffix):
                api = Mock()
                api.request.return_value = RUN | {"path": RUN["path"] + suffix}
                release.verify_publisher(api, HEAD)
                api.request.assert_called_once_with("GET", release.REPO + "/actions/runs/321")

    def test_local_owner_still_required(self):
        with patch.dict(os.environ, {}, clear=True):
            api = Mock()
            api.request.return_value = {"login": "zhaojiexi"}
            release.verify_publisher(api, HEAD)
            api.request.assert_called_once_with("GET", "/user")
            api.request.return_value = {"login": "other"}
            with self.assertRaises(release.ReleaseError):
                release.publish(api, "0.1.17", HEAD, {}, "example")
            self.assertEqual(api.request.call_count, 2)

    def test_no_actions_fallback_to_personal_token_or_git(self):
        with patch.dict(os.environ, ENV | {"GH_TOKEN": "personal"}, clear=True), patch.object(release, "git") as git:
            with self.assertRaises(release.ReleaseError):
                release.credential()
            os.environ["GITHUB_TOKEN"] = "actions"
            self.assertEqual(release.credential(), "actions")
            git.assert_not_called()
        with patch.dict(os.environ, {"GH_TOKEN": "local"}, clear=True):
            self.assertEqual(release.credential(), "local")

    def test_wrong_dispatch_context_stops_before_api(self):
        for key, invalid in {
            "GITHUB_REPOSITORY": "other/tide-client", "GITHUB_WORKFLOW_REF": "other",
            "GITHUB_EVENT_NAME": "pull_request", "GITHUB_REF": "refs/tags/main",
            "GITHUB_ACTOR": "other", "GITHUB_TRIGGERING_ACTOR": "other",
            "GITHUB_JOB": "test", "GITHUB_SHA": "b" * 40, "TIDE_PUBLISH": "false",
            "GITHUB_RUN_ID": "../other", "GITHUB_RUN_ATTEMPT": "",
        }.items():
            with self.subTest(key=key), patch.dict(os.environ, ENV | {key: invalid}, clear=True):
                api = Mock()
                with self.assertRaises(release.ReleaseError):
                    release.publish(api, "0.1.17", HEAD, {}, "example")
                api.request.assert_not_called()

    @patch.dict(os.environ, ENV, clear=True)
    def test_github_run_must_match_even_if_environment_looks_valid(self):
        for key, invalid in {
            "id": 322, "run_attempt": 1, "status": "completed", "event": "push",
            "path": ".github/workflows/release.yml@other", "head_branch": "dev", "head_sha": "b" * 40,
            "actor": {"login": "other"}, "triggering_actor": None,
            "repository": {"full_name": "other/tide-client"}, "head_repository": None,
        }.items():
            with self.subTest(key=key):
                api = Mock()
                api.request.return_value = RUN | {key: invalid}
                with self.assertRaises(release.ReleaseError):
                    release.publish(api, "0.1.17", HEAD, {}, "example")
                api.request.assert_called_once_with("GET", release.REPO + "/actions/runs/321")

    @patch.dict(os.environ, ENV, clear=True)
    def test_valid_run_still_rejects_changed_remote_main(self):
        api = Mock()
        api.request.side_effect = [RUN, RUN["repository"], {"object": {"sha": "b" * 40}}]
        with self.assertRaisesRegex(release.ReleaseError, "远端 main"):
            release.publish(api, "0.1.17", HEAD, {}, "example")
        self.assertTrue(all(c.args[0] == "GET" for c in api.request.call_args_list))


class NotesTests(unittest.TestCase):
    def run_cli(self, notes, publish):
        args = ["release.py"]
        if notes is not None:
            args += ["--notes-file", "RELEASE-NOTES.md"]
        if publish:
            args.append("--publish")
        with (patch.object(sys, "argv", args), patch.object(Path, "read_text", return_value=notes),
              patch.object(release, "git_head", return_value=HEAD),
              patch.object(release, "local_build", return_value=("0.1.17", {release.ASSET: b"example"})),
              patch.object(release, "credential", return_value="fixture") as credential,
              patch.object(release, "publish") as send, patch("builtins.print")):
            try:
                release.main()
            except release.ReleaseError:
                credential.assert_not_called()
                send.assert_not_called()
                raise
            self.assertEqual(credential.call_count, int(publish))
            self.assertEqual(send.call_count, int(publish))

    def test_formal_publish_checks_first_line_before_touching_credentials(self):
        for notes in (None, "", "## 潮汐海斗 0.1.11", "## 潮汐海斗 0.1.170",
                      "# 其他\n## 潮汐海斗 0.1.17", "\n## 潮汐海斗 0.1.17"):
            with self.subTest(notes=notes), self.assertRaises(release.ReleaseError):
                self.run_cli(notes, True)
        for prefix in ("", "v"):
            self.run_cli(f"## 潮汐海斗 {prefix}0.1.17\n\n更新说明", True)

    def test_dry_run_never_contacts_github(self):
        self.run_cli(None, False)
        self.run_cli("## 潮汐海斗 0.1.11", False)


if __name__ == "__main__":
    unittest.main()
