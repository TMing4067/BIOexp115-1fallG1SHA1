"""DARTSLIVE RATING = average of the 01 rating and the Cricket rating (each from the official
80% STATS table, interpolated inside a band). Solve for the spread with combined rating 12.5
(the middle of Rt12)."""
import numpy as np
from calibrate_bots import GAME, ppr_80, solve, simulate_legs, STEEL, SOFT_RADIUS_MM, DIST
from cricket_check import marks_per_round

T01 = [0, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 102, 109, 116, 123, 130]
TCR = [0, 1.3, 1.5, 1.7, 1.9, 2.1, 2.3, 2.5, 2.7, 2.9, 3.1, 3.3, 3.5, 3.75, 4.0, 4.25, 4.5, 4.75]
def rating(v, table):              # continuous: 12.0 at the band start, 12.99 just below 13
    return float(np.interp(v, table, np.arange(1, 19), right=18 + (v - table[-1]) / (table[-1] - table[-2])))

def combined(s):
    return (rating(ppr_80(GAME, s)[0], T01) + rating(marks_per_round(s, games=2500), TCR)) / 2

s = solve(combined, 12.5, 0.05, 0.2, iters=14)
ppr, mpr = ppr_80(GAME, s)[0], marks_per_round(s)
print(f'hard sigma {s:.4f}: 01 {ppr:.1f} (Rt {rating(ppr, T01):.1f}), cricket {mpr:.2f} (Rt {rating(mpr, TCR):.1f})')
print(f'  physical: {s * SOFT_RADIUS_MM:.1f} mm on soft tip; steel 501 DO average at the same spread: '
      f'{simulate_legs(STEEL, s * SOFT_RADIUS_MM / DIST, legs=2000):.1f}')
for name, x in (('novice', 0.15), ('pro', 0.039)):
    p, m = ppr_80(GAME, x)[0], marks_per_round(x)
    print(f'{name}: 01 {p:.1f} (Rt {rating(p, T01):.1f}), cricket {m:.2f} (Rt {rating(m, TCR):.1f})')
