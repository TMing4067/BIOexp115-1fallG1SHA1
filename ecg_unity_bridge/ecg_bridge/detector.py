"""Causal, stateful QRS detector for an amplified single-lead ECG.

This is a tunable project detector, not a validated medical algorithm.
All times are derived from sample indices, never packet arrival times.
"""
from collections import deque
from dataclasses import dataclass
import math


@dataclass(frozen=True)
class Beat:
    sample_index: int
    detected_index: int
    amplitude_v: float
    rr_ms: float | None
    bpm: float | None
    snr: float


class Biquad:
    def __init__(self, kind: str, cutoff: float, fs: float):
        w = 2 * math.pi * cutoff / fs
        c, s = math.cos(w), math.sin(w)
        alpha = s / math.sqrt(2)
        a0 = 1 + alpha
        if kind == "highpass":
            b = ((1 + c) / 2, -(1 + c), (1 + c) / 2)
        else:
            b = ((1 - c) / 2, 1 - c, (1 - c) / 2)
        self.b = tuple(v / a0 for v in b)
        self.a = (-2 * c / a0, (1 - alpha) / a0)
        self.z1 = self.z2 = 0.0

    def step(self, x: float) -> float:
        y = self.b[0] * x + self.z1
        self.z1 = self.b[1] * x - self.a[0] * y + self.z2
        self.z2 = self.b[2] * x - self.a[1] * y
        return y


def percentile(values, fraction):
    ordered = sorted(values)
    return ordered[min(len(ordered) - 1, int((len(ordered) - 1) * fraction))]


class QRSDetector:
    def __init__(self, fs=1000.0, warmup_s=2.0, min_peak_v=0.03,
                 refractory_s=0.28, confirmation_s=0.08,
                 max_rr_s=2.5, max_step_v=0.8,
                 rail_min_v=None, rail_max_v=None):
        parameters = (fs, warmup_s, min_peak_v, refractory_s, confirmation_s,
                      max_rr_s, max_step_v)
        if not all(math.isfinite(v) for v in parameters):
            raise ValueError("偵測器設定必須為有限數值")
        if any(v is not None and not math.isfinite(v) for v in (rail_min_v, rail_max_v)):
            raise ValueError("rail 電壓必須為有限數值或 null")
        if not 250 <= fs <= 5000:
            raise ValueError("sample_rate_hz 必須在 250～5000 Hz")
        if not 1 <= warmup_s <= 10:
            raise ValueError("warmup_s 必須在 1～10 秒")
        if min_peak_v <= 0 or not 0.2 <= refractory_s <= 1:
            raise ValueError("min_peak_v 必須 > 0；refractory_s 必須在 0.2～1 秒")
        if not 0.04 <= confirmation_s <= 0.15 or confirmation_s >= refractory_s:
            raise ValueError("confirmation_s 必須在 0.04～0.15 秒，且小於 refractory_s")
        if max_rr_s <= refractory_s or max_step_v <= 0:
            raise ValueError("max_rr_s 必須大於 refractory_s，max_step_v 必須 > 0")
        if rail_min_v is not None and rail_max_v is not None and rail_min_v >= rail_max_v:
            raise ValueError("rail_min_v 必須小於 rail_max_v")
        self.fs, self.warmup_s, self.min_peak_v = fs, warmup_s, min_peak_v
        self.refractory_s, self.confirmation_s = refractory_s, confirmation_s
        self.max_rr_s, self.max_step_v = max_rr_s, max_step_v
        self.rail_min_v, self.rail_max_v = rail_min_v, rail_max_v
        self.reset()

    def reset(self, reason="warmup"):
        self.hp = Biquad("highpass", 5, self.fs)
        self.lp = Biquad("lowpass", 25, self.fs)
        self.envelope = 0.0
        self.baseline = self.previous = None
        self.history = deque(maxlen=int(self.fs * 0.3) + 2)
        self.warm = []
        self.count = 0
        self.signal = self.noise = 0.0
        self.candidate = None
        self.last_r = None
        self.status = reason
        self.last_amplitude = 0.0

    @property
    def threshold(self):
        return max(self.min_peak_v * 0.2,
                   self.noise + 0.30 * max(0, self.signal - self.noise))

    def step(self, index: int, value: float) -> Beat | None:
        if (not math.isfinite(value)
                or (self.rail_min_v is not None and value <= self.rail_min_v)
                or (self.rail_max_v is not None and value >= self.rail_max_v)):
            self.reset("invalid_or_clipped")
            return None
        if self.previous is not None and abs(value - self.previous) > self.max_step_v:
            self.reset("voltage_step")
        self.previous = value
        if self.baseline is None:
            self.baseline = value
        self.baseline += (1 - math.exp(-2 * math.pi * 0.5 / self.fs)) * (value - self.baseline)
        centered = value - self.baseline
        filtered = self.lp.step(self.hp.step(centered))
        self.envelope += (1 - math.exp(-1 / (0.015 * self.fs))) * (abs(filtered) - self.envelope)
        self.history.append((index, centered))
        self.count += 1
        if self.count <= int(self.warmup_s * self.fs):
            self.warm.append(self.envelope)
            if self.count == int(self.warmup_s * self.fs):
                self.noise = percentile(self.warm, 0.50)
                self.signal = max(percentile(self.warm, 0.99), self.min_peak_v * 0.5)
                self.warm.clear()
                self.status = "waiting_for_beat"
            return None

        if self.last_r is not None and (index - self.last_r) / self.fs > self.max_rr_s:
            self.last_r = None
            self.status = "no_recent_beat"
        if self.last_r is None:
            # Recover sensitivity after a real amplitude reduction, without ever
            # going below the configured minimum amplitude / SNR requirements.
            self.signal = max(self.min_peak_v * 0.5,
                              self.signal * math.exp(-1 / (2 * self.fs)))
        if self.candidate is not None:
            start, peak = self.candidate
            peak = max(peak, self.envelope)
            self.candidate = (start, peak)
            if index - start < round(self.confirmation_s * self.fs):
                return None
            self.candidate = None
            # A sustained envelope is more consistent with interference/motion.
            if self.envelope > 0.75 * peak:
                self.noise = 0.9 * self.noise + 0.1 * peak
                self.status = "interference"
                return None
            left = start - round(0.045 * self.fs)
            r, amplitude = max((p for p in self.history if p[0] >= left),
                               key=lambda p: abs(p[1]))
            snr = peak / max(self.noise, self.min_peak_v * 0.01, 1e-12)
            if abs(amplitude) < self.min_peak_v or snr < 3.0:
                self.noise = 0.9 * self.noise + 0.1 * peak
                return None
            if self.last_r is not None and r - self.last_r < self.refractory_s * self.fs:
                return None
            rr = None if self.last_r is None else 1000 * (r - self.last_r) / self.fs
            self.last_r = r
            self.signal = 0.875 * self.signal + 0.125 * peak
            self.last_amplitude = abs(amplitude)
            self.status = "tracking"
            return Beat(r, index, amplitude, rr, None if rr is None else 60000 / rr, snr)

        if self.last_r is not None and index - self.last_r < self.refractory_s * self.fs:
            return None
        if self.envelope > self.threshold:
            self.candidate = (index, self.envelope)
        else:
            self.noise = 0.999 * self.noise + 0.001 * self.envelope
        return None
