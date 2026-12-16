"""BrainLink -> focus level between 0 (Relax) and 1 (Focus), every 0.5 s from the last 6 s of EEG.

Command line:
    python focus_continuous.py --port COM5 --calibrate --calibration players/p1.json
    python focus_continuous.py --port COM5 --calibration players/p1.json      # reuse it
    python focus_continuous.py --replay data/training/S01/S01_2_1.txt         # no headset

In the game (e.g. sway amplitude shrinking with focus):
    from focus_continuous import ContinuousFocusPredictor
    from brainlink.session import Session

    session = Session(ContinuousFocusPredictor(calibration='players/p1.json'), port='COM5').start()
    ...
    result = session.latest()          # None while warming up or when the signal is bad
    if result is not None:
        sway = MAX_SWAY * (1 - result['focus_level'])
    ...
    session.stop()

focus_level is the model's probability that the last 6 s look like the Focus task (after
the player's calibration). It is a degree of resemblance to Focus, not a validated scale of
attention: 0.7 means "more Focus-like than 0.3", not "70 % focused".
"""
import sys

from brainlink.focus import FocusPredictor
from brainlink.session import run_cli


class ContinuousFocusPredictor(FocusPredictor):
    extra_columns = ('focus_level',)

    def predict(self, raw):
        p = self.focus_probability(raw)
        label = 'Focus' if p >= 0.5 else 'Relax'
        return label, {'Relax': 1 - p, 'Focus': p}, {'focus_level': p}


def describe(result):
    level = result['focus_level']
    bar = '#' * round(level * 20)
    return f"[sample {result['sample_index']:>8}] focus {level:.2f} |{bar:<20}|"


if __name__ == '__main__':
    sys.exit(run_cli(ContinuousFocusPredictor, describe, __doc__.split('\n')[0]))
