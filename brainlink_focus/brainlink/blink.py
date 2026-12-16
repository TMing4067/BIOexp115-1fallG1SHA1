"""Real-time causal deliberate-blink detector for 512 Hz BrainLink raw EEG, and its
per-player calibration.

Detector: 0.5-10 Hz band-pass (causal), then a blink fires when |band-pass| stays at or
above amp_threshold for min_duration_ms AND the band-pass peak-to-peak over the last
window_sec reaches ptp_threshold. After a fire nothing fires for cooldown_sec (1.5 s: in the
recordings, about a quarter of the fires at 550 came exactly one 1.0 s cooldown after the
previous one, as the second half of one hard blink - e.g. the eyes opening after a squeeze -
can still be above the threshold).

Defaults (550 / 1100) come from an early recording:
  - Normal blink (0.5-10 Hz bandpass): |bp| <= ~101, 0.6s peak-to-peak <= ~177
  - Deliberate blink (0.5-10 Hz bandpass): trough <= -1900, 0.6s peak-to-peak >= 2916
Later recordings (outputs/, Nov-Dec 2026) show natural blinks up to a few hundred and
hard blinks that reach the BrainLink ADC limit (raw -2048/+2047), so the threshold is
best set per player with calibrate_thresholds() below.

Deliberate blinks briefly cause BrainLink poor_signal=51 (ADC rail), so only
poor_signal >= 200 (headset off / lost contact) pauses detection.
"""
from __future__ import annotations

from collections import deque
from dataclasses import dataclass
from datetime import datetime, timezone
import json
import math
from pathlib import Path

from scipy.signal import butter, sosfilt_zi

CALIBRATION_FORMAT = 'blink-calibration-v1'
# Calibrated thresholds are kept inside this range: below it ordinary EEG noise fires,
# above it a hard blink that saturates the ADC (raw +-2048) can no longer reach it.
MIN_THRESHOLD = 150.0
MAX_THRESHOLD = 1800.0
# Margin (weakest deliberate / strongest natural, as detector thresholds) for 'ok'.
GOOD_MARGIN = 2.0
# Below this margin the calibration is not applied: natural and deliberate overlap.
MIN_MARGIN = 1.25
# The threshold never goes below this share of the weakest hard blink (see below).
HARD_SHARE = 0.5


@dataclass
class BlinkConfig:
    fs: float = 512.0
    lowcut_hz: float = 0.5
    highcut_hz: float = 10.0
    filter_order: int = 2
    amp_threshold: float = 550.0
    ptp_threshold: float = 1100.0
    min_duration_ms: float = 50.0
    window_sec: float = 0.60
    cooldown_sec: float = 1.50
    warmup_sec: float = 1.00
    bad_signal_min: int = 200

    @property
    def ptp_factor(self):
        return self.ptp_threshold / self.amp_threshold


@dataclass
class BlinkEvent:
    sample_index: int
    time_s: float
    bp_value: float
    window_ptp: float
    window_min: float
    window_max: float


class DeliberateBlinkDetector:
    """Fast sample-by-sample causal deliberate-blink detector (Direct Form II Transposed SOS)."""

    def __init__(self, cfg: BlinkConfig | None = None):
        self.cfg = cfg or BlinkConfig()
        sos = butter(
            self.cfg.filter_order,
            [self.cfg.lowcut_hz / (self.cfg.fs / 2.0), self.cfg.highcut_hz / (self.cfg.fs / 2.0)],
            btype='band',
            output='sos',
        )
        # Store as plain Python floats for minimal per-sample overhead at 512 Hz
        self._sos = [tuple(float(c) for c in row) for row in sos]
        zi = sosfilt_zi(sos)
        self._zi_template = [(float(row[0]), float(row[1])) for row in zi]
        self.reset()

    def set_thresholds(self, amp_threshold: float, ptp_threshold: float):
        """Change the thresholds while running (e.g. after a calibration). The filter
        state is kept, so detection continues without a new warm-up."""
        if not (amp_threshold > 0 and ptp_threshold > 0):
            raise ValueError('blink thresholds must be > 0')
        self.cfg.amp_threshold = float(amp_threshold)
        self.cfg.ptp_threshold = float(ptp_threshold)

    def reset(self):
        self._z = None
        self._win_n = max(16, int(round(self.cfg.window_sec * self.cfg.fs)))
        self._min_dur_n = max(1, int(round(self.cfg.min_duration_ms / 1000.0 * self.cfg.fs)))
        self._cooldown_n = max(1, int(round(self.cfg.cooldown_sec * self.cfg.fs)))
        self._warmup_n = max(1, int(round(self.cfg.warmup_sec * self.cfg.fs)))
        self._bp_win: deque[float] = deque(maxlen=self._win_n)
        self._sample_idx = 0
        self._above_run = 0
        self._last_fire_idx = -self._cooldown_n
        self.last_bp = 0.0

    def _filter_sample(self, x: float) -> float:
        if self._z is None:
            self._z = [[z0 * x, z1 * x] for z0, z1 in self._zi_template]
        y = x
        for (b0, b1, b2, _a0, a1, a2), st in zip(self._sos, self._z):
            out = b0 * y + st[0]
            st[0] = b1 * y - a1 * out + st[1]
            st[1] = b2 * y - a2 * out
            y = out
        return y

    def process_sample(
        self,
        raw_value: float,
        poor_signal: int | None = 0,
        time_s: float | None = None,
    ) -> BlinkEvent | None:
        v = self._filter_sample(float(raw_value))
        self._sample_idx += 1
        self._bp_win.append(v)
        self.last_bp = v

        sig_bad = poor_signal is not None and poor_signal >= self.cfg.bad_signal_min
        if sig_bad or self._sample_idx < self._warmup_n:
            self._above_run = 0
            return None

        if abs(v) >= self.cfg.amp_threshold:
            self._above_run += 1
        else:
            self._above_run = 0

        if (self._sample_idx - self._last_fire_idx) < self._cooldown_n:
            return None

        if self._above_run >= self._min_dur_n and len(self._bp_win) >= self._min_dur_n:
            w_min = min(self._bp_win)
            w_max = max(self._bp_win)
            ptp = w_max - w_min
            if ptp >= self.cfg.ptp_threshold:
                self._last_fire_idx = self._sample_idx
                self._above_run = 0
                return BlinkEvent(
                    sample_index=self._sample_idx,
                    time_s=self._sample_idx / self.cfg.fs if time_s is None else float(time_s),
                    bp_value=v,
                    window_ptp=ptp,
                    window_min=w_min,
                    window_max=w_max,
                )
        return None


# ---------------------------------------------------------------- calibration

def count_fires(chunks, cfg: BlinkConfig, amp_threshold: float) -> int:
    """How many blinks the detector would report on these raw recordings (device units)
    with amp_threshold and ptp = amp_threshold * cfg.ptp_factor. Each chunk is a
    separate stretch of clean signal (the detector restarts, as after a gap)."""
    trial = BlinkConfig(**{**cfg.__dict__, 'amp_threshold': amp_threshold,
                           'ptp_threshold': amp_threshold * cfg.ptp_factor})
    det = DeliberateBlinkDetector(trial)
    n = 0
    for chunk in chunks:
        det.reset()
        for v in chunk:
            if det.process_sample(v, 0) is not None:
                n += 1
    return n


def _lowest_silent(chunks, cfg, lo=MIN_THRESHOLD / 4, hi=4096.0, steps=14):
    """Smallest threshold at which nothing fires on `chunks` (bisection on a log scale;
    fires only go down as the threshold goes up)."""
    if count_fires(chunks, cfg, lo) == 0:
        return lo
    for _ in range(steps):
        mid = math.sqrt(lo * hi)
        if count_fires(chunks, cfg, mid) == 0:
            hi = mid
        else:
            lo = mid
    return hi


def _highest_with(chunks, cfg, n, lo, hi=4096.0, steps=14):
    """Largest threshold at which at least n blinks still fire on `chunks`."""
    if count_fires(chunks, cfg, hi) >= n:
        return hi
    for _ in range(steps):
        mid = math.sqrt(lo * hi)
        if count_fires(chunks, cfg, mid) >= n:
            lo = mid
        else:
            hi = mid
    return lo


def _hard_blink_count(chunks, cfg, natural_level, points=24):
    """Number of hard blinks in `chunks`: the fire count that holds over the widest range of
    thresholds above the natural level. A real hard blink fires over a wide range; a second
    fire from the same blink (its rebound) only at the lowest thresholds."""
    lo, hi = natural_level * MIN_MARGIN, 4096.0
    if lo >= hi:
        return 0
    counts = [count_fires(chunks, cfg, lo * (hi / lo) ** (i / (points - 1)))
              for i in range(points)]
    runs = {}
    for c in counts:
        if c > 0:
            runs[c] = runs.get(c, 0) + 1
    return max(runs, key=lambda c: (runs[c], c)) if runs else 0


def calibrate_thresholds(natural_chunks, deliberate_chunks, cfg: BlinkConfig | None = None,
                         expected=5):
    """Per-player threshold from two recordings, in raw device units:

    natural_chunks:    eyes open, blinking normally (the Relax and Focus calibration phases)
    deliberate_chunks: the player blinked hard `expected` times

    Runs the real detector on both. `natural_level` is the lowest threshold at which no
    natural blink fires; `deliberate_level` is the highest at which the hard blinks still
    all fire (as many as fire just above natural_level). The new threshold is their
    geometric mean, so both sides keep the same relative margin.

    Returns a dict; result 'ok' (margin >= GOOD_MARGIN), 'poor' (applied, but small
    margin) or 'failed' (not applied: see 'reason')."""
    cfg = cfg or BlinkConfig()
    natural = [list(map(float, c)) for c in natural_chunks if len(c)]
    deliberate = [list(map(float, c)) for c in deliberate_chunks if len(c)]
    seconds = lambda cs: sum(map(len, cs)) / cfg.fs
    out = {'format': CALIBRATION_FORMAT,
           'created_utc': datetime.now(timezone.utc).isoformat(),
           'expected_blinks': int(expected),
           'natural_seconds': round(seconds(natural), 1),
           'deliberate_seconds': round(seconds(deliberate), 1),
           'ptp_factor': cfg.ptp_factor, 'fs': cfg.fs}
    if seconds(natural) < 5 or seconds(deliberate) < 3:
        return {**out, 'result': 'failed', 'reason': 'too little clean signal'}

    natural_level = max(_lowest_silent(natural, cfg), MIN_THRESHOLD)
    found = _hard_blink_count(deliberate, cfg, natural_level)
    out.update(natural_level=round(natural_level, 1), deliberate_found=found)
    if found == 0:
        return {**out, 'result': 'failed',
                'reason': 'no blink in the deliberate phase was stronger than the natural ones'}
    # A few extra fires (a natural blink between hard ones) are fine; take the weakest
    # of the hard blinks the player was asked for.
    n = min(found, expected)
    deliberate_level = _highest_with(deliberate, cfg, n, natural_level)
    margin = deliberate_level / natural_level
    # Geometric mean; with a wide margin (>= 4) sit at half the weakest hard blink instead,
    # further from mid-size artifacts (eyebrow raise, frowning, head movement) that the
    # calibration does not record but that show up in play.
    threshold = max(math.sqrt(natural_level * deliberate_level), deliberate_level * HARD_SHARE)
    threshold = min(max(threshold, MIN_THRESHOLD), MAX_THRESHOLD)
    out.update(deliberate_level=round(deliberate_level, 1), margin=round(margin, 2),
               amp_threshold=round(threshold, 1),
               ptp_threshold=round(threshold * cfg.ptp_factor, 1))
    if margin < MIN_MARGIN:
        return {**out, 'result': 'failed',
                'reason': 'natural and deliberate blinks are about the same size'}
    if found < expected - 1:
        return {**out, 'result': 'poor',
                'reason': f'only {found} of {expected} hard blinks were found'}
    return {**out, 'result': 'ok' if margin >= GOOD_MARGIN else 'poor',
            **({} if margin >= GOOD_MARGIN else {'reason': 'small margin'})}


def save_calibration(summary, path):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(summary, indent=2), encoding='utf-8')


def load_calibration(path):
    """(amp_threshold, ptp_threshold) from a saved blink calibration."""
    data = json.loads(Path(path).read_text(encoding='utf-8'))
    if data.get('format') != CALIBRATION_FORMAT or data.get('result') not in ('ok', 'poor'):
        raise ValueError(f'{path} is not a usable blink calibration')
    return float(data['amp_threshold']), float(data['ptp_threshold'])


def calibration_path_for(focus_calibration):
    """players/p1.json -> players/p1.blink.json"""
    p = Path(focus_calibration)
    return p.with_name(p.stem + '.blink.json')
