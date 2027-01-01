"""Offline release checks. No credentials, signing keys, builds or live Git operations."""
import hashlib
import importlib.util
import plistlib
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, call, patch

ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("snapvik_release", ROOT / "Scripts/release.py")
release = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(release)


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        for target in (release.subprocess, release.urllib.request):
            guard = patch.object(target, "Popen" if target is release.subprocess else "urlopen",
                                 side_effect=AssertionError("Unexpected external operation"))
            guard.start()
            self.addCleanup(guard.stop)

    def test_numeric_version_order_and_limits(self):
        self.assertEqual(release.version("0.65534.9"), (0, 65534, 9))
        self.assertGreater(release.version("1.10.0"), release.version("1.9.99"))
        for invalid in (None, 1, "", "1", "1.2", "1.2.3.4", "01.2.3", "1.00.3", "1.2.03",
                        "v1.2.3", "1.2.3-beta", "1.2.3\n", "-1.0.0", "1.0.65535"):
            with self.subTest(version=invalid), self.assertRaises(RuntimeError):
                release.version(invalid)

    def assets(self):
        files = {
            "macos-arm64": "Snapvik-1.3.0-macos-arm64.zip",
            "windows-x64": "Snapvik-1.3.0-windows-x64.exe",
            "windows-x86": "Snapvik-1.3.0-windows-x86.exe",
        }
        for arch, name in files.items():
            (self.folder / name).write_bytes(arch.encode() + b"\x00\xff")
        return files

    def test_metadata_matches_each_binary(self):
        files = self.assets()
        notes = "Улучшили разметку снимков."
        expected = {}
        for arch, name in files.items():
            data = (self.folder / name).read_bytes()
            expected[arch] = {"name": name, "size": len(data), "sha256": hashlib.sha256(data).hexdigest()}
        self.assertEqual(release.metadata(self.folder, "1.3.0", notes),
                         {"schema": 1, "version": "1.3.0", "notes": notes, "assets": expected})

    def test_metadata_rejects_bad_notes_or_incomplete_files(self):
        files = self.assets()
        release.metadata(self.folder, "1.3.0", "😀" * 2048)
        for notes in ("", "  ", "я" * 4097, "😀" * 2049):
            with self.subTest(length=len(notes)), self.assertRaises(RuntimeError):
                release.metadata(self.folder, "1.3.0", notes)
        binary = self.folder / files["windows-x86"]
        binary.write_bytes(b"")
        with self.assertRaises(RuntimeError):
            release.metadata(self.folder, "1.3.0", "Тест")
        binary.unlink()
        with self.assertRaises((RuntimeError, FileNotFoundError)):
            release.metadata(self.folder, "1.3.0", "Тест")

    def test_bump_updates_only_release_fields_and_scopes_commit(self):
        for path in (release.PLIST, release.PROJECT, release.MANIFEST):
            copy = self.folder / path
            copy.parent.mkdir(parents=True, exist_ok=True)
            copy.write_bytes((ROOT / path).read_bytes())
        paths = {key: self.folder / getattr(release, key) for key in ("PLIST", "PROJECT", "MANIFEST", "README")}
        with patch.multiple(release, **paths), patch.object(release, "git") as git:
            info = plistlib.loads(release.PLIST.read_bytes())
            current = info["CFBundleShortVersionString"]
            major, minor, _ = release.version(current)
            new = f"{major}.{minor + 1}.0"
            history = f"История {current}\n"
            link = f"{release.WEB}/releases/download/v{current}/Snapvik-{current}-windows-x64.exe\n"
            release.README.write_text(history + link)
            release.bump(current, new)
            info["CFBundleShortVersionString"] = new
            info["CFBundleVersion"] = str(int(info["CFBundleVersion"]) + 1)
            self.assertEqual(plistlib.loads(release.PLIST.read_bytes()), info)
            self.assertIn(f"<Version>{new}</Version>", release.PROJECT.read_text())
            self.assertIn(f'version="{new}.0"', release.MANIFEST.read_text())
            self.assertEqual(release.README.read_text(), history + link.replace(current, new))
            changed = list(map(str, paths.values()))
            self.assertEqual(git.call_args_list, [call("add", "--", *changed),
                call("commit", "-m", f"Release Snapvik {new}", "--", *changed)])

    def test_bump_aborts_before_writing_if_manifest_disagrees(self):
        paths = {key: self.folder / key for key in ("PLIST", "PROJECT", "MANIFEST", "README")}
        with patch.multiple(release, **paths), patch.object(release, "git") as git:
            release.PLIST.write_text('<plist><dict><key>CFBundleShortVersionString</key><string>1.3.0</string>'
                                     '<key>CFBundleVersion</key><string>3</string></dict></plist>')
            release.PROJECT.write_text("<Version>1.3.0</Version>")
            release.MANIFEST.write_text('<assemblyIdentity version="1.2.0.0"/>')
            release.README.write_text("Snapvik")
            before = {p: p.read_bytes() for p in paths.values()}
            for new in ("1.2.0", "1.3.0", "1.3.1"):
                with self.subTest(new=new), self.assertRaises(RuntimeError):
                    release.bump("1.3.0", new)
                self.assertEqual(before, {p: p.read_bytes() for p in paths.values()})
            git.assert_not_called()

    @patch("builtins.print")
    def test_distribute_rechecks_draft_before_publishing(self, _print):
        names = list(self.assets().values()) + ["SHA256SUMS.txt", "updates.json"]
        for name in names[-2:]:
            (self.folder / name).write_bytes(b"fixture")
        assets = [{"name": name, "digest": "sha256:" + release.sha(self.folder / name),
                   "size": (self.folder / name).stat().st_size, "state": "uploaded"} for name in names]
        draft = {"tag_name": "v1.3.0", "draft": True, "target_commitish": "abc", "id": 5,
                 "html_url": "offline", "assets": assets}
        for change in ({"digest": "sha256:" + "0" * 64}, {"size": 0}, {"state": "pending"}, None):
            with self.subTest(change=change):
                final = assets[:-1] + ([dict(assets[-1], **change)] if change else [])
                hub = Mock(spec=release.Hub)
                hub.api.side_effect = [[draft], dict(draft, assets=final)]
                with self.assertRaises(RuntimeError):
                    release.distribute(hub, self.folder, "1.3.0", "Тест", "abc", 9, publish=True)
                self.assertEqual(hub.api.call_args_list, [call("/releases?per_page=100"), call("/releases/5")])
                hub.workflow.assert_not_called()


if __name__ == "__main__":
    unittest.main()
