"""BrainLink -> Focus/Relax classifier -> Unity BCI Darts (UDP, default 127.0.0.1:5005).

    python game_bridge.py --port COM5 --calibrate --calibration players/p1.json   # first time
    python game_bridge.py --port COM5 --calibration players/p1.json               # later
    python game_bridge.py --replay data/training/S01/S01_2_1.txt                  # no headset
    python game_bridge.py --port auto --wait-for-headset --parent-pid <pid>     # what the game runs

The game starts this bridge by itself when it opens (BCI_Darts EegBridgeLauncher.cs) and switches
the focus channel to "external UDP" once it is connected; run it by hand only with the game's
automatic start turned off (DartsGame.autoStartEeg).

When run by hand, press 8 in the game to switch the focus channel to "external UDP". Lines sent:

    focus <0..1>            every 0.5 s when there is a valid result
                            (continuous: focus_level; binary: 1 = Focus, 0 = Relax,
                            nothing when the result is Uncertain)
    eeg <status> [...]      every 0.25 s, shown in the game (see below)
    blink                   a deliberate (hard) blink: fires the dart (0 toggles the channel)
    eeg calibrated ok|poor|failed|cancelled   once, when a calibration ends
                            (failed = not completed: error, too little clean signal, Ctrl+C;
                            cancelled = Esc in the game, the previous calibration stays in use)
    eeg blink_ok|blink_poor|blink_failed [threshold]   once, right after eeg calibrated, when
                            the calibration had a Blink phase (ok/poor: the new threshold is in
                            use; failed: the previous one stays). The result is in the status word
                            so the game's generic "eeg <status> [number]" parsing keeps it.

Lines received from the game (sent back to the port the bridge sends from):

    calibrate               E on the game's main menu: record Relax then Focus now, apply the
                            new offset and save it to --calibration (if given). Ignored while a
                            calibration is running. If it fails, the previous offset is kept.
    calibrate cancel        Esc while calibrating (also the startup --calibrate): discard it and
                            keep the previous calibration (the --calibration file, if it exists).
    quit                    the game is closing: stop (releases the headset's port)

eeg statuses: searching <scanning|not_found|busy|lost> (--port auto: headset not connected yet;
busy = its port is held by another program), ok, uncertain, warming_up <fraction of the window filled>,
calibrating <Relax|Focus|Blink> <progress 0..1> <signal status>, poor_signal, stale,
waiting_for_signal_status, gap_rewarming, sampling_rate_mismatch, flat_signal,
invalid_sample, analysis_delayed, ended, error, stopped. While the signal is not ok no
focus is sent, so the game keeps the last value and shows the EEG status instead.

Deliberate blinks (brainlink/blink.py): a calibration records Relax, Focus, then Blink
(--blink-count hard blinks in --blink-seconds). Natural blinks from Relax/Focus and the hard
ones from Blink set the player's threshold, saved next to --calibration as <name>.blink.json
and loaded at the next start. --blink-threshold sets it by hand instead (no Blink phase).
A focus window that contains a deliberate blink is not sent (the blink would read as
"focused"); the game keeps the previous value. --no-focus-hold turns that off.
"""
import argparse
import os
from pathlib import Path
import sys
import time

from collections import deque

from bci_udp import DartsLink
from brainlink import blink as blinkcal
from brainlink.blink import BlinkConfig
from brainlink.session import (BLINK_LABEL, CALIBRATION_INSTRUCTIONS, CalibrationCancelled,
                               StopRequested, add_arguments, open_session, report_calibration, run)
import focus_binary
import focus_continuous

STATUS_INTERVAL = 0.25
SETTLE_SECONDS = 3.0            # same as Session.calibrate_phase
MODES = {'continuous': focus_continuous, 'binary': focus_binary}
PARENT_CHECK_INTERVAL = 1.0


def process_alive(pid):
    """True while process `pid` runs (Windows: OpenProcess + WaitForSingleObject; else kill 0)."""
    if os.name == 'nt':
        import ctypes
        kernel32 = ctypes.windll.kernel32
        handle = kernel32.OpenProcess(0x00100000, False, int(pid))      # SYNCHRONIZE
        if not handle:
            return ctypes.GetLastError() == 5       # access denied: it exists
        try:
            return kernel32.WaitForSingleObject(handle, 0) == 0x102     # WAIT_TIMEOUT
        finally:
            kernel32.CloseHandle(handle)
    try:
        os.kill(int(pid), 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


class FocusBridge:
    def __init__(self, link, mode, calibration_seconds=30.0, calibration_file=None, parent_pid=None,
                 blink_calibration=True, blink_file=None, blink_count=5, blink_seconds=15.0,
                 focus_hold=True):
        self.link, self.mode = link, mode
        # Deliberate blinks: Blink calibration phase on/off, where its result is saved,
        # how many hard blinks the player is asked for and in how long.
        self.blink_calibration, self.blink_file = blink_calibration, blink_file
        self.blink_count, self.blink_seconds = blink_count, blink_seconds
        self.focus_hold = focus_hold
        self.blink_times = deque(maxlen=8)     # engine unix time of recent deliberate blinks
        self.held_for = None                   # blink time the last held focus window was for
        self.blink_message = None              # eeg line to send right after "eeg calibrated"
        self.parent_pid, self.last_parent_check = parent_pid, 0.0
        self.calibration_seconds, self.calibration_file = calibration_seconds, calibration_file
        self.session = None
        self.last_status = 0.0
        # True from the start of the Relax phase until the offset is applied, including
        # the moments between phases (session.calibrating only covers a running phase).
        self.calibrating = False
        self.phase, self.phase_progress = 'Relax', 0.0
        # Calibration requested from the game menu: phases still to record, and the
        # deadline of the current one. None when no such calibration is running.
        self.pending_phases = None
        self.phase_deadline = 0.0

    def on_result(self, result):
        """Analysis thread: one new 6 s window was classified."""
        if self.calibrating:
            return          # uncalibrated values would make the focus bar jump during calibration
        blink = self.blink_in_window(result)
        if blink is not None:
            # A hard blink is a huge low-frequency artifact: this window would read as Focus.
            if self.held_for != blink:
                self.held_for = blink
                print('[FOCUS] held: deliberate blink inside the analysis window', flush=True)
            return
        if self.mode == 'continuous':
            value = result['focus_level']
        elif result['state'] == 'Uncertain':
            return
        else:
            value = 1.0 if result['state'] == 'Focus' else 0.0
        self.link.focus(value)
        print(MODES[self.mode].describe(result), flush=True)

    def blink_in_window(self, result):
        """Time of a deliberate blink inside this result's analysis window, else None."""
        if not self.focus_hold:
            return None
        end = result.get('window_end_unix')
        window = self.session.predictor.cfg.window_seconds
        for t in reversed(self.blink_times):
            if end is not None and 0 <= end - t <= window:
                return t
        return None

    def on_blink(self, event):
        """Acquisition thread: deliberate blink detected on raw EEG."""
        if self.calibrating:
            return
        engine = self.session.engine
        self.blink_times.append(engine.last_unix)
        self.link.blink()
        cfg = engine.blink_detector.cfg
        self.session.recorder.write('blink', {
            'received_unix': engine.last_unix, 'sample_index': engine.total,
            'bp': round(event.bp_value, 1), 'ptp': round(event.window_ptp, 1),
            'amp_threshold': cfg.amp_threshold, 'ptp_threshold': cfg.ptp_threshold})
        print(f'[BLINK] bp={event.bp_value:+.0f} ptp={event.window_ptp:.0f} '
              f'(threshold {cfg.amp_threshold:.0f}) -> sent UDP blink', flush=True)

    # ---- deliberate-blink calibration ----
    def phases(self):
        return list(self.session.predictor.classes) + (
            [BLINK_LABEL] if self.blink_calibration else [])

    def phase_seconds(self, label):
        return self.blink_seconds if label == BLINK_LABEL else self.calibration_seconds

    def finish_blink_calibration(self):
        """After the phases are recorded and before finish_calibration (which clears the data):
        new blink threshold from Relax+Focus (natural blinks) and Blink (hard blinks)."""
        session = self.session
        deliberate = session.device_units(BLINK_LABEL)
        natural = session.device_units('Relax') + session.device_units('Focus')
        session.calibration_data.pop(BLINK_LABEL, None)
        if not self.blink_calibration or not deliberate:
            return None
        detector = session.engine.blink_detector
        summary = blinkcal.calibrate_thresholds(natural, deliberate, detector.cfg,
                                                expected=self.blink_count)
        session.recorder.write('blink_calibration', summary)
        if summary['result'] in ('ok', 'poor'):
            detector.set_thresholds(summary['amp_threshold'], summary['ptp_threshold'])
            saved = ''
            if self.blink_file:
                try:
                    blinkcal.save_calibration(summary, self.blink_file)
                    saved = f'. Saved to {self.blink_file}'
                except OSError as exc:
                    saved = f'. NOT saved ({exc})'
            print(f'Blink calibration {summary["result"]}: threshold {summary["amp_threshold"]:.0f} '
                  f'(natural blinks up to {summary["natural_level"]:.0f}, weakest hard blink '
                  f'{summary["deliberate_level"]:.0f}, {summary["deliberate_found"]} found){saved}',
                  flush=True)
            if summary['result'] == 'poor':
                print(f'WARNING: blink calibration is weak ({summary.get("reason")}). '
                      'Blink harder in the Blink phase, or calibrate again.', flush=True)
            self.blink_message = ('blink_' + summary['result'], float(summary['amp_threshold']))
        else:
            print(f'Blink calibration failed ({summary["reason"]}); keeping threshold '
                  f'{detector.cfg.amp_threshold:.0f}.', flush=True)
            self.blink_message = ('blink_failed',)
        return summary

    def startup_calibration(self, session, args, tick=None):
        """--calibrate at start: like session.run_calibration, plus the Blink phase."""
        for label in self.phases():
            seconds = self.phase_seconds(label)
            print(f'\nCalibration [{label}]: {CALIBRATION_INSTRUCTIONS[label]} '
                  f'({seconds:g} s, starting in {SETTLE_SECONDS:g} s)...', flush=True)
            session.calibrate_phase(label, seconds, SETTLE_SECONDS, tick=tick)
        self.finish_blink_calibration()
        summary = session.finish_calibration(save_to=args.calibration)
        report_calibration(summary, args.calibration)
        return summary

    def tick(self):
        """Main thread: handle commands from the game, advance a calibration requested
        from the menu, and send the EEG status a few times per second."""
        for line in self.link.receive():
            words = line.lower().split()
            if words == ['calibrate']:
                self.request_calibration()
            elif words == ['calibrate', 'cancel']:
                self.cancel_calibration()
            elif words == ['quit']:
                raise StopRequested('the game closed')
        now = time.monotonic()
        if self.parent_pid and now - self.last_parent_check >= PARENT_CHECK_INTERVAL:
            self.last_parent_check = now
            if not process_alive(self.parent_pid):
                raise StopRequested(f'process {self.parent_pid} (the game) has ended')
        self.step_calibration()
        if now - self.last_status < STATUS_INTERVAL:
            return
        self.last_status = now
        state = self.session.state()
        if self.calibrating:
            label = self.session.calibration_label
            if label is not None:
                self.phase, self.phase_progress = label, float(self.session.calibration_progress())
            self.link.eeg('calibrating', self.phase, self.phase_progress, state['status'])
        elif state['status'] == 'searching':
            self.link.eeg('searching', state['searching'])
        elif state['status'] == 'warming_up':
            self.link.eeg('warming_up', state['buffer_samples'] / state['required_samples'])
        else:
            self.link.eeg(state['status'])

    def on_calibrated(self, summary):
        self.calibrating = False
        self.link.eeg('calibrated', 'ok' if summary['separated'] else 'poor')
        if self.blink_message:
            # After "calibrated": the game sets its status to "calibrated" on that line, so the
            # blink result must come second, and stay the status until the next one (>= 0.25 s).
            self.link.eeg(*self.blink_message)
            self.blink_message = None
            self.last_status = time.monotonic()

    # ---- calibration requested from the game menu (non-blocking, advanced by tick) ----
    def request_calibration(self):
        if self.calibrating:
            print('Calibration request from the game ignored: a calibration is already running.',
                  flush=True)
            return
        if not self.session.running:
            return
        print('\nCalibration requested from the game menu.', flush=True)
        self.calibrating = True
        self.phase, self.phase_progress = 'Relax', 0.0
        self.session.calibration_data = {}
        self.pending_phases = self.phases()
        self.begin_phase()

    def cancel_calibration(self):
        if not self.calibrating:
            return
        print('\nCalibration cancelled from the game.', flush=True)
        self.calibrating = False
        self.link.eeg('calibrated', 'cancelled')
        if self.pending_phases is None:
            # Startup --calibrate (blocking, this tick runs inside it): run() discards it
            raise CalibrationCancelled()
        self.pending_phases = None
        self.session.abort_calibration()
        print('The previous calibration stays in use.', flush=True)

    def begin_phase(self):
        label = self.pending_phases[0]
        seconds = self.phase_seconds(label)
        print(f'Calibration [{label}]: {CALIBRATION_INSTRUCTIONS[label]} '
              f'({seconds:g} s, starting in {SETTLE_SECONDS:g} s)...', flush=True)
        self.session.begin_calibration(label, seconds, SETTLE_SECONDS)
        # Same limit as Session.calibrate_phase: recording pauses while the signal is bad
        self.phase_deadline = time.monotonic() + 3 * (seconds + SETTLE_SECONDS) + 10

    def step_calibration(self):
        if self.pending_phases is None:
            return
        session = self.session
        try:
            if not session.calibration_complete():
                if not session.running or session.engine.error:
                    raise RuntimeError(session.engine.error or
                                       'the signal source ended before the phase was complete')
                if time.monotonic() > self.phase_deadline:
                    raise RuntimeError(f'Calibration [{self.pending_phases[0]}] timed out: '
                                       'not enough clean signal')
                return
            session.end_calibration()
            self.pending_phases.pop(0)
            if self.pending_phases:
                self.begin_phase()
                return
            self.pending_phases = None
            self.finish_blink_calibration()
            summary = session.finish_calibration(save_to=self.calibration_file)
        except (ValueError, RuntimeError, OSError) as exc:
            if session.calibrating:
                session.end_calibration()
            session.calibration_data = {}
            self.pending_phases = None
            self.calibrating = False
            self.blink_message = None
            print(f'Calibration failed: {exc}', flush=True)
            self.link.eeg('calibrated', 'failed')
            return
        report_calibration(summary, self.calibration_file)
        self.on_calibrated(summary)


def blink_settings(args, blink_file):
    """BlinkConfig from --blink-threshold, else the saved blink calibration, else the default.
    Returns (config, where the threshold came from)."""
    factor = args.blink_ptp_factor
    if args.blink_threshold is not None:
        amp, source = args.blink_threshold, 'set by --blink-threshold'
    elif blink_file and Path(blink_file).exists():   # a new calibration replaces it
        try:
            amp, _ = blinkcal.load_calibration(blink_file)
            source = f'loaded {blink_file}'
        except (ValueError, KeyError, OSError) as exc:
            amp, source = BlinkConfig.amp_threshold, f'default (cannot load {blink_file}: {exc})'
    else:
        amp, source = BlinkConfig.amp_threshold, 'default; calibrate to set it for this player'
    return BlinkConfig(amp_threshold=amp, ptp_threshold=amp * factor,
                       cooldown_sec=args.blink_cooldown), source


def main():
    ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    add_arguments(ap)
    ap.add_argument('--mode', choices=MODES, default='continuous',
                    help='continuous: send focus_level 0..1; binary: send 1 (Focus) or 0 (Relax)')
    ap.add_argument('--udp-host', default='127.0.0.1')
    ap.add_argument('--udp-port', type=int, default=5005)
    ap.add_argument('--wait-for-headset', action='store_true',
                    help='with --port auto: keep searching until the headset is found, and search '
                         'again when the connection is lost (instead of stopping with an error)')
    ap.add_argument('--parent-pid', type=int, metavar='PID',
                    help='stop when this process (the game that started the bridge) ends')
    ap.add_argument('--blink-threshold', type=float, metavar='AMP',
                    help='set the deliberate blink |0.5-10 Hz| amplitude threshold by hand '
                         '(default: the player\'s blink calibration, else 550); no Blink '
                         'calibration phase is then recorded')
    ap.add_argument('--blink-ptp-factor', type=float, default=2.0,
                    help='peak-to-peak threshold = this x the amplitude threshold (default 2)')
    ap.add_argument('--blink-calibration', type=Path, metavar='FILE',
                    help='blink calibration file (default: next to --calibration, '
                         'e.g. players/p1.blink.json)')
    ap.add_argument('--blink-count', type=int, default=5,
                    help='hard blinks asked for in the Blink calibration phase (default 5)')
    ap.add_argument('--blink-seconds', type=float, default=15.0,
                    help='length of the Blink calibration phase in seconds (default 15)')
    ap.add_argument('--blink-cooldown', type=float, default=BlinkConfig.cooldown_sec,
                    help='seconds after a blink before the next one can fire (default 1.5)')
    ap.add_argument('--no-blink', action='store_true',
                    help='disable deliberate blink detection over UDP')
    ap.add_argument('--no-blink-calibration', action='store_true',
                    help='calibrate focus only (no Blink phase); the blink threshold stays as loaded')
    ap.add_argument('--no-focus-hold', action='store_true',
                    help='send focus also for windows that contain a deliberate blink')
    args = ap.parse_args()
    if (args.blink_ptp_factor <= 0 or args.blink_count < 1 or args.blink_seconds < 3
            or not 0.2 <= args.blink_cooldown <= 10):
        ap.error('--blink-ptp-factor must be > 0, --blink-count >= 1, --blink-seconds >= 3, '
                 '--blink-cooldown 0.2..10')
    if args.blink_threshold is not None and args.blink_threshold <= 0:
        ap.error('--blink-threshold must be > 0')

    try:
        link = DartsLink(args.udp_host, args.udp_port)
    except OSError as exc:
        ap.error(f'cannot resolve --udp-host {args.udp_host}: {exc}')
    blink_file = args.blink_calibration or (
        blinkcal.calibration_path_for(args.calibration) if args.calibration else None)
    blink_cfg, blink_source = blink_settings(args, blink_file)
    bridge = FocusBridge(link, args.mode, args.calibration_seconds, args.calibration, args.parent_pid,
                         blink_calibration=not (args.no_blink or args.no_blink_calibration
                                                or args.blink_threshold is not None),
                         blink_file=blink_file, blink_count=args.blink_count,
                         blink_seconds=args.blink_seconds, focus_hold=not args.no_focus_hold)
    bridge.calibrating = args.calibrate
    predictor_class = (focus_continuous.ContinuousFocusPredictor if args.mode == 'continuous'
                       else focus_binary.BinaryFocusPredictor)
    bridge.session = open_session(
        args,
        predictor_class,
        bridge.on_result,
        on_blink=None if args.no_blink else bridge.on_blink,
        blink_config=blink_cfg,
    )
    bridge.session.settings['wait_for_headset'] = args.wait_for_headset
    if not args.no_blink:
        print(f'Deliberate blink threshold {blink_cfg.amp_threshold:.0f} '
              f'(peak-to-peak {blink_cfg.ptp_threshold:.0f}): {blink_source}', flush=True)
    print(f'Sending to Unity at {args.udp_host}:{args.udp_port} ({args.mode}). '
          'The game switches its focus channel to this signal once connected (8 toggles it); '
          'press E on the main menu to calibrate again.', flush=True)
    try:
        return run(bridge.session, args, tick=bridge.tick, on_calibrated=bridge.on_calibrated,
                   calibrate=bridge.startup_calibration)
    finally:
        if bridge.pending_phases is not None:   # menu calibration still running at shutdown
            print('Calibration failed: the session ended before it was complete', flush=True)
        if bridge.calibrating:      # calibration did not finish (error, timeout, Ctrl+C)
            link.eeg('calibrated', 'failed')
        link.eeg('stopped')


if __name__ == '__main__':
    sys.exit(main())
