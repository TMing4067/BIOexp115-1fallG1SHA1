"""Acquisition + analysis in background threads, for a game loop or a command line.

    session = Session(predictor, port='COM5')
    session.start()
    ... every frame: prediction = session.latest()   # None until a valid result exists
    session.stop()
"""
import argparse
import json
import math
from pathlib import Path
import platform
from queue import Empty
import sys
from threading import Event, Thread
import time

from threadpoolctl import threadpool_limits

from .acquisition import live, replay
from .dashboard import serve
from .engine import Engine
from .recording import Recorder

ROOT = Path(__file__).resolve().parents[1]
# Calibration phase for deliberate blinks (game_bridge.py); not a classifier class.
BLINK_LABEL = 'Blink'


def load_settings(config=None, port=None):
    """Platform config file + validation (shared with realtime.py)."""
    config = Path(config) if config else ROOT / 'config' / (
        'windows.json' if platform.system() == 'Windows' else 'mac.json')
    settings = json.loads(config.read_text(encoding='utf-8'))
    if port:
        settings['port'] = port
    for key, value in settings.items():
        if key != 'port' and (not isinstance(value, (int, float)) or not math.isfinite(value)):
            raise ValueError(f'{key} must be a finite number')
    for key in ('baudrate', 'gap_seconds', 'stale_seconds', 'signal_timeout_seconds', 'bad_signal_min'):
        if settings[key] <= 0:
            raise ValueError(f'{key} must be > 0')
    if not (0 <= settings['confidence_threshold'] <= 1 and 0 < settings['rate_tolerance'] < 1):
        raise ValueError('Invalid confidence/rate thresholds')
    if settings['raw_scale'] <= 0:
        raise ValueError('raw_scale must be positive')
    return settings


class Session:
    def __init__(self, predictor, port=None, replay_files=None, speed=1.0, config=None,
                 output=ROOT / 'outputs', http_port=8765, on_result=None,
                 on_blink=None, blink_config=None):
        """predictor: e.g. focus_binary.BinaryFocusPredictor(). replay_files: list of txt/csv
        files to play instead of a live headset. http_port=None disables the dashboard.
        on_result(result) is called from the analysis thread for every new result."""
        self.settings = load_settings(config, port)
        if not replay_files and not self.settings['port']:
            raise ValueError('Use realtime.py --list-ports, then pass a port or edit the platform config')
        if speed < 0:
            raise ValueError('speed must be >= 0')
        self.predictor, self.replay_files, self.speed = predictor, replay_files, speed
        self.http_port, self.on_result = http_port, on_result
        self.recorder = Recorder(output, {
            'mode': 'replay' if replay_files else 'live', 'settings': self.settings,
            'model_metadata': predictor.meta,
            'replay_source': [str(Path(p).resolve()) for p in replay_files] if replay_files else None,
            'raw_csv_units': 'device raw; scale/offset applied only before model input in live mode',
            'timestamp_note': 'live timestamps are host receive times, not device acquisition timestamps',
        }, classes=predictor.classes, extra_columns=getattr(predictor, 'extra_columns', ()))
        self.engine = Engine(predictor, self.recorder, self.settings, replay=bool(replay_files),
                             on_blink=on_blink, blink_config=blink_config)
        if not replay_files and str(self.settings['port']).lower() == 'auto':
            self.engine.searching = 'scanning'      # until live() has found the headset
        self.server = None
        self.stopping, self.source_done, self.analysis_done = Event(), Event(), Event()
        self.threads = []
        self.calibration_data = {}
        self.calibration_label = None

    # ---- lifecycle ----
    def start(self):
        if self.http_port:
            self.server = serve(self.engine, self.http_port)
        for target, name in ((self._acquire, 'acquisition'), (self._analyse, 'analysis')):
            thread = Thread(target=target, name=name, daemon=True)
            thread.start()
            self.threads.append(thread)
        return self

    def _acquire(self):
        try:
            if self.replay_files:
                replay(self.engine, self.stopping, list(self.replay_files), self.speed)
            else:
                live(self.engine, self.stopping, ROOT / 'sdk', self.settings)
        except Exception as exc:
            self._fail(exc)
        finally:
            self.source_done.set()

    def _analyse(self):
        try:
            with threadpool_limits(limits=1):
                while not self.stopping.is_set() and (
                        not self.source_done.is_set() or not self.engine.jobs.empty()):
                    try:
                        result = self.engine.process(self.engine.jobs.get(timeout=0.1))
                    except Empty:
                        result = None
                    if self.recorder.error:
                        raise RuntimeError(f'Recording failed: {self.recorder.error}')
                    if result and self.on_result:
                        self.on_result(result)
        except Exception as exc:
            self._fail(exc)
        finally:
            self.engine.ended = True
            self.analysis_done.set()

    def _fail(self, exc):
        with self.engine.lock:
            self.engine.error = self.engine.error or str(exc)
        try:
            self.recorder.write('error', {'message': str(exc), 'received_unix': time.time()})
        except RuntimeError:
            pass

    @property
    def running(self):
        return not self.analysis_done.is_set()

    def stop(self):
        self.stopping.set()
        self.engine.cancel = True
        for thread in self.threads:
            thread.join(timeout=3)
            if thread.is_alive():
                self.engine.error = self.engine.error or f'{thread.name} did not stop within 3 seconds'
        self.engine.ended = True
        if self.server:
            self.server.shutdown()
            self.server.server_close()
        try:
            self.recorder.write('end', {'received_unix': time.time(), 'samples': self.engine.total,
                                        'error': self.engine.error})
        finally:
            self.recorder.close()

    def __enter__(self):
        return self.start()

    def __exit__(self, *exc):
        self.stop()

    # ---- reading results ----
    def state(self):
        """Full status dict (same as the dashboard's /api/state)."""
        return self.engine.view()

    def latest(self):
        """Newest valid result, or None while warming up, after signal loss or when stale."""
        return self.engine.view()['prediction']

    # ---- calibration (personal offset; see brainlink/focus.py) ----
    def begin_calibration(self, label, seconds=30.0, settle_seconds=3.0):
        """Start recording `seconds` of clean signal for `label` ('Relax' or 'Focus'),
        after skipping the first `settle_seconds`. Non-blocking: poll calibration_progress()."""
        if label not in (*self.predictor.classes, BLINK_LABEL):
            raise ValueError(f'label must be one of {self.predictor.classes} or {BLINK_LABEL}')
        fs = self.predictor.cfg.sampling_rate
        self.engine.start_capture(round(settle_seconds * fs), round(seconds * fs))
        self.calibration_label = label     # after the capture exists: see calibration_progress
        self.recorder.write('calibration', {'phase': label, 'event': 'start',
                                            'sample_index': self.engine.total,
                                            'received_unix': time.time()})

    def calibration_progress(self):
        """0..1 for the current phase; 1.0 once its recording has stopped."""
        progress = self.engine.capture_progress()
        return 1.0 if progress is None else progress

    def calibration_complete(self):
        return self.engine.capture_done.is_set()

    def end_calibration(self):
        """Stop the current phase and keep what was recorded (also if ended early)."""
        chunks = self.engine.stop_capture()
        if not self.engine.replay:
            chunks = [c * self.settings['raw_scale'] + self.settings['raw_offset'] for c in chunks]
        self.calibration_data.setdefault(self.calibration_label, []).extend(chunks)
        self.recorder.write('calibration', {'phase': self.calibration_label, 'event': 'end',
                                            'sample_index': self.engine.total,
                                            'samples': int(sum(len(c) for c in chunks)),
                                            'received_unix': time.time()})
        self.calibration_label = None

    def abort_calibration(self):
        """Discard the running phase and everything recorded so far. The current offset stays."""
        if self.calibrating:
            self.engine.stop_capture()
            self.calibration_label = None
        self.calibration_data = {}
        self.recorder.write('calibration', {'event': 'cancelled', 'sample_index': self.engine.total,
                                            'received_unix': time.time()})

    def device_units(self, label):
        """Recorded chunks of a calibration phase in raw device units (the blink detector's
        units), i.e. without the raw_scale/raw_offset that end_calibration applied."""
        chunks = self.calibration_data.get(label, [])
        if self.engine.replay:
            return list(chunks)
        return [(c - self.settings['raw_offset']) / self.settings['raw_scale'] for c in chunks]

    def finish_calibration(self, save_to=None):
        """Compute and apply the player's offset from the recorded phases."""
        summary = self.predictor.calibrate(self.calibration_data)
        self.calibration_data = {}
        if save_to:
            self.predictor.save_calibration(save_to)
        self.recorder.write('calibration', {'event': 'applied', **summary})
        return summary

    def calibrate_phase(self, label, seconds=30.0, settle_seconds=3.0, timeout=None, tick=None):
        """Blocking version of begin/end_calibration, for command-line use.
        tick(), if given, is called about every 50 ms while waiting."""
        timeout = timeout or 3 * (seconds + settle_seconds) + 10
        self.begin_calibration(label, seconds, settle_seconds)
        deadline = time.monotonic() + timeout
        while not self.calibration_complete():
            if not self.running or self.engine.error:
                # A phase cut short is never used: report the real cause instead
                self.end_calibration()
                raise RuntimeError(self.engine.error or
                                   f'Calibration [{label}]: the signal source ended before the phase was complete')
            if time.monotonic() > deadline:
                self.end_calibration()
                raise RuntimeError(f'Calibration [{label}] timed out: not enough clean signal')
            if tick:
                tick()
            time.sleep(0.05)
        self.end_calibration()

    @property
    def calibrating(self):
        return self.calibration_label is not None


# ---- command line shared by focus_binary.py, focus_continuous.py and game_bridge.py ----

CALIBRATION_INSTRUCTIONS = {
    'Relax': 'keep your eyes open and look at the board, relaxed, as you would when not '
             'concentrating on the game (do not close your eyes)',
    'Focus': 'concentrate on a point on the screen, as when aiming',
    BLINK_LABEL: 'blink HARD (squeeze your eyes shut, then open) about every 2.5 seconds, '
                 'as you will to throw a dart; blink normally otherwise'}


def add_arguments(ap):
    from .focus import DEFAULT_MODEL
    source = ap.add_mutually_exclusive_group(required=True)
    source.add_argument('--port', help='Bluetooth serial port, e.g. COM4, or "auto" to find the headset (see realtime.py --list-ports)')
    source.add_argument('--replay', type=Path, nargs='+', metavar='FILE',
                        help='play recorded .txt rounds or a raw.csv instead of the headset')
    ap.add_argument('--speed', type=float, default=1, help='replay speed; 0 = as fast as possible')
    ap.add_argument('--config', type=Path)
    ap.add_argument('--model', type=Path, default=DEFAULT_MODEL)
    ap.add_argument('--calibration', type=Path, metavar='FILE',
                    help='player calibration file: loaded, or written when --calibrate is given')
    ap.add_argument('--calibrate', action='store_true',
                    help='record Relax then Focus for this player before playing')
    ap.add_argument('--calibration-seconds', type=float, default=30)
    ap.add_argument('--no-dashboard', action='store_true')
    ap.add_argument('--http-port', type=int, default=8765)
    ap.add_argument('--duration', type=float, help='stop after this many seconds')
    ap.add_argument('--output', type=Path, default=ROOT / 'outputs')


def open_session(args, predictor_class, on_result=None, on_blink=None, blink_config=None):
    """Predictor (with the player's calibration file, unless recalibrating) + Session."""
    load = args.calibration if args.calibration and not args.calibrate else None
    missing = load is not None and not Path(load).exists()
    if missing:     # a new player: calibrate later (game menu E); the file is written then
        load = None
    predictor = predictor_class(args.model, calibration=load)
    session = Session(predictor, port=args.port, replay_files=args.replay, speed=args.speed,
                      config=args.config, output=args.output,
                      http_port=None if args.no_dashboard else args.http_port,
                      on_result=on_result, on_blink=on_blink, blink_config=blink_config)
    cfg = predictor.cfg
    print(f'Recording: {session.recorder.path}', flush=True)
    print(f'Model: {cfg.window_seconds:g} s window, new result every {cfg.hop_seconds:g} s. '
          f'Calibration: {"loaded " + str(load) if load else "now" if args.calibrate else "none"}'
          f'{f" ({args.calibration} does not exist yet; it is written when you calibrate)" if missing else ""}. '
          'Ctrl+C to stop.', flush=True)
    return session


def run_calibration(session, args, tick=None):
    """Relax then Focus, applied and optionally saved. Returns the summary dict."""
    for label in session.predictor.classes:
        print(f'\nCalibration [{label}]: {CALIBRATION_INSTRUCTIONS[label]} '
              f'({args.calibration_seconds:g} s, starting in 3 s)...', flush=True)
        session.calibrate_phase(label, args.calibration_seconds, tick=tick)
    summary = session.finish_calibration(save_to=args.calibration)
    report_calibration(summary, args.calibration)
    return summary


def report_calibration(summary, saved_to=None):
    """Console summary of an applied calibration (also used by game_bridge.py)."""
    before, after = (summary['median_focus_probability'][k] for k in ('before', 'after'))
    print(f'Calibration applied ({summary["windows"]} windows). Median P(Focus) '
          f'Relax {before["Relax"]:.2f} -> {after["Relax"]:.2f}, '
          f'Focus {before["Focus"]:.2f} -> {after["Focus"]:.2f}'
          + (f'. Saved to {saved_to}' if saved_to else ''), flush=True)
    if not summary['separated']:
        print('WARNING: the Focus recording did not look more focused than the Relax '
              'recording. Check the headset contact and calibrate again.', flush=True)


class CalibrationCancelled(Exception):
    """Raised by tick() to cancel the startup calibration (--calibrate); run() then
    discards it and continues with the player's previous calibration file, if any."""


class StopRequested(Exception):
    """Raised by tick() to end run() normally (e.g. the game that started the bridge quit)."""


def restore_calibration(session, path):
    """After a cancelled --calibrate: go back to the calibration file it would have replaced."""
    if path and Path(path).exists():
        try:
            session.predictor.load_calibration(path)
            print(f'Calibration cancelled; using the previous calibration {path}', flush=True)
            return
        except (ValueError, OSError) as exc:
            print(f'Calibration cancelled; cannot load {path} ({exc})', flush=True)
    print('Calibration cancelled; running without a calibration', flush=True)


def run(session, args, tick=None, on_calibrated=None, calibrate=None):
    """Start, calibrate if asked, then wait until the source ends, --duration, or Ctrl+C.
    tick() is called about every 50-100 ms throughout; on_calibrated(summary) once.
    tick() may raise CalibrationCancelled during the startup calibration, and StopRequested
    at any time to stop. calibrate(session, args, tick) -> summary replaces run_calibration
    for the startup calibration (game_bridge.py adds the blink phase).
    Returns the process exit code."""
    session.start()
    if session.server:
        print(f'Dashboard: http://127.0.0.1:{session.server.server_port}', flush=True)
    exit_code = 0
    started = time.monotonic()
    try:
        if args.calibrate:
            try:
                summary = (calibrate or run_calibration)(session, args, tick)
                if on_calibrated:
                    on_calibrated(summary)
            except CalibrationCancelled:
                session.abort_calibration()
                restore_calibration(session, args.calibration)
        previous = None
        while session.running:
            if args.duration and time.monotonic() - started >= args.duration:
                break
            status = session.state()['status']
            if status != previous and status not in ('ok', 'uncertain'):
                print(f'Status: {status}', flush=True)
            previous = status
            if tick:
                tick()
            time.sleep(0.1)
        if session.engine.error:
            print(f'ERROR: {session.engine.error}', file=sys.stderr, flush=True)
            exit_code = 1
    except KeyboardInterrupt:
        print('\nStopping...', flush=True)
    except StopRequested as exc:
        print(f'\nStopping: {exc}', flush=True)
    except (ValueError, RuntimeError) as exc:
        print(f'ERROR: {exc}', file=sys.stderr, flush=True)
        exit_code = 1
    finally:
        session.stop()
    return exit_code


def run_cli(predictor_class, describe, description):
    """Command line of focus_binary.py and focus_continuous.py.
    describe(result) -> one console line."""
    ap = argparse.ArgumentParser(description=description)
    add_arguments(ap)
    args = ap.parse_args()
    session = open_session(args, predictor_class, lambda r: print(describe(r), flush=True))
    return run(session, args)
