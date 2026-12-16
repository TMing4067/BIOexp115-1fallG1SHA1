import ast
import json
from pathlib import Path
from queue import Empty
from types import SimpleNamespace
import tempfile
import time
import unittest

import numpy as np
from scipy.signal import detrend, filtfilt, iirnotch, welch

from brainlink.acquisition import load_sdk, read_samples, sdk_self_test
from brainlink.engine import Engine
from brainlink.processing import Analysis, clean, features, transform_window
from brainlink.recording import Recorder
from brainlink.model import Predictor

ROOT = Path(__file__).resolve().parents[1]
SETTINGS = json.loads((ROOT / 'config/mac.json').read_text())


class MemoryRecorder:
    def __init__(self):
        self.events = []

    def write(self, kind, data):
        self.events.append((kind, data))


class FakePredictor:
    cfg = Analysis()

    def predict(self, raw):
        return 'Focus', {'Relax': 0.1, 'Focus': 0.8, 'Stroop': 0.1}


class PipelineTests(unittest.TestCase):
    def engine(self, replay=True, settings=None):
        return Engine(FakePredictor(), MemoryRecorder(), settings or SETTINGS, replay=replay)

    def feed(self, e, n=6144, start=100, rate=512):
        for i in range(n):
            e.on_raw(np.sin(i / 20), start + i / rate, 1000 + i / rate)

    def test_feature_parity_with_supplied_main(self):
        tree = ast.parse((ROOT / 'reference/main.py').read_text(encoding='utf-8'))
        selected = [node for node in tree.body if
                    isinstance(node, ast.ClassDef) and node.name == 'Config' or
                    isinstance(node, ast.FunctionDef) and node.name in ('create_segments', 'extract_features')]
        scope = dict(np=np, detrend=detrend, filtfilt=filtfilt, iirnotch=iirnotch, welch=welch)
        exec(compile(ast.Module(body=selected, type_ignores=[]), '<original>', 'exec'), scope)
        cfg = Analysis()
        files = [ROOT / f'data/training/S01/S01_{c}_1.txt' for c in (1, 2, 3)]
        for file in files:
            raw = np.loadtxt(file)
            old = scope['create_segments'](raw, cfg.window_samples,
                                           cfg.window_samples - cfg.hop_samples)
            original = scope['extract_features'](old)
            current = np.array([transform_window(raw[i:i + cfg.window_samples], cfg)
                               for i in range(0, len(raw) - cfg.window_samples + 1, cfg.hop_samples)])
            np.testing.assert_allclose(current, original, rtol=1e-12, atol=1e-12)

    def test_window_and_hop(self):
        e = self.engine()
        self.feed(e, 6143)
        self.assertTrue(e.jobs.empty())
        e.on_raw(1, 100 + 6143 / 512, 1000 + 6143 / 512)
        first = e.process(e.jobs.get_nowait())
        self.assertEqual(first['sample_index'], 6144)
        self.assertEqual(first['state'], 'Focus')
        self.assertAlmostEqual(first['estimated_hz'], 512)
        self.feed(e, 1024, start=112)
        second = e.process(e.jobs.get_nowait())
        self.assertEqual(second['sample_index'], 7168)

    def test_gap_invalidates_queued_prediction(self):
        e = self.engine()
        self.feed(e)
        job = e.jobs.get_nowait()
        e.on_raw(1, 114, 1014)
        self.assertIsNone(e.process(job))
        self.assertEqual(len(e.raw), 1)

    def test_wrong_rate_does_not_predict(self):
        e = self.engine()
        self.feed(e, rate=256)
        self.assertIsNone(e.process(e.jobs.get_nowait()))
        self.assertEqual(e.view()['status'], 'sampling_rate_mismatch')

    def test_flat_signal_does_not_predict(self):
        e = self.engine()
        for i in range(6144):
            e.on_raw(42, 100 + i / 512, 1000 + i / 512)
        self.assertIsNone(e.process(e.jobs.get_nowait()))
        self.assertEqual(e.view()['status'], 'flat_signal')

    def test_low_confidence(self):
        e = self.engine(settings={**SETTINGS, 'confidence_threshold': 0.9})
        self.feed(e)
        self.assertEqual(e.process(e.jobs.get_nowait())['state'], 'Uncertain')

    def test_signal_loss_clears_window(self):
        e = self.engine(replay=False)
        e.on_eeg(SimpleNamespace(signal=0, attention=70))
        base = time.monotonic()
        self.feed(e, n=100, start=base)
        self.assertEqual(len(e.raw), 100)
        e.on_eeg(SimpleNamespace(signal=200, attention=0))
        self.assertEqual(e.view()['status'], 'poor_signal')
        self.assertEqual(len(e.raw), 0)
        self.assertIsNone(e.latest)

    def test_stale_result_hidden(self):
        e = self.engine(replay=False)
        e.last_raw = time.monotonic() - 5
        e.latest = {'state': 'Focus'}
        self.assertEqual(e.view()['status'], 'stale')
        self.assertIsNone(e.view()['prediction'])

    def test_recording_roundtrip_and_native_scaling(self):
        with tempfile.TemporaryDirectory() as tmp:
            r = Recorder(tmp, {'mode': 'live', 'settings': {**SETTINGS, 'raw_scale': 0.5, 'raw_offset': 1}})
            for i in range(20):
                r.write('raw', [i, i / 512, i / 512, i])
            r.close()
            np.testing.assert_array_equal(read_samples(r.path / 'raw.csv'), np.arange(20) * 0.5 + 1)

    def test_native_sdk_fragmented_packet(self):
        import platform
        if platform.system() not in ('Darwin', 'Windows'):
            self.skipTest('Native SDK is only bundled for Mac/Windows')
        self.assertEqual(sdk_self_test(ROOT / 'sdk')['sample'], 123)

    def test_native_packets_to_trained_mlp(self):
        import platform
        if platform.system() not in ('Darwin', 'Windows'):
            self.skipTest('Native SDK is only bundled for Mac/Windows')
        e = Engine(Predictor(ROOT / 'models/mlp.joblib'), MemoryRecorder(), SETTINGS, replay=True)
        raw = np.loadtxt(ROOT / 'data/training/S01/S01_2_1.txt')
        clock = [0]
        def on_raw(value):
            i = clock[0]
            e.on_raw(value, 100 + i / 512, 1000 + i / 512)
            clock[0] += 1
        parser = load_sdk(ROOT / 'sdk')(e.on_eeg, None, None, None, on_raw)
        predictions = []
        for value in raw:
            signed = int(value).to_bytes(2, 'big', signed=True)
            payload = bytes([0x80, 2]) + signed
            packet = bytes([0xaa, 0xaa, 4]) + payload + bytes([(~sum(payload)) & 255])
            parser.parse(packet[:2])
            parser.parse(packet[2:])
            try:
                predictions.append(e.process(e.jobs.get_nowait()))
            except Empty:
                pass
        self.assertEqual(e.total, len(raw))
        self.assertEqual([p['sample_index'] for p in predictions], [6144, 7168, 8192, 9216, 10240])
        for p in predictions:
            self.assertAlmostEqual(sum(p['probabilities'].values()), 1)
            self.assertIn(p['state'], ['Relax', 'Focus', 'Stroop', 'Uncertain'])


if __name__ == '__main__':
    unittest.main()
