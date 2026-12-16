from collections import deque
from queue import Empty, Full, Queue
from threading import Event, RLock
import time

import numpy as np

from .blink import BlinkConfig, DeliberateBlinkDetector


class Engine:
    def __init__(self, predictor, recorder, settings, replay=False, on_blink=None, blink_config=None):
        self.predictor, self.recorder = predictor, recorder
        self.cfg, self.settings, self.replay = predictor.cfg, settings, replay
        self.on_blink = on_blink
        if on_blink is not None:
            bcfg = blink_config or BlinkConfig(
                fs=float(self.cfg.sampling_rate),
                bad_signal_min=int(settings['bad_signal_min']),
            )
            self.blink_detector = DeliberateBlinkDetector(bcfg)
        else:
            self.blink_detector = None
        self.lock = RLock()
        self.raw = deque(maxlen=self.cfg.window_samples)
        self.jobs = Queue(maxsize=2)
        self.total = self.since_reset = self.generation = self.skipped = 0
        self.last_raw = self.signal = self.signal_at = self.attention = None
        self.last_unix = None
        self.status = 'warming_up'
        self.error = None
        # live auto port: why the headset is not connected (scanning, not_found, busy, lost);
        # None once it is streaming
        self.searching = None
        self.latest = None
        self.ended = False
        self.cancel = False
        self.capture = None
        self.capture_done = Event()

    def start_capture(self, skip_samples, samples):
        """Copy the next `samples` accepted raw values (after skipping `skip_samples`) for
        calibration. A reset (gap, poor signal) starts a new chunk, so no chunk spans a gap."""
        with self.lock:
            self.capture = {'skip': int(skip_samples), 'left': int(samples),
                            'total': int(samples), 'chunks': {}}
            self.capture_done.clear()

    def capture_progress(self):
        """0..1 for the running capture, None when no capture is running."""
        with self.lock:
            c = self.capture
            return None if c is None else 1 - c['left'] / c['total']

    def stop_capture(self):
        with self.lock:
            c, self.capture = self.capture, None
        return [np.asarray(v) for v in c['chunks'].values()] if c else []

    def _reset(self, reason):
        self.raw.clear()
        self.since_reset = 0
        self.generation += 1
        self.latest = None
        self.status = reason

    def on_eeg(self, data):
        now = time.monotonic()
        signal = int(data.signal)
        attention = int(data.attention)
        with self.lock:
            self.signal, self.signal_at, self.attention = signal, now, attention
            if signal >= self.settings['bad_signal_min']:
                self._reset('poor_signal')
        self.recorder.write('device', {'received_unix': time.time(), 'signal': signal,
                                       'attention': attention})

    def on_raw(self, value, mono=None, unix=None):
        mono = time.monotonic() if mono is None else mono
        unix = time.time() if unix is None else unix
        value = float(value)
        job = None
        blink_event = None
        with self.lock:
            self.total += 1
            self.recorder.write('raw', [self.total, unix, mono, value if np.isfinite(value) else 'invalid'])
            if not np.isfinite(value):
                if self.blink_detector is not None:
                    self.blink_detector.reset()
                self._reset('invalid_sample')
                return
            if self.last_raw is not None and mono - self.last_raw > self.settings['gap_seconds']:
                if self.blink_detector is not None:
                    self.blink_detector.reset()
                self._reset('gap_rewarming')
                self.recorder.write('gap', {'received_unix': unix, 'gap_seconds': mono - self.last_raw})
            self.last_raw, self.last_unix = mono, unix
            if self.blink_detector is not None:
                sig = 0 if self.replay else self.signal
                blink_event = self.blink_detector.process_sample(value, poor_signal=sig, time_s=mono)
            if not self.replay:
                if self.signal is None or mono - self.signal_at > self.settings['signal_timeout_seconds']:
                    self._reset('waiting_for_signal_status')
                    return
                if self.signal >= self.settings['bad_signal_min']:
                    self._reset('poor_signal')
                    return
            self.raw.append((value, mono))
            self.since_reset += 1
            c = self.capture
            if c is not None and c['left'] > 0:
                if c['skip'] > 0:
                    c['skip'] -= 1
                else:
                    c['chunks'].setdefault(self.generation, []).append(value)
                    c['left'] -= 1
                    if c['left'] == 0:
                        self.capture_done.set()
            if len(self.raw) < self.cfg.window_samples:
                self.status = 'warming_up'
            elif (self.since_reset - self.cfg.window_samples) % self.cfg.hop_samples == 0:
                values, stamps = zip(*self.raw)
                duration = stamps[-1] - stamps[0]
                hz = (len(values) - 1) / duration if duration > 0 else 0.0
                job = (self.generation, self.total, unix, np.asarray(values), hz)
        if blink_event is not None and self.on_blink is not None:
            self.on_blink(blink_event)
        if job is not None:
            if self.replay:
                # Backpressure is safe for file replay; live acquisition must never wait for inference.
                while not self.cancel:
                    try:
                        self.jobs.put(job, timeout=0.1)
                        break
                    except Full:
                        continue
            else:
                try:
                    self.jobs.put_nowait(job)
                except Full:
                    try:
                        self.jobs.get_nowait()
                    except Empty:
                        pass
                    self.skipped += 1
                    self.jobs.put_nowait(job)

    def process(self, job):
        generation, index, unix, values, hz = job
        with self.lock:
            if generation != self.generation or self.error:
                return None
            if not self.replay and self._live_block_reason():
                self._reset(self._live_block_reason())
                return None
            if abs(hz / self.cfg.sampling_rate - 1) > self.settings['rate_tolerance']:
                self._reset('sampling_rate_mismatch')
                self.recorder.write('quality', {'received_unix': unix,
                                               'status': self.status, 'estimated_hz': hz})
                return None
        if np.ptp(values) == 0:
            with self.lock:
                self._reset('flat_signal')
            return None
        start = time.perf_counter()
        model_values = values if self.replay else (
            values * self.settings['raw_scale'] + self.settings['raw_offset'])
        # Predictors return (label, probabilities) or (label, probabilities, extra fields)
        label, probabilities, *extra = self.predictor.predict(model_values)
        confidence = probabilities[label]
        state = label if confidence >= self.settings['confidence_threshold'] else 'Uncertain'
        result = {'sample_index': index, 'window_end_unix': unix,
                  'status': 'ok' if state != 'Uncertain' else 'uncertain',
                  'state': state, 'top_class': label, 'confidence': confidence,
                  'probabilities': probabilities, **(extra[0] if extra else {}),
                  'estimated_hz': hz, 'inference_ms': (time.perf_counter() - start) * 1000}
        with self.lock:
            if generation != self.generation or self.error:
                return None
            if not self.replay and self._live_block_reason():
                self._reset(self._live_block_reason())
                return None
            self.latest, self.status = result, result['status']
        self.recorder.write('prediction', result)
        return result

    def _live_block_reason(self):
        now = time.monotonic()
        if self.last_raw is None or now - self.last_raw > self.settings['stale_seconds']:
            return 'stale'
        if self.signal_at is None or now - self.signal_at > self.settings['signal_timeout_seconds']:
            return 'waiting_for_signal_status'
        if self.signal >= self.settings['bad_signal_min']:
            return 'poor_signal'
        return None

    def view(self):
        now = time.monotonic()
        with self.lock:
            status, prediction = self.status, self.latest
            age = None if self.last_raw is None else max(0, now - self.last_raw)
            if self.error:
                status, prediction = 'error', None
            elif self.searching is not None and not self.ended:
                status, prediction = 'searching', None
            elif self.ended:
                status, prediction = 'ended', None
            elif not self.replay and age is not None and age > self.settings['stale_seconds']:
                status, prediction = 'stale', None
            elif not self.replay and (self.signal_at is None or
                                      now - self.signal_at > self.settings['signal_timeout_seconds']):
                status, prediction = 'waiting_for_signal_status', None
            elif prediction and self.last_unix - prediction['window_end_unix'] > self.cfg.hop_seconds * 2:
                status, prediction = 'analysis_delayed', None
            return {'status': status, 'prediction': prediction, 'error': self.error,
                    'searching': self.searching,
                    'mode': 'replay' if self.replay else 'live',
                    'classes': list(getattr(self.predictor, 'classes', ['Relax', 'Focus', 'Stroop'])),
                    'calibration_progress': None if self.capture is None else
                    1 - self.capture['left'] / self.capture['total'],
                    'samples': self.total, 'buffer_samples': len(self.raw),
                    'required_samples': self.cfg.window_samples,
                    'attention': self.attention if status not in
                    ('stale', 'ended', 'error', 'waiting_for_signal_status', 'poor_signal', 'searching') else None,
                    'signal': self.signal, 'last_raw_age_seconds': age,
                    'skipped_analysis_windows': self.skipped,
                    'window_seconds': self.cfg.window_seconds, 'hop_seconds': self.cfg.hop_seconds,
                    'waveform': [v for v, _ in list(self.raw)[-1024::4]]}
