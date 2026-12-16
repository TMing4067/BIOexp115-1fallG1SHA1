"""Train the supplied MLP; optionally evaluate subject-held-out online-compatible inference."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import warnings

import joblib
import numpy as np
import scipy
import sklearn
from sklearn.exceptions import ConvergenceWarning
from sklearn.metrics import accuracy_score, confusion_matrix
from threadpoolctl import threadpool_limits

from brainlink.model import new_model
from brainlink.processing import Analysis, CLASSES, specification, transform_window

ROOT = Path(__file__).resolve().parent


def dataset(path, cfg):
    X, y, groups, files = [], [], [], []
    digest = hashlib.sha256()
    for subject in sorted(path.iterdir()):
        if not subject.is_dir():
            continue
        for label in range(3):
            matches = sorted(subject.glob(f'*_{label + 1}_*.txt'))
            if not matches:
                raise ValueError(f'Missing class {CLASSES[label]} for {subject.name}')
            for file in matches:
                content = file.read_bytes()
                digest.update(str(file.relative_to(path)).encode())
                digest.update(content)
                raw = np.loadtxt(file)
                if raw.ndim != 1 or not np.all(np.isfinite(raw)):
                    raise ValueError(f'Invalid EEG file: {file}')
                if len(raw) < cfg.window_samples:
                    raise ValueError(f'File too short: {file}')
                for start in range(0, len(raw) - cfg.window_samples + 1, cfg.hop_samples):
                    X.append(transform_window(raw[start:start + cfg.window_samples], cfg))
                    y.append(label)
                    groups.append(subject.name)
                files.append(str(file.relative_to(path)))
        print(f'Features loaded: {subject.name}', flush=True)
    if len(set(groups)) < 2 or set(y) != {0, 1, 2}:
        raise ValueError('Need all three classes and at least two subjects')
    return np.asarray(X), np.asarray(y), np.asarray(groups), files, digest.hexdigest()


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--data', type=Path, default=ROOT / 'data/training')
    ap.add_argument('--output', type=Path, default=ROOT / 'models/mlp.joblib')
    ap.add_argument('--evaluate', action='store_true', help='LOSO, without batch postprocessing')
    args = ap.parse_args()
    if args.output.exists() or args.output.with_suffix('.json').exists():
        ap.error('Output already exists; choose a new --output filename to preserve it')
    cfg = Analysis()
    cfg.validate()
    X, y, groups, files, digest = dataset(args.data, cfg)
    print(f'{len(X)} windows / {X.shape[1]} features / {len(set(groups))} subjects', flush=True)
    folds = []
    with threadpool_limits(limits=1):
        if args.evaluate:
            for subject in sorted(set(groups)):
                test = groups == subject
                model = new_model().fit(X[~test], y[~test])
                pred = model.predict(X[test])
                fold = {'subject': subject, 'accuracy': float(accuracy_score(y[test], pred)),
                        'confusion_matrix': confusion_matrix(y[test], pred, labels=[0, 1, 2]).tolist()}
                folds.append(fold)
                print(f'LOSO {subject}: {fold["accuracy"]:.3f}', flush=True)
        with warnings.catch_warnings(record=True) as caught:
            warnings.simplefilter('always', ConvergenceWarning)
            model = new_model().fit(X, y)
    meta = {
        'created_utc': datetime.now(timezone.utc).isoformat(),
        'classes': CLASSES, 'specification': specification(cfg),
        'sklearn_version': sklearn.__version__, 'numpy_version': np.__version__,
        'scipy_version': scipy.__version__, 'model': model[-1].get_params(),
        'subjects': sorted(set(groups)), 'training_windows': len(X),
        'class_counts': np.bincount(y).tolist(), 'training_files': files,
        'dataset_sha256': digest, 'training_warnings': [str(w.message) for w in caught],
        'evaluation': {'method': 'LOSO; direct MLP; no batch balance/self-training',
                       'folds': folds,
                       'mean_accuracy': float(np.mean([f['accuracy'] for f in folds])) if folds else None},
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    joblib.dump(model, args.output)
    args.output.with_suffix('.json').write_text(json.dumps(meta, indent=2, ensure_ascii=False), encoding='utf-8')
    print(f'Saved: {args.output}', flush=True)


if __name__ == '__main__':
    main()
