"""Offline contract and failure cases. Never launch the app or read a user profile."""

import json
from pathlib import Path
import re
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import verify


class VerificationTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name).resolve()
        self.run = self.base / 'shell-probe-20261212-120000000-45'
        self.logs = self.run / 'logs'
        self.logs.mkdir(parents=True)
        (self.logs / 'shell-probe-ready.txt').write_text('45')
        (self.run / 'fixtures').mkdir()
        self.output = self.base / 'proof'

    def test_map_matches_native_entry_points(self):
        skill = Path(__file__).resolve().parents[1]
        source = (verify.ROOT / 'src/Momoka.Shell/ShellNavigationProbe.Inspect.cs').read_text('utf-8-sig')
        main = (skill / 'SKILL.md').read_text('utf-8')
        index = (skill / 'features/README.md').read_text('utf-8')
        self.assertIn('name: verify-momoka\n', main)
        self.assertIn('.claude/skills/verify-momoka/SKILL.md', (verify.ROOT / 'CLAUDE.md').read_text('utf-8'))
        self.assertEqual(verify.ARGS, ['--probe-shell', 'inspect', '--screen=-2'])
        for key, (selector, label, prefix) in verify.CASES.items():
            page = (skill / 'features' / f'{key}.md').read_text('utf-8')
            self.assertIn(f'({key}.md)', index)
            self.assertIn(f'AddCheck("{selector}", "{label}"', source)
            self.assertIn(selector, page)
            self.assertIn(f'{prefix}-receipt.json', page)
            for doc in (page, main):
                self.assertIn(f'py -X utf8 .claude/skills/verify-momoka/scripts/verify.py {key}`', doc)
            self.assertEqual(re.findall(r'^## (.*)$', page, re.M), [
                'Sub-features', 'How to get to it (user POV)', 'Driving it with verify.py', 'Gotchas'])

    def test_doctor_refuses_occupied_or_stale_build(self):
        with patch.object(verify, 'EXE', Path(__file__).resolve()):
            for status in (2, 3, 4):
                with patch.object(verify, 'command', side_effect=['0.7.0', subprocess.CalledProcessError(status, 'check')]):
                    with self.assertRaises(RuntimeError):
                        verify.doctor()

    def test_ignore_old_and_reject_ambiguous_directories(self):
        self.assertIsNone(verify.run_dir(self.base, {self.run}, 45))
        self.assertIsNone(verify.run_dir(self.base, set(), 46))
        (self.base / 'shell-probe-20261212-120001000-45').mkdir()
        with self.assertRaises(RuntimeError):
            verify.archive(self.base, set(), self.output, 45)
        self.assertTrue((self.run / 'fixtures').exists())

    def test_bad_pid_leaves_scratch_untouched(self):
        (self.logs / 'shell-probe-ready.txt').write_text('55')
        with self.assertRaises(RuntimeError):
            verify.archive(self.base, set(), self.output, 45)
        self.assertTrue((self.run / 'fixtures').is_dir())

    def test_failed_probe_cleanup_keeps_evidence(self):
        report = self.logs / 'shell-probe.json'
        report.write_text('[]')
        verify.archive(self.base, set(), self.output, 45)
        self.assertFalse((self.run / 'fixtures').exists())
        self.assertTrue(report.exists())
        self.assertEqual(verify.read_json(self.output / 'logs' / report.name), [])
        with self.assertRaises(RuntimeError):
            verify.verify_files(self.output / 'logs', 'music', 45)

    def test_collection_side_effects_and_screens(self):
        rows = []
        for product, route in [('Emby', 'POST /media/emby/Collections/set/Items/Delete'),
                               ('Jellyfin', 'DELETE /media/Collections/set/Items')]:
            rows.append(dict(Product=product, Writes=[route + '?Ids=collection-first'], Reads=2,
                             RemainingMembers=['collection-second'], MediaCount=2, Plays=0))
            for suffix in ('1100-menu', '760-menu', 'denied', 'removed'):
                shot = self.logs / f'collections-{product}-{suffix}-screen.png'
                shot.write_bytes(b'\x89PNG\r\n\x1a\n' + bytes(1100))
        (self.logs / 'collections-receipt.json').write_text(json.dumps(rows))
        (self.logs / 'app-test.log').write_text('主窗口开在第 2 块屏幕（共 2 块，主屏）', encoding='utf-8')
        report = self.logs / 'shell-probe.json'
        good = dict(Name='合集移除与权限', Passed=True)
        for bad in ([good, good], [dict(good, Passed=False)], [dict(good, Name='其他任务')]):
            report.write_text(json.dumps(bad))
            with self.assertRaises(RuntimeError):
                verify.verify_files(self.logs, 'collections', 45)
        report.write_text(json.dumps([good]))
        self.assertEqual(verify.verify_files(self.logs, 'collections', 45), 8)
        shot.write_bytes(b'')
        with self.assertRaises(RuntimeError):
            verify.verify_files(self.logs, 'collections', 45)
        rows[0]['MediaCount'] = 1
        with self.assertRaises(RuntimeError):
            verify.check_receipt('collections', rows)

    def test_music_requires_retry_and_complete_matrix(self):
        rows = []
        for section, kind in [('Albums', 'MusicAlbum'), ('Playlists', 'Playlist'), ('Artists', 'MusicArtist')]:
            for width in (600, 760, 1280):
                for total in (81, 160):
                    retry = section == 'Playlists' and width == 760 and total == 160
                    rows.append(dict(section=section, width=width, total=total, rows=total, retry=retry,
                                     offsetRequests=[0, 80, 80] if retry else [0, 80],
                                     lastId=f'music-paging-{kind}-{total - 1}'))
        verify.check_receipt('music', rows)
        with self.assertRaises(RuntimeError):
            verify.check_receipt('music', rows[:-1])
        next(row for row in rows if row['retry'])['offsetRequests'].pop()
        with self.assertRaises(RuntimeError):
            verify.check_receipt('music', rows)

    def test_extras_reject_stale_playback(self):
        rows = []
        for kind in ('Emby', 'Jellyfin'):
            common = dict(Kind=kind, RealNetwork=0, RealPlayback=0)
            rows.extend(dict(common, Width=w, Options=['幕后制作 · 幕后花絮', '删减片段 · 删减片段'],
                             StartTicks=0, ExactStart=True, ParentPassed=False, QueuePassed=False) for w in (760, 1280))
            rows.append(dict(common, PlaybackCalls=2, EmptyHidden=True, Restored=True, RetryRecovered=True,
                             StaleRejected=True, LateRejected=True))
        verify.check_receipt('extras', rows)
        rows[-1]['LateRejected'] = False
        with self.assertRaises(RuntimeError):
            verify.check_receipt('extras', rows)


if __name__ == '__main__':
    unittest.main()
