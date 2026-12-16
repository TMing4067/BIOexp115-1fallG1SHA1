"""Calibrate the CPU bots' Gaussian throwing spread (per-axis sigma) against real player stats.

Hard = DARTSLIVE Rt12: 80% 01 STATS (points per round) 90.0-94.99 -> target 92.5.
       Played on a soft-tip board (geometry of the game's Board.cs, double outer radius = 1),
       DARTSLIVE scoring: whole bull = 50 ("fat bull"); the player aims wherever scores best.
Pro  = PDC world top 50: 3-dart average ~93 in 501 double-out on a steel board (mm),
       with a checkout strategy (dynamic programming on the player's own hit chances).
Physical conversion: soft-tip target = 15.5 in -> double outer radius 196.85 mm; soft-tip
throwing distance 2.44 m vs steel 2.37 m (spread grows with distance).
"""
import math
import numpy as np

NUMBERS = [20, 1, 18, 4, 13, 6, 10, 15, 2, 17, 3, 19, 7, 16, 8, 11, 14, 9, 12, 5]
GAME = dict(ib=0.065, ob=0.14, ti=0.52, to=0.62, di=0.90, do=1.00)          # Board.cs
STEEL = dict(ib=6.35, ob=15.9, ti=99.0, to=107.0, di=162.0, do=170.0)       # mm, regulation
SOFT_RADIUS_MM = 15.5 * 25.4 / 2
DIST = 2.44 / 2.37


def evaluate(x, y, g, fat_bull=False):
    """score, is_double (double ring or inner bull) for arrays of landing points."""
    r = np.hypot(x, y)
    ang = (np.degrees(np.arctan2(x, y)) + 360) % 360
    num = np.array(NUMBERS)[((ang + 9) // 18).astype(int) % 20]
    mult = np.where(r < g['ti'], 1, np.where(r <= g['to'], 3, np.where(r < g['di'], 1, 2)))
    score = num * mult
    dbl = mult == 2
    score = np.where(r > g['do'], 0, score)
    dbl &= r <= g['do']
    inner, outer = r <= g['ib'], (r > g['ib']) & (r <= g['ob'])
    score = np.where(inner, 50, np.where(outer, 50 if fat_bull else 25, score))
    dbl = np.where(inner, True, np.where(outer, False, dbl))
    return score, dbl


def center(g, ring, number):
    rr = {'T': (g['ti'] + g['to']) / 2, 'D': (g['di'] + g['do']) / 2,
          'I': (g['ob'] + g['ti']) / 2, 'O': (g['to'] + g['di']) / 2}[ring]
    a = math.radians(NUMBERS.index(number) * 18)
    return math.sin(a) * rr, math.cos(a) * rr


def aims(g):
    """Same candidate list as CpuBot.cs: bull, then T, D, outer S, inner S of every number."""
    out = [('Bull', (0.0, 0.0))]
    for ring in 'TDOI':
        for n in NUMBERS:
            out.append((f'{ring}{n}', center(g, ring, n)))
    return out


def outcome_table(g, sigma, n=40000, fat_bull=False, seed=1):
    rng = np.random.default_rng(seed)
    table = []
    for name, (ax, ay) in aims(g):
        s, d = evaluate(ax + rng.normal(0, sigma, n), ay + rng.normal(0, sigma, n), g, fat_bull)
        keys, counts = np.unique(s * 2 + d, return_counts=True)
        table.append((name, keys // 2, keys % 2 == 1, counts / n, s.mean()))
    return table


def policy_tables(table, double_out=True, max_rem=501):
    """F[d][rem]: chance to check out within d darts of this turn (bust = 0).
    G[d][rem]: chance to check out in this turn's d darts or the whole next turn; argmax = aim."""
    rem = np.arange(max_rem + 1)

    def step(prev, nxt_none):
        best = np.zeros(max_rem + 1)
        arg = np.zeros(max_rem + 1, dtype=int)
        for a, (_, s, dbl, p, _) in enumerate(table):
            v = np.zeros(max_rem + 1)
            for sk, dk, pk in zip(s, dbl, p):
                after = rem - sk
                finish = (after == 0) & (dk or not double_out)
                bust = (after < 0) | (double_out & ((after == 1) | ((after == 0) & (not dk))))
                cont = ~finish & ~bust
                v += pk * np.where(finish, 1.0, np.where(cont, prev[np.clip(after, 0, None)], 0.0))
            better = v > best + 1e-12
            best = np.where(better, v, best)
            arg = np.where(better, a, arg)
        best[0] = 0
        return best, arg

    F = [np.zeros(max_rem + 1)]
    for _ in range(3):
        F.append(step(F[-1], None)[0])
    G, A = [0.5 * F[3]], [None]          # next turn counts half (opponent throws in between)
    for _ in range(3):
        b, a = step(G[-1], None)
        G.append(b)
        A.append(a)
    return G, A


def simulate_legs(g, sigma, legs=3000, start=501, double_out=True, seed=2):
    table = outcome_table(g, sigma)
    G, A = policy_tables(table, double_out)
    names = [t[0] for t in table]
    t20 = names.index('T20')
    pts = {name: c for name, c in aims(g)}
    rng = np.random.default_rng(seed)
    darts_total, legs_done = 0, 0
    for _ in range(legs):
        remaining, darts = start, 0
        while remaining > 0 and darts < 300:
            turn_start = remaining
            for d in (3, 2, 1):
                a = A[d][remaining] if G[d][remaining] >= 1e-4 else t20
                ax, ay = pts[names[a]]
                s, dbl = evaluate(np.array([ax + rng.normal(0, sigma)]), np.array([ay + rng.normal(0, sigma)]), g)
                s, dbl = int(s[0]), bool(dbl[0])
                darts += 1
                after = remaining - s
                bust = after < 0 or (double_out and (after == 1 or (after == 0 and not dbl)))
                if bust:
                    remaining = turn_start
                    break
                remaining = after
                if remaining == 0:
                    break
        darts_total += darts
        legs_done += 1
    return 3 * start * legs_done / darts_total


def ppr_80(g, sigma, fat_bull=True):
    """DARTSLIVE 80% stats ~ 3 x points per dart at the best scoring target (no checkout yet)."""
    table = outcome_table(g, sigma, fat_bull=fat_bull)
    best = max(table, key=lambda t: t[4])
    return 3 * best[4], best[0]


def solve(f, target, lo, hi, decreasing=True, iters=22):
    for _ in range(iters):
        mid = (lo + hi) / 2
        if (f(mid) > target) == decreasing:
            lo = mid
        else:
            hi = mid
    return (lo + hi) / 2


if __name__ == '__main__':
    # Hard: Rt12 on the game's board with DARTSLIVE fat bull
    s_hard = solve(lambda s: ppr_80(GAME, s)[0], 92.5, 0.02, 0.4)
    print(f'hard sigma = {s_hard:.4f} board units ({s_hard * SOFT_RADIUS_MM:.1f} mm soft-tip); '
          f'80% PPR {ppr_80(GAME, s_hard)}')
    for lo_hi in (90.0, 95.0):
        print(f'  Rt12 band edge {lo_hi}: sigma {solve(lambda s: ppr_80(GAME, s)[0], lo_hi, 0.02, 0.4):.4f}')

    # Pro: 3-dart average 93 on steel, 501 double-out
    s_pro_mm = solve(lambda s: simulate_legs(STEEL, s, legs=600), 93.0, 5.0, 40.0, iters=12)
    s_pro = s_pro_mm * DIST / SOFT_RADIUS_MM
    print(f'pro sigma = {s_pro_mm:.2f} mm steel -> {s_pro:.4f} board units')
    print(f'  check: steel 501 DO average {simulate_legs(STEEL, s_pro_mm, legs=3000):.1f}')
    print(f'  pro on soft-tip, DARTSLIVE 80% PPR {ppr_80(GAME, s_pro)}')

    # Cross-checks
    s_hard_mm = s_hard * SOFT_RADIUS_MM / DIST
    print(f'hard on steel (same physical spread {s_hard_mm:.1f} mm): 501 DO average '
          f'{simulate_legs(STEEL, s_hard_mm, legs=2000):.1f}')
    for name, s in (('novice', 0.15), ('hard', s_hard), ('pro', s_pro)):
        t = {x[0]: x for x in outcome_table(GAME, s)}
        hit = lambda k, sc: float(sum(p for sk, p in zip(t[k][1], t[k][3]) if sk == sc))
        print(f'{name:6s} sigma {s:.4f}: in-game T20 hit {hit("T20", 60):.2f}, D20 hit {hit("D20", 40):.2f}, '
              f'PPD at T20 {t["T20"][4]:.1f}; 501 game-board average (any out / double out): '
              f'{simulate_legs(GAME, s, legs=1500, double_out=False):.1f} / {simulate_legs(GAME, s, legs=1500):.1f}')
