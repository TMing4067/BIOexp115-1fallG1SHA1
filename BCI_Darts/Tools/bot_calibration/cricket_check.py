"""Cricket 80% stats (marks per round until 6 numbers are opened) on the game board.
Player aims at the treble of the highest number it has not opened (20..15), then the bull.
Marks: S=1, D=2, T=3 on 15-20; outer bull 1, inner bull 2 (DARTSLIVE). Marks on numbers the
player already opened also count (they score), marks on 1-14 count 0."""
import numpy as np
from calibrate_bots import GAME, NUMBERS, center, solve

def marks_per_round(sigma, games=4000, seed=3):
    rng = np.random.default_rng(seed)
    g = GAME
    total_marks = total_darts = 0
    for _ in range(games):
        opened = {n: 0 for n in (20, 19, 18, 17, 16, 15, 25)}
        darts = 0
        while sum(v >= 3 for v in opened.values()) < 6 and darts < 300:
            target = next(n for n in (20, 19, 18, 17, 16, 15, 25) if opened[n] < 3)
            ax, ay = (0.0, 0.0) if target == 25 else center(g, 'T', target)
            x, y = ax + rng.normal(0, sigma), ay + rng.normal(0, sigma)
            r = np.hypot(x, y); darts += 1
            if r <= g['ib']: n, m = 25, 2
            elif r <= g['ob']: n, m = 25, 1
            elif r > g['do']: continue
            else:
                ang = (np.degrees(np.arctan2(x, y)) + 360) % 360
                n = NUMBERS[int((ang + 9) // 18) % 20]
                m = 1 if r < g['ti'] else 3 if r <= g['to'] else 1 if r < g['di'] else 2
            if n in opened:
                opened[n] += m; total_marks += m
        total_darts += darts
    return 3 * total_marks / total_darts

for s in (0.15, 0.1202, 0.1166, 0.1131, 0.039):
    print(f'sigma {s:.4f}: cricket MPR {marks_per_round(s):.2f}')
print('sigma for MPR 3.40 (Rt12 middle):', round(solve(marks_per_round, 3.40, 0.03, 0.3, iters=14), 4))
