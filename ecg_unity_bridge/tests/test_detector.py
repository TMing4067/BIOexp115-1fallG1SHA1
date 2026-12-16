import math
import random
import unittest

from ecg_bridge.detector import QRSDetector
from ecg_bridge.sources import synthetic_sample


def detect(fs=1000, bpm=75, polarity=1, seconds=16, amplitude=0.6, noise=0.004):
    detector = QRSDetector(fs=fs)
    rng = random.Random(5)
    beats = []
    for i in range(round(fs * seconds)):
        result = detector.step(i, synthetic_sample(i / fs, bpm, amplitude, noise=noise,
                                                  polarity=polarity, rng=rng))
        if result:
            beats.append(result)
    return detector, beats


class DetectorTests(unittest.TestCase):
    def test_rates_polarities_and_sample_rates(self):
        for fs in (250, 500, 1000):
            for bpm in (45, 75, 120, 180):
                for polarity in (-1, 1):
                    with self.subTest(fs=fs, bpm=bpm, polarity=polarity):
                        _, beats = detect(fs, bpm, polarity)
                        times = [b.sample_index / fs for b in beats if 2.5 <= b.sample_index / fs <= 14.8]
                        truth = [0.5 + k * 60 / bpm for k in range(60)
                                 if 2.5 <= 0.5 + k * 60 / bpm <= 14.8]
                        # Boundaries can shift by one sample. Match interior known peaks.
                        for t in truth:
                            if 2.51 < t < 14.79:
                                self.assertEqual(sum(abs(v - t) < 0.015 for v in times), 1)
                        for t in times:
                            self.assertLess(min(abs(t - v) for v in truth), 0.015)
                        self.assertGreater(len(times), 5)
                        for b in beats[1:]:
                            self.assertAlmostEqual(b.bpm, bpm, delta=max(2.0, bpm * 0.02))
                            self.assertLess((b.detected_index - b.sample_index) / fs, 0.15)

    def test_flatline_and_noise_do_not_trigger(self):
        for mode in ("flat", "noise", "mains"):
            with self.subTest(mode=mode):
                d, rng = QRSDetector(), random.Random(22)
                beats = []
                for i in range(10000):
                    v = 1.65
                    if mode == "noise":
                        v += rng.gauss(0, 0.004)
                    elif mode == "mains":
                        v += 0.05 * math.sin(2 * math.pi * 60 * i / 1000)
                    if d.step(i, v):
                        beats.append(i)
                self.assertEqual(beats, [])

    def test_low_amplitude_not_accepted(self):
        _, beats = detect(amplitude=0.005, noise=0.001)
        self.assertEqual(beats, [])

    def test_warmup_emits_nothing(self):
        _, beats = detect(seconds=2)
        self.assertEqual(beats, [])

    def test_invalid_and_voltage_step_reset(self):
        for bad in (float("nan"), float("inf"), 5.0):
            with self.subTest(bad=bad):
                d, beats = detect(seconds=5)
                self.assertTrue(beats)
                self.assertIsNone(d.step(5000, bad))
                self.assertIsNone(d.last_r)
                for i in range(5001, 6500):
                    self.assertIsNone(d.step(i, 1.65))

    def test_clipping_stops_beats(self):
        d = QRSDetector(rail_min_v=0.02, rail_max_v=3.28)
        for i in range(4000):
            self.assertIsNone(d.step(i, 3.3))
        self.assertEqual(d.status, "invalid_or_clipped")

    def test_dropout_invalidates_rr(self):
        d, beats = detect(seconds=6)
        self.assertTrue(beats[-1].rr_ms)
        # A constant signal for longer than max_rr invalidates the previous R.
        for i in range(6000, 10000):
            d.step(i, 1.65)
        self.assertIsNone(d.last_r)
        recovered = []
        for i in range(10000, 14000):
            b = d.step(i, synthetic_sample(i / 1000))
            if b:
                recovered.append(b)
        self.assertTrue(recovered)
        self.assertIsNone(recovered[0].rr_ms)


if __name__ == "__main__":
    unittest.main()
