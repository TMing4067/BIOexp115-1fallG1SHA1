from calibrate_bots import STEEL, GAME, DIST, SOFT_RADIUS_MM, simulate_legs, solve
s_mm = solve(lambda s: simulate_legs(STEEL, s, legs=800), 93.0, 5.0, 12.0, iters=12)
print(f'pro sigma {s_mm:.2f} mm steel -> {s_mm * DIST / SOFT_RADIUS_MM:.4f} board units')
print(f'  check (4000 legs): steel 501 DO average {simulate_legs(STEEL, s_mm, legs=4000, seed=9):.1f}')
