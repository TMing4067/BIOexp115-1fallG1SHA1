"""Try deliberate-blink thresholds on a recorded session, without the headset.

    python blink_tune.py outputs/session_20261202_130731_0cf3d8f1
    python blink_tune.py outputs/session_... --thresholds 400 550 800 1200 --show 800

Every game_bridge.py run records one folder in outputs/ (raw.csv + events.jsonl). This replays
its raw EEG through the same detector the bridge uses and prints, for each threshold, how
many blinks would have fired and when (seconds from the start of the recording). Stretches
where the headset reported poor signal (>= 200) are skipped, as live.

Suggested use: record a session in which you note the time of each deliberate blink (or do
them in a fixed rhythm), plus a minute of normal play, then pick the highest threshold that
still catches every deliberate blink. Set it with game_bridge.py --blink-threshold, or
calibrate (E on the game's menu) to let the bridge choose it.
"""
import argparse
import csv
import json
from pathlib import Path
import sys

from brainlink.blink import BlinkConfig, DeliberateBlinkDetector

ROOT = Path(__file__).resolve().parent


def load(folder):
    """(raw values, signal per sample, start unix) from a session folder."""
    folder = Path(folder)
    raw_csv = folder / 'raw.csv' if folder.is_dir() else folder
    events = raw_csv.with_name('events.jsonl')
    device, blinks, calib = [], [], []
    if events.exists():
        for line in events.read_text(encoding='utf-8').splitlines():
            e = json.loads(line)
            if e.get('kind') == 'device':
                device.append((e['received_unix'], int(e['signal'])))
            elif e.get('kind') == 'blink':
                blinks.append(e)
            elif e.get('kind') == 'blink_calibration':
                calib.append(e)
    values, unix = [], []
    with raw_csv.open(encoding='utf-8') as f:
        for row in csv.DictReader(f):
            try:
                v = float(row['raw'])
            except ValueError:
                v = float('nan')
            values.append(v)
            unix.append(float(row['received_unix']))
    # signal status in force at each sample (the latest device line before it)
    signal, j, current = [], 0, 0
    for t in unix:
        while j < len(device) and device[j][0] <= t:
            current = device[j][1]
            j += 1
        signal.append(current)
    return values, signal, unix, blinks, calib


def replay(values, signal, unix, amp, factor):
    det = DeliberateBlinkDetector(BlinkConfig(amp_threshold=amp, ptp_threshold=amp * factor))
    fires = []
    for v, s, t in zip(values, signal, unix):
        if v != v:                  # NaN: invalid sample, the engine resets
            det.reset()
            continue
        ev = det.process_sample(v, s)
        if ev is not None:
            fires.append((t, ev.bp_value))
    return fires


def main():
    ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    ap.add_argument('session', type=Path, help='a folder in outputs/ (or its raw.csv)')
    ap.add_argument('--thresholds', type=float, nargs='+',
                    default=[200, 300, 400, 550, 700, 900, 1200, 1500])
    ap.add_argument('--ptp-factor', type=float, default=2.0)
    ap.add_argument('--show', type=float, metavar='AMP',
                    help='also list the time of every blink at this threshold')
    args = ap.parse_args()
    values, signal, unix, live_blinks, calib = load(args.session)
    if not values:
        sys.exit('no samples in raw.csv')
    t0 = unix[0]
    good = sum(s < 200 for s in signal) / 512
    print(f'{len(values) / 512:.0f} s recorded, {good:.0f} s with good contact')
    for c in calib:
        print(f'Blink calibration in this session: {c.get("result")}, threshold '
              f'{c.get("amp_threshold", "-")} (natural up to {c.get("natural_level", "-")}, '
              f'weakest hard {c.get("deliberate_level", "-")})')
    if live_blinks:
        print(f'Blinks sent live: {len(live_blinks)} at '
              + ', '.join(f'{b["received_unix"] - t0:.1f}' for b in live_blinks[:40]) + ' s')
    print('\nthreshold  blinks  per minute of good signal')
    for amp in sorted(args.thresholds):
        n = len(replay(values, signal, unix, amp, args.ptp_factor))
        print(f'{amp:9.0f}  {n:6d}  {n / max(good / 60, 1e-9):6.1f}')
    if args.show:
        fires = replay(values, signal, unix, args.show, args.ptp_factor)
        print(f'\nAt {args.show:g}: ' + (', '.join(f'{t - t0:.1f}' for t, _ in fires) or 'none')
              + ' s')


if __name__ == '__main__':
    main()
