"""Identical default feature math to the supplied main.py (not device band powers)."""
from dataclasses import asdict, dataclass

import numpy as np
from scipy.signal import detrend, filtfilt, iirnotch, welch


@dataclass(frozen=True)
class Analysis:
    sampling_rate: int = 512
    window_seconds: float = 12.0
    hop_seconds: float = 2.0
    notch_hz: float = 60.0
    notch_q: float = 30.0
    welch_seconds: float = 4.0

    @property
    def window_samples(self):
        return round(self.sampling_rate * self.window_seconds)

    @property
    def hop_samples(self):
        return round(self.sampling_rate * self.hop_seconds)

    def validate(self):
        if not (self.sampling_rate > 200 and self.window_seconds >= 4
                and 0 < self.hop_seconds <= self.window_seconds):
            raise ValueError("Invalid analysis settings; bands extend to 100 Hz.")
        if not (0 < self.notch_hz < self.sampling_rate / 2 and self.notch_q > 0
                and 0 < self.welch_seconds <= self.window_seconds):
            raise ValueError("Invalid notch/Welch settings")


BANDS = {
    'slow1': (0.25, 0.5), 'slow2': (0.5, 1), 'slow3': (1, 2),
    'delta': (2, 4), 'theta1': (4, 6), 'theta2': (6, 8),
    'alpha1': (8, 10), 'alpha2': (10, 13), 'low_beta': (13, 20),
    'high_beta': (20, 30), 'gamma': (30, 45),
    'emg1': (45, 55), 'emg2': (65, 100),
}
CLASSES = ['Relax', 'Focus', 'Stroop']


def clean(raw, cfg):
    x = np.nan_to_num(np.asarray(raw, dtype=float))
    x = detrend(x, type='linear')
    b, a = iirnotch(cfg.notch_hz, cfg.notch_q, fs=cfg.sampling_rate)
    return filtfilt(b, a, x)


def features(cleaned, cfg):
    n = min(len(cleaned), round(cfg.welch_seconds * cfg.sampling_rate))
    f, p = welch(cleaned, fs=cfg.sampling_rate, window='hann', nperseg=n,
                 noverlap=n // 2, detrend='constant')
    # Preserve the original sum-of-PSD-bins definition (no extra df factor).
    return np.nan_to_num(np.array([
        np.log10(p[(f >= lo) & (f < hi)].sum() + 1e-12)
        for lo, hi in BANDS.values()
    ]))


def transform_window(raw, cfg):
    x = np.asarray(raw, dtype=float)
    if x.shape != (cfg.window_samples,) or not np.all(np.isfinite(x)):
        raise ValueError("Expected one complete finite raw EEG window")
    return features(clean(x, cfg), cfg)


def specification(cfg):
    return {'analysis': asdict(cfg), 'bands': [[k, *v] for k, v in BANDS.items()],
            'relative_power': False, 'feature_selection': False,
            'balance': False, 'self_training': False,
            'power_definition': 'log10(sum(PSD bins)+1e-12)'}
