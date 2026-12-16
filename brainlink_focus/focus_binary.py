"""BrainLink -> Focus / Relax (binary), every 0.5 s from the last 6 s of EEG.

Command line:
    python focus_binary.py --port COM5 --calibrate --calibration players/p1.json
    python focus_binary.py --port COM5 --calibration players/p1.json      # reuse it
    python focus_binary.py --replay data/training/S01/S01_2_1.txt         # no headset

In the game:
    from focus_binary import BinaryFocusPredictor
    from brainlink.session import Session

    session = Session(BinaryFocusPredictor(calibration='players/p1.json'), port='COM5').start()
    ...
    result = session.latest()          # None while warming up or when the signal is bad
    focused = result is not None and result['state'] == 'Focus'
    ...
    session.stop()

result['state'] is 'Focus', 'Relax' or 'Uncertain' (top probability below
confidence_threshold in config/*.json, 0.55 by default); result['probabilities'] holds
P(Relax) and P(Focus).
"""
import sys

from brainlink.focus import FocusPredictor
from brainlink.session import run_cli


class BinaryFocusPredictor(FocusPredictor):
    def predict(self, raw):
        p = self.focus_probability(raw)
        label = 'Focus' if p >= 0.5 else 'Relax'
        return label, {'Relax': 1 - p, 'Focus': p}


def describe(result):
    p = result['probabilities']['Focus']
    return f"[sample {result['sample_index']:>8}] {result['state']:<9} P(Focus) {p:.2f}"


if __name__ == '__main__':
    sys.exit(run_cli(BinaryFocusPredictor, describe, __doc__.split('\n')[0]))
