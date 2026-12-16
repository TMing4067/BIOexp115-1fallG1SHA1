"""Deliberate-blink detector, its per-player calibration, and the game bridge's Blink phase,
on synthetic EEG (noise + alpha + natural blinks + hard blinks clipped at the ADC limit)."""
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import time
import unittest

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from brainlink import blink as B  # noqa: E402

FS = 512


def bump(n, center_s, sigma_s, amp):
    t = np.arange(n) / FS
    return amp * np.exp(-0.5 * ((t - center_s) / sigma_s) ** 2)


def synth(seconds, natural_every=3.5, hard_at=(), natural_amp=120.0, hard_amp=3000.0, seed=0):
    """Raw device units. Natural blinks: ~120 raw, 60 ms sigma. Hard blinks: 3000 raw,
    120 ms sigma, clipped at -2048/+2047 like the BrainLink ADC."""
    rng = np.random.default_rng(seed)
    n = int(seconds * FS)
    t = np.arange(n) / FS
    x = rng.normal(0, 20, n) + 15 * np.sin(2 * np.pi * 10 * t)
    for c in np.arange(1.7, seconds - 0.5, natural_every):
        x += bump(n, c + rng.uniform(-0.4, 0.4), 0.06, natural_amp)
    for c in hard_at:
        x += bump(n, c, 0.12, hard_amp) - bump(n, c + 0.35, 0.15, 0.25 * hard_amp)
    return np.clip(np.round(x), -2048, 2047)


class DetectorTests(unittest.TestCase):
    def test_default_detector_fires_on_hard_blinks_only(self):
        x = synth(40, hard_at=(10, 20, 30))
        self.assertEqual(B.count_fires([x], B.BlinkConfig(), 550), 3)
        self.assertEqual(B.count_fires([synth(40)], B.BlinkConfig(), 550), 0)

    def test_one_hard_blink_fires_once_even_at_a_low_threshold(self):
        self.assertEqual(B.count_fires([synth(20, hard_at=(10,))], B.BlinkConfig(), 300), 1)

    def test_calibration_counts_each_hard_blink_once(self):
        x = [synth(15, hard_at=(1.5, 4.0, 6.5, 9.0, 11.5), seed=3)]
        self.assertEqual(B._hard_blink_count(x, B.BlinkConfig(), 150.0), 5)

    def test_set_thresholds_applies_immediately(self):
        det = B.DeliberateBlinkDetector(B.BlinkConfig())
        det.set_thresholds(5000, 10000)
        fired = [det.process_sample(v) for v in synth(15, hard_at=(8,))]
        self.assertFalse(any(fired))
        with self.assertRaises(ValueError):
            det.set_thresholds(0, 1)


class CalibrationTests(unittest.TestCase):
    def test_separates_natural_and_hard_blinks(self):
        natural = [synth(30, seed=1), synth(30, seed=2)]
        hard = [synth(15, hard_at=(1.5, 4.0, 6.5, 9.0, 11.5), seed=3)]
        res = B.calibrate_thresholds(natural, hard, expected=5)
        self.assertEqual(res['result'], 'ok', res)
        self.assertEqual(res['deliberate_found'], 5)
        thr = res['amp_threshold']
        self.assertGreater(thr, res['natural_level'])
        self.assertLess(thr, res['deliberate_level'])
        self.assertEqual(B.count_fires(natural, B.BlinkConfig(), thr), 0)
        self.assertEqual(B.count_fires(hard, B.BlinkConfig(), thr), 5)
        self.assertAlmostEqual(res['ptp_threshold'], thr * 2, delta=0.2)

    def test_fails_without_hard_blinks(self):
        res = B.calibrate_thresholds([synth(60, seed=4)], [synth(12, seed=5)])
        self.assertEqual(res['result'], 'failed')
        self.assertNotIn('amp_threshold', res)

    def test_fails_when_hard_blinks_are_no_bigger_than_natural(self):
        # "hard" blinks the same shape and only 10% bigger than the natural ones
        natural = [synth(60, natural_amp=900, seed=6)]
        hard = [synth(12, natural_every=2.0, natural_amp=990, seed=7)]
        self.assertEqual(B.calibrate_thresholds(natural, hard)['result'], 'failed')

    def test_poor_when_fewer_hard_blinks_than_asked(self):
        res = B.calibrate_thresholds([synth(60, seed=8)], [synth(12, hard_at=(3, 7), seed=9)],
                                     expected=5)
        self.assertEqual(res['result'], 'poor')
        self.assertIn('only 2 of 5', res['reason'])

    def test_too_little_signal(self):
        res = B.calibrate_thresholds([synth(3)], [synth(12, hard_at=(5,))])
        self.assertEqual(res['result'], 'failed')

    def test_threshold_stays_below_the_adc_limit(self):
        res = B.calibrate_thresholds([synth(60, seed=10)],
                                     [synth(12, hard_at=(2, 4, 6, 8, 10), hard_amp=20000, seed=11)])
        self.assertLessEqual(res['amp_threshold'], B.MAX_THRESHOLD)

    def test_save_load_and_path(self):
        res = B.calibrate_thresholds([synth(60, seed=12)],
                                     [synth(12, hard_at=(2, 4, 6, 8, 10), seed=13)])
        with tempfile.TemporaryDirectory() as tmp:
            path = B.calibration_path_for(Path(tmp) / 'players' / 'p1.json')
            self.assertEqual(path.name, 'p1.blink.json')
            B.save_calibration(res, path)
            self.assertEqual(B.load_calibration(path),
                             (res['amp_threshold'], res['ptp_threshold']))
            B.save_calibration({**res, 'result': 'failed'}, path)
            with self.assertRaises(ValueError):
                B.load_calibration(path)


def run_bridge(args, files, timeout=150):
    """Bridge on replayed files; returns (exit code, UDP lines, console output)."""
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.bind(('127.0.0.1', 0))
    sock.settimeout(0.2)
    lines = []
    with tempfile.TemporaryDirectory() as out:
        log = open(Path(out) / 'bridge.log', 'w+b')
        proc = subprocess.Popen(
            [sys.executable, str(ROOT / 'game_bridge.py'), '--replay', *map(str, files),
             '--no-dashboard', '--udp-port', str(sock.getsockname()[1]), '--output', out, *args],
            cwd=ROOT, stdout=log, stderr=subprocess.STDOUT)
        deadline = time.monotonic() + timeout
        try:
            while time.monotonic() < deadline:
                try:
                    data, _ = sock.recvfrom(4096)
                except socket.timeout:
                    if proc.poll() is not None:
                        break
                    continue
                lines += data.decode().splitlines()
                if lines and lines[-1] == 'eeg stopped':
                    break
        finally:
            try:
                proc.wait(timeout=30)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait(timeout=30)
            log.seek(0)
            output = log.read().decode('utf-8', 'replace')
            log.close()
            sock.close()
    return proc.returncode, lines, output


class BridgeBlinkTests(unittest.TestCase):
    """Startup calibration: Relax 3+12 s, Focus 3+12 s, Blink 3+15 s (5 hard blinks), then
    30 s of play with 3 hard blinks. Hard blinks during calibration must not fire darts."""

    PLAY_BLINKS = (55.0, 63.0, 71.0)

    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory()
        tmp = Path(cls.tmp.name)
        hard = (34.5, 37.0, 39.5, 42.0, 44.5) + cls.PLAY_BLINKS
        cls.recording = tmp / 'synthetic.txt'
        np.savetxt(cls.recording, synth(81, hard_at=hard, seed=21), fmt='%d')
        cls.calibration = tmp / 'players' / 'p1.json'
        cls.blink_file = tmp / 'players' / 'p1.blink.json'
        cls.code, cls.lines, cls.output = run_bridge(
            ['--calibrate', '--calibration', str(cls.calibration), '--calibration-seconds', '12',
             '--speed', '4'], [cls.recording])

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def test_blink_phase_is_shown_to_the_game(self):
        self.assertEqual(self.code, 0, self.output)
        phases = {l.split()[2] for l in self.lines if l.startswith('eeg calibrating ')}
        self.assertEqual(phases, {'Relax', 'Focus', 'Blink'}, self.output)

    def test_blink_calibration_is_applied_and_saved(self):
        result = [l for l in self.lines if l.startswith('eeg blink_')]
        self.assertEqual(len(result), 1, self.output)
        self.assertEqual(result[0].split()[1], 'blink_ok', self.output)
        self.assertTrue(self.blink_file.exists(), self.output)
        amp, _ = B.load_calibration(self.blink_file)
        self.assertAlmostEqual(amp, float(result[0].split()[2]), delta=0.01)
        # Right after "eeg calibrated": the game sets its status on that line, so this comes second
        i = self.lines.index(result[0])
        self.assertTrue(self.lines[i - 1].startswith('eeg calibrated '), self.lines[i - 3:i + 1])

    def test_only_play_blinks_reach_the_game(self):
        # The 5 hard blinks of the Blink phase are calibration, not throws
        self.assertEqual(self.lines.count('blink'), len(self.PLAY_BLINKS), self.output)
        self.assertLess(self.lines.index('eeg calibrated ok') if 'eeg calibrated ok' in self.lines
                        else self.lines.index('eeg calibrated poor'), self.lines.index('blink'))

    def test_focus_is_held_after_a_blink(self):
        self.assertIn('[FOCUS] held: deliberate blink inside the analysis window', self.output)

    def test_next_start_loads_the_blink_calibration(self):
        code, lines, output = run_bridge(
            ['--calibration', str(self.calibration), '--speed', '0', '--duration', '5'],
            [self.recording], timeout=60)
        self.assertIn(f'loaded {self.blink_file}', output)
        self.assertFalse([l for l in lines if l.startswith('eeg calibrating')])

    def test_manual_threshold_skips_the_blink_phase(self):
        code, lines, output = run_bridge(
            ['--blink-threshold', '5000', '--speed', '0'], [self.recording], timeout=60)
        self.assertEqual(code, 0, output)
        self.assertIn('set by --blink-threshold', output)
        self.assertNotIn('blink', lines)


if __name__ == '__main__':
    unittest.main()
