import ast
import csv
import json
from pathlib import Path
from queue import Empty
import tempfile
import unittest

import numpy as np
from scipy.signal import detrend, filtfilt, iirnotch, welch
from sklearn.discriminant_analysis import LinearDiscriminantAnalysis
from sklearn.preprocessing import StandardScaler

from brainlink.acquisition import load_sdk
from brainlink.engine import Engine
from brainlink.focus import (DEFAULT_MODEL, FocusModel, calibration_offset, transform_window,
                             window_features)
from brainlink.processing import Analysis
from brainlink.recording import Recorder
from brainlink.session import Session
from focus_binary import BinaryFocusPredictor
from focus_continuous import ContinuousFocusPredictor

ROOT = Path(__file__).resolve().parents[1]
SETTINGS = json.loads((ROOT / 'config/windows.json').read_text())
DATA = ROOT / 'data/training'


class MemoryRecorder:
    def __init__(self):
        self.events = []

    def write(self, kind, data):
        self.events.append((kind, data))


def feed(engine, raw, start=100):
    results = []
    for i, value in enumerate(raw):
        engine.on_raw(value, start + i / 512, 1000 + i / 512)
        try:
            results.append(engine.process(engine.jobs.get_nowait()))
        except Empty:
            pass
    return results


class FocusTests(unittest.TestCase):
    def test_feature_parity_with_final_main(self):
        tree = ast.parse((ROOT / 'reference/main_exp3_final.py').read_text(encoding='utf-8'))
        selected = [node for node in tree.body if
                    isinstance(node, ast.ClassDef) and node.name == 'Config' or
                    isinstance(node, ast.FunctionDef) and node.name in ('create_segments', 'extract_features')]
        scope = dict(np=np, detrend=detrend, filtfilt=filtfilt, iirnotch=iirnotch, welch=welch)
        exec(compile(ast.Module(body=selected, type_ignores=[]), '<original>', 'exec'), scope)
        cfg = BinaryFocusPredictor().cfg
        for c in (1, 2, 3):
            raw = np.loadtxt(DATA / f'S02/S02_{c}_4.txt')
            original = scope['extract_features'](
                scope['create_segments'](raw, cfg.window_samples, cfg.window_samples - 512))
            np.testing.assert_allclose(window_features(raw, cfg), original, rtol=1e-12, atol=1e-12)

    def test_json_model_matches_sklearn(self):
        rng = np.random.default_rng(0)
        X = rng.normal(size=(200, 25)) * rng.uniform(0.5, 3, 25) + rng.normal(size=25)
        y = (X[:, 0] + rng.normal(size=200) > X[:, 0].mean()).astype(int)
        scaler = StandardScaler().fit(X)
        lda = LinearDiscriminantAnalysis(solver='lsqr', shrinkage='auto').fit(scaler.transform(X), y)
        cfg = Analysis(window_seconds=6.0, hop_seconds=0.5)
        model = FocusModel.from_sklearn(scaler, lda, cfg)
        with tempfile.TemporaryDirectory() as tmp:
            model.save(Path(tmp) / 'm.json')
            loaded = FocusModel.load(Path(tmp) / 'm.json')
        np.testing.assert_allclose(loaded.focus_probability(loaded.scaled(X)),
                                   lda.predict_proba(scaler.transform(X))[:, 1], rtol=1e-10)

    def test_schedule_and_outputs(self):
        e = Engine(ContinuousFocusPredictor(), MemoryRecorder(), SETTINGS, replay=True)
        raw = np.loadtxt(DATA / 'S01/S01_2_1.txt')
        results = feed(e, raw[:3072 + 512])
        self.assertEqual([r['sample_index'] for r in results], [3072, 3328, 3584])
        for r in results:
            self.assertAlmostEqual(r['probabilities']['Relax'] + r['probabilities']['Focus'], 1)
            self.assertEqual(r['focus_level'], r['probabilities']['Focus'])
            self.assertIn(r['state'], ['Relax', 'Focus', 'Uncertain'])
        p = BinaryFocusPredictor()
        self.assertAlmostEqual(p.focus_probability(raw[512:3584]), results[-1]['focus_level'])

    def test_recorder_columns_follow_predictor(self):
        with tempfile.TemporaryDirectory() as tmp:
            r = Recorder(tmp, {'mode': 'replay'}, classes=['Relax', 'Focus'], extra_columns=['focus_level'])
            r.write('prediction', {'sample_index': 1, 'window_end_unix': 2.0, 'status': 'ok',
                                   'state': 'Focus', 'confidence': 0.7, 'focus_level': 0.7,
                                   'probabilities': {'Relax': 0.3, 'Focus': 0.7},
                                   'estimated_hz': 512.0, 'inference_ms': 1.0})
            r.close()
            with (r.path / 'predictions.csv').open(encoding='utf-8') as f:
                rows = list(csv.reader(f))
        self.assertEqual(rows[0][5:8], ['Relax', 'Focus', 'focus_level'])
        self.assertEqual(rows[1][5:8], ['0.3', '0.7', '0.7'])

    def test_capture_skips_settle_and_splits_at_gaps(self):
        e = Engine(BinaryFocusPredictor(), MemoryRecorder(), SETTINGS, replay=True)
        e.start_capture(skip_samples=10, samples=100)
        for i in range(60):
            e.on_raw(i, 100 + i / 512)
        e.on_raw(60, 200)                      # 100 s gap -> engine reset, new chunk
        for i in range(61, 200):
            e.on_raw(i, 200 + (i - 60) / 512)
        self.assertTrue(e.capture_done.is_set())
        chunks = e.stop_capture()
        self.assertEqual([len(c) for c in chunks], [50, 50])
        np.testing.assert_array_equal(chunks[0], np.arange(10, 60))
        np.testing.assert_array_equal(chunks[1], np.arange(60, 110))

    def test_calibration_offset_and_file(self):
        p = BinaryFocusPredictor()
        relax, focus = np.loadtxt(DATA / 'S09/S09_1_1.txt'), np.loadtxt(DATA / 'S09/S09_2_1.txt')
        summary = p.calibrate({'Relax': [relax], 'Focus': [focus]})
        expected = calibration_offset(p.model, window_features(relax, p.cfg), window_features(focus, p.cfg))
        np.testing.assert_allclose(p.offset, expected)
        self.assertEqual(summary['windows'], {'Relax': 15, 'Focus': 15})
        with tempfile.TemporaryDirectory() as tmp:
            p.save_calibration(Path(tmp) / 'player.json')
            q = ContinuousFocusPredictor(calibration=Path(tmp) / 'player.json')
            np.testing.assert_allclose(q.offset, p.offset)
            data = json.loads((Path(tmp) / 'player.json').read_text())
            data['model_created_utc'] = 'another model'
            (Path(tmp) / 'other.json').write_text(json.dumps(data))
            with self.assertRaises(ValueError):
                BinaryFocusPredictor(calibration=Path(tmp) / 'other.json')
        with self.assertRaises(ValueError):
            p.calibrate({'Relax': [relax[:3000]], 'Focus': [focus]})

    def test_session_replay_with_calibration(self):
        results = []
        files = [DATA / f'S09/S09_{c}_{r}.txt' for c, r in ((1, 1), (2, 1), (1, 2), (2, 2))]
        with tempfile.TemporaryDirectory() as tmp:
            session = Session(BinaryFocusPredictor(), replay_files=files, speed=0,
                              output=tmp, http_port=None, on_result=results.append)
            with session:
                session.calibrate_phase('Relax', seconds=15, settle_seconds=1)
                session.calibrate_phase('Focus', seconds=15, settle_seconds=1)
                summary = session.finish_calibration()
                while session.running:
                    session.analysis_done.wait(0.1)
            self.assertIsNone(session.engine.error)
            self.assertEqual(summary['windows'], {'Relax': 10, 'Focus': 10})
            with (session.recorder.path / 'events.jsonl').open(encoding='utf-8') as f:
                events = [json.loads(line) for line in f]
        self.assertEqual([e.get('event') for e in events if e['kind'] == 'calibration'],
                         ['start', 'end', 'start', 'end', 'applied'])
        self.assertGreater(len(results), 100)

    def test_native_packets_to_focus_model(self):
        import platform
        if platform.system() not in ('Darwin', 'Windows'):
            self.skipTest('Native SDK is only bundled for Mac/Windows')
        e = Engine(ContinuousFocusPredictor(), MemoryRecorder(), SETTINGS, replay=True)
        raw = np.loadtxt(DATA / 'S01/S01_2_1.txt')
        clock = [0]
        predictions = []

        def on_raw(value):
            i = clock[0]
            e.on_raw(value, 100 + i / 512, 1000 + i / 512)
            clock[0] += 1
            try:
                predictions.append(e.process(e.jobs.get_nowait()))
            except Empty:
                pass
        parser = load_sdk(ROOT / 'sdk')(e.on_eeg, None, None, None, on_raw)
        for value in raw:
            payload = bytes([0x80, 2]) + int(value).to_bytes(2, 'big', signed=True)
            packet = bytes([0xaa, 0xaa, 4]) + payload + bytes([(~sum(payload)) & 255])
            parser.parse(packet[:2])
            parser.parse(packet[2:])
        self.assertEqual(e.total, len(raw))
        self.assertEqual(predictions[0]['sample_index'], 3072)
        self.assertEqual(len(predictions), (len(raw) - 3072) // 256 + 1)
        direct = BinaryFocusPredictor().focus_probability(raw[-3072 - (len(raw) - 3072) % 256:][:3072])
        self.assertAlmostEqual(predictions[-1]['focus_level'], direct)

    def test_default_model_is_present(self):
        meta = json.loads(DEFAULT_MODEL.read_text(encoding='utf-8'))
        self.assertEqual(meta['classes'], ['Relax', 'Focus'])
        self.assertEqual(len(meta['coef']), 25)


if __name__ == '__main__':
    unittest.main()
