"""Hard computer at DARTSLIVE Rt17: solve the spread whose combined rating (average of the 01 and Cricket
80% STATS ratings) is 17.5, the middle of Rt17, and show the band edges 17.0 / 18.0."""
from calibrate_bots import GAME, ppr_80, solve
from cricket_check import marks_per_round
from combined_rating import rating, T01, TCR, combined
for target in (17.0, 17.5, 18.0):
    s = solve(combined, target, 0.03, 0.12, iters=14)
    p, m = ppr_80(GAME, s)[0], marks_per_round(s)
    print(f'combined Rt {target}: sigma {s:.4f} | 01 {p:.1f} (Rt {rating(p, T01):.1f}), cricket {m:.2f} (Rt {rating(m, TCR):.1f})')
