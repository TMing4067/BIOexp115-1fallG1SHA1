"""Train the Relax/Focus model used by focus_binary.py and focus_continuous.py.

    python train_focus.py --evaluate                       # writes models/focus_lda.json
    python train_focus.py --window-seconds 12 --output models/focus_lda_12s.json
"""
import argparse
from datetime import datetime, timezone
import hashlib
from pathlib import Path
import re

import numpy as np
import scipy
import sklearn
from sklearn.discriminant_analysis import LinearDiscriminantAnalysis
from sklearn.preprocessing import StandardScaler
from threadpoolctl import threadpool_limits

from brainlink.focus import (CLASSES, DEFAULT_MODEL, FocusModel, LIVE_HOP_SECONDS,
                             TRAIN_HOP_SECONDS, calibration_offset, window_features)
from brainlink.processing import Analysis

ROOT = Path(__file__).resolve().parent


def dataset(path, cfg):
    """Windows of every Relax (task 1) and Focus (task 2) round. Returns features, labels,
    subject of each window, round number of each window, file list and data hash."""
    X, y, subjects, rounds, files = [], [], [], [], []
    digest = hashlib.sha256()
    for subject in sorted(p for p in path.iterdir() if p.is_dir()):
        for label in range(len(CLASSES)):
            matches = sorted(subject.glob(f'*_{label + 1}_*.txt'))
            if not matches:
                raise ValueError(f'Missing class {CLASSES[label]} for {subject.name}')
            for file in matches:
                digest.update(str(file.relative_to(path)).encode())
                digest.update(file.read_bytes())
                raw = np.loadtxt(file)
                if raw.ndim != 1 or not np.all(np.isfinite(raw)):
                    raise ValueError(f'Invalid EEG file: {file}')
                feats = window_features(raw, cfg)
                if len(feats) == 0:
                    raise ValueError(f'File too short: {file}')
                X.append(feats)
                y += [label] * len(feats)
                subjects += [subject.name] * len(feats)
                rounds += [int(re.split(r'[_.]', file.name)[-2])] * len(feats)
                files.append(str(file.relative_to(path)))
        print(f'Features loaded: {subject.name}', flush=True)
    return (np.vstack(X), np.array(y), np.array(subjects), np.array(rounds), files,
            digest.hexdigest())


def fit(X, y, cfg, **meta):
    scaler = StandardScaler().fit(X)
    lda = LinearDiscriminantAnalysis(solver='lsqr', shrinkage='auto').fit(scaler.transform(X), y)
    return FocusModel.from_sklearn(scaler, lda, cfg, **meta)


def evaluate(X, y, subjects, rounds, cfg):
    """Leave-one-subject-out, one window at a time (as in the game). 'calibrated': one
    Relax and one Focus round (20 s each) of the held-out subject set the offset, the
    other rounds are scored; repeated for every round pair and averaged."""
    folds = []
    for subject in sorted(set(subjects)):
        test = subjects == subject
        model = fit(X[~test], y[~test], cfg)
        Xt, yt, rt = X[test], y[test], rounds[test]
        z = model.scaled(Xt)
        raw = float(np.mean((model.focus_probability(z) >= 0.5) == yt))
        calibrated = []
        for r in sorted(set(rt)):
            cal = rt == r
            if not all(np.any(cal & (yt == c)) for c in range(len(CLASSES))):
                continue
            offset = calibration_offset(model, Xt[cal & (yt == 0)], Xt[cal & (yt == 1)])
            pred = model.focus_probability(z[~cal] - offset) >= 0.5
            calibrated.append(np.mean(pred == yt[~cal]))
        fold = {'subject': subject, 'accuracy': raw, 'calibrated_accuracy': float(np.mean(calibrated))}
        folds.append(fold)
        print(f"LOSO {subject}: {raw:.3f}, calibrated {fold['calibrated_accuracy']:.3f}", flush=True)
    summary = {k: float(np.mean([f[k] for f in folds])) for k in ('accuracy', 'calibrated_accuracy')}
    summary.update({f'min_{k}': float(np.min([f[k] for f in folds]))
                    for k in ('accuracy', 'calibrated_accuracy')})
    return {'method': 'LOSO, single windows, threshold 0.5; calibrated = offset from one '
                      '20 s Relax + one 20 s Focus round of the held-out subject',
            **summary, 'folds': folds}


def main():
    ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    ap.add_argument('--data', type=Path, default=ROOT / 'data/training')
    ap.add_argument('--output', type=Path, default=DEFAULT_MODEL)
    ap.add_argument('--window-seconds', type=float, default=6.0)
    ap.add_argument('--evaluate', action='store_true', help='also run leave-one-subject-out')
    args = ap.parse_args()
    if args.output.exists():
        ap.error('Output already exists; choose a new --output filename to preserve it')
    cfg = Analysis(window_seconds=args.window_seconds, hop_seconds=LIVE_HOP_SECONDS)
    cfg.validate()
    X, y, subjects, rounds, files, digest = dataset(args.data, cfg)
    print(f'{len(X)} windows / {X.shape[1]} features / {len(set(subjects))} subjects', flush=True)
    with threadpool_limits(limits=1):
        evaluation = evaluate(X, y, subjects, rounds, cfg) if args.evaluate else None
        model = fit(X, y, cfg,
                    created_utc=datetime.now(timezone.utc).isoformat(),
                    model='StandardScaler + LinearDiscriminantAnalysis(solver=lsqr, shrinkage=auto)',
                    train_hop_seconds=TRAIN_HOP_SECONDS,
                    sklearn_version=sklearn.__version__, numpy_version=np.__version__,
                    scipy_version=scipy.__version__, subjects=sorted(set(subjects)),
                    training_windows=len(X), class_counts=np.bincount(y).tolist(),
                    training_files=files, dataset_sha256=digest, evaluation=evaluation)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    model.save(args.output)
    if evaluation:
        print(f"LOSO mean: {evaluation['accuracy']:.3f} (min {evaluation['min_accuracy']:.2f}), "
              f"calibrated {evaluation['calibrated_accuracy']:.3f} "
              f"(min {evaluation['min_calibrated_accuracy']:.2f})", flush=True)
    print(f'Saved: {args.output}', flush=True)


if __name__ == '__main__':
    main()
