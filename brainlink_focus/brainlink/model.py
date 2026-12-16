import json
from pathlib import Path

import joblib
import numpy as np
import sklearn
from sklearn.neural_network import MLPClassifier
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler

from .processing import Analysis, BANDS, CLASSES, specification, transform_window


def new_model():
    # Same MLP hyperparameters as the supplied main.py.
    return make_pipeline(StandardScaler(), MLPClassifier(
        hidden_layer_sizes=(64, 32), max_iter=300, learning_rate_init=0.002,
        alpha=0.01, activation='relu', solver='adam', batch_size=32,
        early_stopping=True, random_state=42))


class Predictor:
    def __init__(self, path):
        path = Path(path)
        meta = json.loads(path.with_suffix('.json').read_text(encoding='utf-8'))
        if meta['sklearn_version'] != sklearn.__version__:
            raise ValueError('scikit-learn version mismatch; install requirements.txt or retrain')
        self.cfg = Analysis(**meta['specification']['analysis'])
        self.cfg.validate()
        if meta['specification'] != specification(self.cfg) or meta['classes'] != CLASSES:
            raise ValueError('Model feature/class specification mismatch')
        # Only load locally trained/trusted joblib files.
        self.pipeline = joblib.load(path)
        if self.pipeline.n_features_in_ != len(BANDS):
            raise ValueError('Model requires a different number of features')
        self.meta = meta

    def predict(self, raw):
        x = transform_window(raw, self.cfg).reshape(1, -1)
        p = self.pipeline.predict_proba(x)[0]
        probabilities = {CLASSES[int(c)]: float(v)
                         for c, v in zip(self.pipeline.classes_, p)}
        label = max(probabilities, key=probabilities.get)
        return label, probabilities
