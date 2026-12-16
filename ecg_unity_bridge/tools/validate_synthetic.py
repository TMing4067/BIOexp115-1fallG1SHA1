#!/usr/bin/env python3
"""Deterministic synthetic validation, never a clinical performance estimate."""
import argparse
import csv
from pathlib import Path
import random
import statistics
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from ecg_bridge.detector import QRSDetector
from ecg_bridge.sources import synthetic_sample


def main():
    p = argparse.ArgumentParser(description="合成 ECG 驗證；不能視為真人訊號準確率")
    p.add_argument("--output", type=Path, help="可選的新 CSV 路徑，不覆寫現有檔案")
    args = p.parse_args()
    rows = []
    for fs in (250, 500, 1000):
        for bpm in (45, 75, 120, 180):
            for polarity in (-1, 1):
                d, rng, beats = QRSDetector(fs=fs), random.Random(5), []
                for i in range(fs * 16):
                    beat = d.step(i, synthetic_sample(i / fs, bpm=bpm, polarity=polarity, rng=rng))
                    if beat and 2.25 <= beat.sample_index / fs <= 15.75:
                        beats.append(beat)
                truth = [0.5 + k * 60 / bpm for k in range(100) if 2.25 <= 0.5 + k * 60 / bpm <= 15.75]
                matched = set()
                errors, delays, false = [], [], 0
                for beat in beats:
                    t = beat.sample_index / fs
                    nearest = min(range(len(truth)), key=lambda k: abs(truth[k] - t))
                    error = abs(truth[nearest] - t)
                    if error <= 0.015 and nearest not in matched:
                        matched.add(nearest)
                        errors.append(1000 * error)
                        delays.append(1000 * (beat.detected_index - beat.sample_index) / fs)
                    else:
                        false += 1
                rows.append(dict(fs_hz=fs, bpm=bpm, polarity=polarity,
                                 expected=len(truth), matched=len(matched), false_positives=false,
                                 missed=len(truth) - len(matched),
                                 max_r_error_ms=round(max(errors, default=0), 3),
                                 median_detector_delay_ms=round(statistics.median(delays), 3) if delays else 0,
                                 max_detector_delay_ms=round(max(delays, default=0), 3)))
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        with args.output.open("x", newline="", encoding="utf-8") as f:
            writer = csv.DictWriter(f, fieldnames=list(rows[0]))
            writer.writeheader()
            writer.writerows(rows)
    count = sum(r["expected"] for r in rows)
    false = sum(r["false_positives"] for r in rows)
    missed = sum(r["missed"] for r in rows)
    print(f"合成測試：{len(rows)} 組，{count} 個已知 R 波；誤判 {false}，漏判 {missed}")
    print(f'最大 R 波時間誤差 {max(r["max_r_error_ms"] for r in rows):g} ms；'
          f'最大偵測延遲 {max(r["max_detector_delay_ms"] for r in rows):g} ms')
    print("評估區間：每組 16 秒訊號的 2.25～15.75 秒，匹配容許誤差 ±15 ms。")
    print("僅為已知形態的合成訊號，不代表實體 AD3、自製電路或真人 ECG 的準確率。")
    return 1 if false or missed else 0


if __name__ == "__main__":
    raise SystemExit(main())
