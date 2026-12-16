"""game_bridge.py end to end: replayed EEG -> classifier -> UDP lines, read by a socket
that stands in for the Unity game."""
from pathlib import Path
import os
import socket
import subprocess
import sys
import tempfile
import time
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
DATA = ROOT / 'data/training/S09'
FILES = [DATA / f'S09_{c}_{r}.txt' for c, r in ((1, 1), (2, 1), (1, 2), (2, 2))]


def after(prefix, n):
    """Condition for run_bridge(replies=...): n lines starting with prefix have arrived."""
    return lambda lines: sum(l.startswith(prefix) for l in lines) >= n


def run_bridge(*extra, speed='8', timeout=120, files=FILES, replies=()):
    """replies: (condition(lines), text) pairs. Like the game, each text is sent back to the
    bridge once, the first time its condition holds; '<sent text>' marks it in lines."""
    replies = list(replies)
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.bind(('127.0.0.1', 0))
    sock.settimeout(0.2)
    port = sock.getsockname()[1]
    lines = []
    with tempfile.TemporaryDirectory() as tmp:
        # Console output goes to a file: an unread pipe would fill up and block the bridge.
        log = open(Path(tmp) / 'bridge.log', 'w+b')
        proc = subprocess.Popen(
            [sys.executable, str(ROOT / 'game_bridge.py'), '--replay', *map(str, files),
             '--speed', speed, '--no-dashboard', '--udp-port', str(port), '--output', tmp, *extra],
            cwd=ROOT, stdout=log, stderr=subprocess.STDOUT)
        deadline = time.monotonic() + timeout
        try:
            while time.monotonic() < deadline:
                try:
                    data, sender = sock.recvfrom(4096)
                except socket.timeout:
                    if proc.poll() is not None:
                        break
                    continue
                lines += data.decode('utf-8').splitlines()
                if replies and replies[0][0](lines):
                    text = replies.pop(0)[1]
                    lines.append(f'<sent {text}>')
                    sock.sendto(text.encode('utf-8'), sender)
                if lines and lines[-1] == 'eeg stopped':
                    break
        finally:
            proc.wait(timeout=30)
            log.seek(0)
            output = log.read().decode('utf-8', 'replace')
            log.close()
            sock.close()
    return proc.returncode, lines, output


class GameBridgeTests(unittest.TestCase):
    def test_continuous_with_calibration(self):
        # Focus calibration only: the Blink phase (tests/test_blink.py) needs a longer replay
        code, lines, output = run_bridge('--calibrate', '--calibration-seconds', '15',
                                         '--no-blink-calibration')
        self.assertEqual(code, 0, output)
        self.assertEqual(lines[-1], 'eeg stopped')
        calibrated = [i for i, l in enumerate(lines) if l.startswith('eeg calibrated')]
        self.assertEqual(len(calibrated), 1, lines)
        self.assertIn(lines[calibrated[0]], ('eeg calibrated ok', 'eeg calibrated poor'))
        calibrating = [l.split() for l in lines if l.startswith('eeg calibrating')]
        self.assertTrue(calibrating)
        for label in ('Relax', 'Focus'):
            progress = [float(t[3]) for t in calibrating if t[2] == label]
            self.assertTrue(progress, label)
            self.assertEqual(progress, sorted(progress))
            self.assertTrue(all(0 <= p <= 1 for p in progress))
        first_cal = next(i for i, l in enumerate(lines) if l.startswith('eeg calibrating'))
        self.assertFalse([l for l in lines[first_cal:calibrated[0]] if l.startswith('focus')],
                         'no focus values may be sent while calibrating')
        focus = [float(l.split()[1]) for l in lines[calibrated[0]:] if l.startswith('focus')]
        self.assertGreater(len(focus), 20)
        self.assertTrue(all(0 <= f <= 1 for f in focus))
        statuses = {l.split()[1] for l in lines if l.startswith('eeg ')}
        self.assertLessEqual(statuses, {'calibrating', 'calibrated', 'warming_up', 'ok', 'uncertain',
                                        'ended', 'stopped'})

    def test_binary_sends_only_zero_or_one(self):
        code, lines, output = run_bridge('--mode', 'binary', speed='0')
        self.assertEqual(code, 0, output)
        focus = {l for l in lines if l.startswith('focus')}
        self.assertTrue(focus)
        self.assertLessEqual(focus, {'focus 0.000', 'focus 1.000'})
        self.assertEqual(lines[-1], 'eeg stopped')

    def test_calibration_requested_from_the_game_menu(self):
        with tempfile.TemporaryDirectory() as tmp:
            # an existing player file is loaded at start and replaced by the new calibration
            player = Path(tmp) / 'p.json'
            old = (ROOT / 'players/p1.json').read_text(encoding='utf-8')
            player.write_text(old, encoding='utf-8')
            code, lines, output = run_bridge('--calibration-seconds', '15', '--calibration', str(player),
                                             '--no-blink-calibration',
                                             replies=[(after('eeg ok', 4), 'calibrate')])
            self.assertEqual(code, 0, output)
            self.assertNotEqual(player.read_text(encoding='utf-8'), old, output)
        self.assertIn('Calibration requested from the game menu', output)
        sent = lines.index('<sent calibrate>')
        self.assertTrue([l for l in lines[:sent] if l.startswith('focus')], 'focus is sent before the request')
        calibrated = [i for i, l in enumerate(lines) if l.startswith('eeg calibrated')]
        self.assertEqual(len(calibrated), 1, lines)
        self.assertIn(lines[calibrated[0]], ('eeg calibrated ok', 'eeg calibrated poor'))
        calibrating = [l.split() for l in lines[sent:calibrated[0]] if l.startswith('eeg calibrating')]
        self.assertEqual({t[2] for t in calibrating}, {'Relax', 'Focus'})
        first_cal = next(i for i, l in enumerate(lines) if l.startswith('eeg calibrating'))
        self.assertGreater(first_cal, sent)
        # A result already being classified when the request arrives may still go out
        late = [l for l in lines[first_cal + 2:calibrated[0]] if l.startswith('focus')]
        self.assertFalse(late, 'no focus values may be sent while calibrating')
        self.assertTrue([l for l in lines[calibrated[0]:] if l.startswith('focus')])
        self.assertEqual(lines[-1], 'eeg stopped')

    def test_menu_calibration_cut_short_is_reported_once_as_failed(self):
        # two 20 s rounds: after warm-up there is not enough left for 2 x (3 + 15) s
        code, lines, output = run_bridge('--calibration-seconds', '15', files=FILES[:2],
                                         replies=[(after('eeg ok', 4), 'calibrate')])
        self.assertEqual(code, 0, output)
        self.assertIn('Calibration failed', output)
        self.assertNotIn('Calibration applied', output)
        self.assertEqual([l for l in lines if l.startswith('eeg calibrated')], ['eeg calibrated failed'])
        self.assertEqual(lines[-1], 'eeg stopped')

    def test_menu_calibration_can_be_cancelled_and_requested_again(self):
        code, lines, output = run_bridge('--calibration-seconds', '15', '--no-blink-calibration',
                                         replies=[
            (after('eeg ok', 4), 'calibrate'),
            (after('eeg calibrating', 3), 'calibrate cancel'),
            (after('eeg ok', 8), 'calibrate')])
        self.assertEqual(code, 0, output)
        self.assertIn('The previous calibration stays in use', output)
        calibrated = [l for l in lines if l.startswith('eeg calibrated')]
        self.assertEqual(calibrated[0], 'eeg calibrated cancelled', lines)
        self.assertIn(calibrated[1:], (['eeg calibrated ok'], ['eeg calibrated poor']))
        cancelled = lines.index('eeg calibrated cancelled')
        again = lines.index('<sent calibrate>', cancelled)
        self.assertTrue([l for l in lines[cancelled:again] if l.startswith('focus')],
                        'focus is sent again after the cancel')
        self.assertEqual(lines[-1], 'eeg stopped')

    def test_startup_calibration_cancel_keeps_the_player_file(self):
        with tempfile.TemporaryDirectory() as tmp:
            player = Path(tmp) / 'p.json'
            old = (ROOT / 'players/p1.json').read_text(encoding='utf-8')
            player.write_text(old, encoding='utf-8')
            code, lines, output = run_bridge('--calibrate', '--calibration-seconds', '15',
                                             '--calibration', str(player),
                                             replies=[(after('eeg calibrating', 3), 'calibrate cancel')])
            self.assertEqual(code, 0, output)
            self.assertEqual(player.read_text(encoding='utf-8'), old)
        self.assertIn('using the previous calibration', output)
        self.assertNotIn('Calibration applied', output)
        self.assertEqual([l for l in lines if l.startswith('eeg calibrated')], ['eeg calibrated cancelled'])
        cancelled = lines.index('eeg calibrated cancelled')
        self.assertTrue([l for l in lines[cancelled:] if l.startswith('focus')])
        self.assertEqual(lines[-1], 'eeg stopped')

    def test_unfinished_calibration_is_reported_as_failed(self):
        # one 20 s round cannot fill a 30 s Relax phase: the source ends mid-phase
        code, lines, output = run_bridge('--calibrate', files=FILES[:1])
        self.assertEqual(code, 1, output)
        self.assertEqual(lines[-2:], ['eeg calibrated failed', 'eeg stopped'])
        self.assertIn('source ended before the phase was complete', output)
        self.assertNotIn('Calibration applied', output)
        self.assertFalse([l for l in lines if l.startswith('focus')])

    def test_source_error_during_calibration_shows_the_real_cause(self):
        code, lines, output = run_bridge('--calibrate', files=[DATA / 'missing_round.txt'], speed='0')
        self.assertEqual(code, 1, output)
        self.assertIn('missing_round.txt', output)
        self.assertNotIn('usable windows', output)
        self.assertEqual(lines[-2:], ['eeg calibrated failed', 'eeg stopped'])

    def test_quit_from_the_game_stops_the_bridge(self):
        code, lines, output = run_bridge(speed='1', timeout=60, replies=[(after('eeg ', 3), 'quit')])
        self.assertEqual(code, 0, output)
        self.assertIn('Stopping: the game closed', output)
        self.assertEqual(lines[-1], 'eeg stopped')
        self.assertFalse([l for l in lines if l.startswith('eeg ended')], 'stopped before the replay ended')

    def test_bridge_stops_when_the_game_process_ends(self):
        game = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(4)'])
        try:
            start = time.monotonic()
            code, lines, output = run_bridge('--parent-pid', str(game.pid), speed='1', timeout=60)
            self.assertEqual(code, 0, output)
            self.assertIn(f'process {game.pid} (the game) has ended', output)
            self.assertLess(time.monotonic() - start, 30)
            self.assertEqual(lines[-1], 'eeg stopped')
        finally:
            game.kill()
            game.wait()

    def test_process_alive(self):
        import game_bridge
        self.assertTrue(game_bridge.process_alive(os.getpid()))
        done = subprocess.Popen([sys.executable, '-c', 'pass'])
        done.wait()
        self.assertFalse(game_bridge.process_alive(done.pid))


class DartsLinkTests(unittest.TestCase):
    def test_bad_host_fails_at_start(self):
        sys.path.insert(0, str(ROOT))
        from bci_udp import DartsLink
        with self.assertRaises(OSError):
            DartsLink('no-such-host.invalid')

    def test_receive_only_accepts_the_game_address(self):
        from bci_udp import DartsLink
        game = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        other = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        game.bind(('127.0.0.1', 0))
        other.bind(('127.0.0.1', 0))
        try:
            link = DartsLink('127.0.0.1', game.getsockname()[1])
            self.assertEqual(link.receive(), [])        # nothing sent yet: socket not bound
            link.eeg('ok')
            _, bridge_addr = game.recvfrom(4096)
            other.sendto(b'calibrate', bridge_addr)
            game.sendto(b'calibrate\n', bridge_addr)
            time.sleep(0.2)
            self.assertEqual(link.receive(), ['calibrate'])
            self.assertEqual(link.receive(), [])
            link.sock.close()
        finally:
            game.close()
            other.close()

    def test_send_errors_do_not_propagate(self):
        from bci_udp import DartsLink

        class BrokenSocket:
            def sendto(self, data, addr):
                raise OSError('network is unreachable')
        link = DartsLink()
        link.sock = BrokenSocket()
        link.focus(0.5)
        link.eeg('ok')
        self.assertIsInstance(link.send_error, OSError)


if __name__ == '__main__':
    unittest.main()
