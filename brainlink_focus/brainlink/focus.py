"""Two-class Relax/Focus model for the game.

Features: the 25 features of the final Exp 3 main.py (reference/main_exp3_final.py).
Model: StandardScaler + shrinkage LDA, stored as plain numbers in JSON (no pickle, so
it loads under any numpy/scikit-learn version and needs no trust in a binary file).
Calibration: a per-player offset in the scaled feature space, measured from a short
labelled Relax and Focus recording.
"""
from dataclasses import asdict, replace
from datetime import datetime, timezone
import json
from pathlib import Path

import numpy as np
from scipy.signal import welch

from .processing import Analysis, clean

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_MODEL = ROOT / 'models/focus_lda.json'
FORMAT = 'focus-lda-v1'
CLASSES = ['Relax', 'Focus']          # LDA class 0 / class 1; file task numbers 1 / 2
LIVE_HOP_SECONDS = 0.5                # a new result every 0.5 s
TRAIN_HOP_SECONDS = 1.0               # window step for training and calibration
MIN_CALIBRATION_WINDOWS = 5           # per class

BANDS = {
    'slow1': (0.25, 0.5), 'slow2': (0.5, 1), 'slow3': (1, 2),
    'delta': (2, 4), 'theta1': (4, 6), 'theta2': (6, 8),
    'alpha1': (8, 10), 'alpha2': (10, 13), 'low_beta': (13, 20),
    'high_beta': (20, 30), 'gamma': (30, 45),
    'emg1': (45, 55), 'emg2': (65, 100), 'emg3': (100, 150), 'emg4': (150, 200),
}
MAINS_EXCLUDE_HZ = 5.0                # bins within 5 Hz of 60/120/180/240 Hz are skipped
SHAPE_RANGE = (1, 45)
FEATURE_NAMES = [*BANDS, 'log_variance', 'hjorth_mobility', 'hjorth_complexity',
                 'log_kurtosis', 'skewness', 'log_p99_abs', 'log_mad', 'zero_crossing_rate',
                 'spectral_centroid', 'spectral_entropy']


def specification(cfg):
    """Everything that must match between training and live use (the hop does not)."""
    analysis = {k: v for k, v in asdict(cfg).items() if k != 'hop_seconds'}
    return {'analysis': analysis, 'bands': [[k, *v] for k, v in BANDS.items()],
            'mains_exclude_hz': MAINS_EXCLUDE_HZ, 'shape_range': list(SHAPE_RANGE),
            'features': FEATURE_NAMES}


def features(cleaned, cfg):
    """Part 2 of main.py: band powers, time-domain and spectral-shape features."""
    seg = cleaned
    eps = 1e-12
    fs = cfg.sampling_rate
    nperseg = min(len(seg), round(cfg.welch_seconds * fs))
    freqs, psd = welch(seg, fs=fs, window='hann', nperseg=nperseg,
                       noverlap=nperseg // 2, detrend='constant')
    mains = (((freqs + MAINS_EXCLUDE_HZ) % 60.0) < 2 * MAINS_EXCLUDE_HZ) & \
            (freqs >= 60.0 - MAINS_EXCLUDE_HZ)

    def band_power(lo, hi):
        return psd[(freqs >= lo) & (freqs < hi) & ~mains].sum()

    feats = [np.log10(band_power(lo, hi) + eps) for lo, hi in BANDS.values()]

    d1 = np.diff(seg)
    d2 = np.diff(d1)
    var0, var1, var2 = seg.var() + eps, d1.var() + eps, d2.var() + eps
    mobility = np.sqrt(var1 / var0)
    complexity = np.sqrt(var2 / var1) / mobility
    z = seg / np.sqrt(var0)
    feats += [
        np.log10(var0), np.log10(mobility), np.log10(complexity),
        np.log10(np.mean(z ** 4)), np.mean(z ** 3),
        np.log10(np.percentile(np.abs(seg), 99) + eps),
        np.log10(1.4826 * np.median(np.abs(seg)) + eps),
        np.mean(np.signbit(seg[:-1]) != np.signbit(seg[1:])),
    ]

    in_range = (freqs >= SHAPE_RANGE[0]) & (freqs < SHAPE_RANGE[1])
    p_norm = psd[in_range] / (psd[in_range].sum() + eps)
    feats += [np.sum(freqs[in_range] * p_norm),
              -np.sum(p_norm * np.log(p_norm + eps)) / np.log(in_range.sum())]
    return np.nan_to_num(np.array(feats, dtype=float))


def transform_window(raw, cfg):
    x = np.asarray(raw, dtype=float)
    if x.shape != (cfg.window_samples,) or not np.all(np.isfinite(x)):
        raise ValueError("Expected one complete finite raw EEG window")
    return features(clean(x, cfg), cfg)


def window_features(raw, cfg, hop_seconds=TRAIN_HOP_SECONDS):
    """Features of every complete window in one continuous recording (may be empty)."""
    raw = np.asarray(raw, dtype=float)
    hop = round(hop_seconds * cfg.sampling_rate)
    rows = [transform_window(raw[i:i + cfg.window_samples], cfg)
            for i in range(0, len(raw) - cfg.window_samples + 1, hop)]
    return np.array(rows).reshape(-1, len(FEATURE_NAMES))


def expit(z):
    return 1.0 / (1.0 + np.exp(-z))


class FocusModel:
    """StandardScaler + binary LDA as plain numbers. P(Focus) = expit(z . coef + intercept)."""

    def __init__(self, params):
        if params.get('format') != FORMAT or params.get('classes') != CLASSES:
            raise ValueError('Not a Relax/Focus model file')
        cfg = Analysis(**params['specification']['analysis'], hop_seconds=LIVE_HOP_SECONDS)
        cfg.validate()
        if params['specification'] != specification(cfg):
            raise ValueError('Model feature specification differs from this code; retrain with train_focus.py')
        self.cfg = cfg
        self.mean = np.asarray(params['scaler_mean'], dtype=float)
        self.scale = np.asarray(params['scaler_scale'], dtype=float)
        self.coef = np.asarray(params['coef'], dtype=float)
        self.intercept = float(params['intercept'])
        if not (self.mean.shape == self.scale.shape == self.coef.shape == (len(FEATURE_NAMES),)):
            raise ValueError('Model requires a different number of features')
        self.meta = params

    @classmethod
    def load(cls, path=DEFAULT_MODEL):
        return cls(json.loads(Path(path).read_text(encoding='utf-8')))

    @classmethod
    def from_sklearn(cls, scaler, lda, cfg, **meta):
        params = {'format': FORMAT, 'classes': CLASSES, 'specification': specification(cfg),
                  'scaler_mean': scaler.mean_.tolist(), 'scaler_scale': scaler.scale_.tolist(),
                  'coef': lda.coef_[0].tolist(), 'intercept': float(lda.intercept_[0]), **meta}
        return cls(params)

    def save(self, path):
        Path(path).write_text(json.dumps(self.meta, indent=2, ensure_ascii=False), encoding='utf-8')

    def scaled(self, feats):
        return (np.asarray(feats, dtype=float) - self.mean) / self.scale

    def focus_probability(self, scaled_feats):
        return expit(np.asarray(scaled_feats) @ self.coef + self.intercept)


def calibration_offset(model, relax_feats, focus_feats):
    """Midpoint of the player's own class means, in scaled feature space. Subtracting it
    moves the player onto the training population's average signal level."""
    return (model.scaled(relax_feats).mean(axis=0) + model.scaled(focus_feats).mean(axis=0)) / 2


class FocusPredictor:
    """Shared part of the binary and continuous predictors (see focus_binary.py,
    focus_continuous.py). Plugs into brainlink.engine.Engine."""
    classes = CLASSES
    extra_columns = ()

    def __init__(self, model_path=DEFAULT_MODEL, calibration=None, hop_seconds=LIVE_HOP_SECONDS):
        self.model = FocusModel.load(model_path)
        self.cfg = replace(self.model.cfg, hop_seconds=hop_seconds)
        self.cfg.validate()
        self.meta = {'model_file': str(Path(model_path).resolve()),
                     **{k: v for k, v in self.model.meta.items()
                        if k not in ('scaler_mean', 'scaler_scale', 'coef')}}
        self.offset = np.zeros(len(FEATURE_NAMES))
        self.calibration = None
        if calibration:
            self.load_calibration(calibration)

    def focus_probability(self, raw):
        z = self.model.scaled(transform_window(raw, self.cfg)) - self.offset
        return float(self.model.focus_probability(z))

    def calibrate(self, recordings):
        """recordings: {'Relax': [raw arrays], 'Focus': [raw arrays]}, each array one
        continuous stretch of clean signal in model units. Returns a summary dict."""
        feats = {}
        for label in CLASSES:
            chunks = [c for c in recordings.get(label, []) if len(c) >= self.cfg.window_samples]
            feats[label] = (np.vstack([window_features(c, self.cfg) for c in chunks])
                            if chunks else np.empty((0, len(FEATURE_NAMES))))
            if len(feats[label]) < MIN_CALIBRATION_WINDOWS:
                raise ValueError(f'Calibration [{label}]: only {len(feats[label])} usable windows '
                                 f'(need {MIN_CALIBRATION_WINDOWS}); check the signal and repeat')
        offset = calibration_offset(self.model, feats['Relax'], feats['Focus'])

        def median_focus(f, off):
            return float(np.median(self.model.focus_probability(self.model.scaled(f) - off)))
        none = np.zeros_like(offset)
        after = {k: median_focus(v, offset) for k, v in feats.items()}
        self.offset = offset
        self.calibration = {
            # False when the player's Focus recording did not look more Focus-like than the
            # Relax recording: the offset is still applied, but the game should ask to repeat.
            'separated': after['Focus'] > after['Relax'],
            'format': 'focus-calibration-v1', 'created_utc': datetime.now(timezone.utc).isoformat(),
            'model_created_utc': self.model.meta.get('created_utc'),
            'features': FEATURE_NAMES, 'offset': offset.tolist(),
            'windows': {k: len(v) for k, v in feats.items()},
            'median_focus_probability': {
                'before': {k: median_focus(v, none) for k, v in feats.items()}, 'after': after},
        }
        return self.calibration

    def save_calibration(self, path):
        if self.calibration is None:
            raise ValueError('Nothing to save; run a calibration first')
        path = Path(path)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(self.calibration, indent=2), encoding='utf-8')

    def load_calibration(self, path):
        data = json.loads(Path(path).read_text(encoding='utf-8'))
        if data.get('format') != 'focus-calibration-v1' or data.get('features') != FEATURE_NAMES:
            raise ValueError(f'{path} is not a calibration for this feature set')
        if data.get('model_created_utc') != self.model.meta.get('created_utc'):
            raise ValueError(f'{path} was made with a different model; calibrate again')
        self.offset = np.asarray(data['offset'], dtype=float)
        self.calibration = data
