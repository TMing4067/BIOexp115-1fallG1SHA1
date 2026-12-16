"""
Brain-Computer Interface Multi-Classifier (BrainLink Version)
For EEG signal Relax / Focus / Stroop state classification (Three-Class)
Compares 4 models: MLP, SVM, Random Forest, and a Self-Selected Model

Evaluation: Leave-One-Subject-Out (LOSO) cross-validation.
Outputs:
  - bci_multi_model_comparison.png : model comparison, per-subject accuracy,
                                     confusion matrix (counts + row-normalized)
  - results_summary.txt            : text summary, ready to paste into the report
"""

import numpy as np
import matplotlib.pyplot as plt
import seaborn as sns
from sklearn.preprocessing import StandardScaler
from sklearn.metrics import accuracy_score, confusion_matrix
# Models
from sklearn.neural_network import MLPClassifier
from sklearn.svm import SVC
from sklearn.ensemble import RandomForestClassifier
# === STUDENT MODEL IMPORT HERE ===
# Self-selected model: Linear Discriminant Analysis with Ledoit-Wolf shrinkage.
# Also used by the postprocessing step (self-training on the held-out subject)
from sklearn.discriminant_analysis import LinearDiscriminantAnalysis
# Signal processing for the STUDENT PREPROCESSING blocks
# (scipy is already installed as a dependency of scikit-learn)
from scipy.signal import welch, detrend, iirnotch, filtfilt
# =================================
from sklearn.feature_selection import SelectKBest, f_classif
import os
import glob
import warnings
warnings.filterwarnings('ignore')

try:
    from tqdm import tqdm
except ImportError:
    def tqdm(iterable, desc=None, **kwargs):
        if desc:
            print(f"[{desc}] Processing...")
        return iterable

# Parameter Settings
class Config:
    # Dataset path settings
    DATASET_PATH = "bci_dataset_115-1"

    # Class settings (label 0 = Relax, 1 = Focus, 2 = Stroop)
    CLASS_NAMES = ['Relax', 'Focus', 'Stroop']

    # MLP parameters
    HIDDEN_LAYERS = (64, 32)   # small net: 25 features, ~3000 segments per fold
    MAX_ITER = 300
    LEARNING_RATE = 0.002
    ALPHA = 0.01               # stronger L2 for cross-subject generalisation

    # SVM parameters
    SVM_KERNEL = 'linear'      # linear boundaries transfer across subjects better than rbf
    SVM_C = 0.3                # LOSO accuracy is flat for C = 0.1 ... 1

    # Random Forest parameters
    RF_ESTIMATORS = 300
    RF_MAX_DEPTH = None        # with 20 training subjects, full-depth trees beat shallow ones

    # Signal processing parameters
    SAMPLING_RATE = 512    # BrainLink fixed sampling rate
    SEGMENT_LENGTH = 12        # Segment length in seconds (long -> stable band-power estimate,
                               # and resolves the slow 0.25-1 Hz eye-movement band)
    OVERLAP_RATIO = 10 / 12    # 2 s step -> 5 segments per 20 s block

    # Self-selected model: shrinkage LDA parameters
    LDA_SOLVER = 'lsqr'
    LDA_SHRINKAGE = 'auto'     # Ledoit-Wolf estimate of the shared covariance

    # ---- Part 1: time-domain preprocessing ----
    NOTCH_HZ = 60.0            # mains frequency in Taiwan (None = off)
    NOTCH_Q = 30.0

    # ---- Part 2: band analysis (頻段分析) ----
    WELCH_WINDOW_SEC = 4.0     # 0.25 Hz resolution, needed for the 0.25-1 Hz bands
    # log10 ABSOLUTE power in each band. Bins within MAINS_EXCLUDE_HZ of 60 Hz and
    # its harmonics (120, 180, 240 Hz) are left out of every band.
    MAINS_EXCLUDE_HZ = 5.0
    BANDS = {
        'slow1':     (0.25, 0.5),   # eye movements (EOG on Fp1)
        'slow2':     (0.5, 1),
        'slow3':     (1, 2),
        'delta':     (2, 4),
        'theta1':    (4, 6),
        'theta2':    (6, 8),
        'alpha1':    (8, 10),
        'alpha2':    (10, 13),
        'low_beta':  (13, 20),
        'high_beta': (20, 30),
        'gamma':     (30, 45),
        'emg1':      (45, 55),      # forehead muscle activity
        'emg2':      (65, 100),
        'emg3':      (100, 150),    # high-frequency muscle activity
        'emg4':      (150, 200),
    }
    # 8 time-domain features of the cleaned segment: log variance, Hjorth mobility,
    # Hjorth complexity, log kurtosis, skewness, log 99th percentile of |x|,
    # log MAD, zero-crossing rate
    ADD_TIME_FEATURES = True
    # 2 spectral-shape features over SHAPE_RANGE: spectral centroid and entropy
    ADD_SPECTRAL_SHAPE = True
    SHAPE_RANGE = (1, 45)
    # Also append the 6 relative band powers of the lab's sample figure
    # (band / total 1-45 Hz). Off by default: in this group's data they hurt
    # LOSO accuracy (see report). Kept as a switch for the ablation table.
    ADD_RELATIVE_POWER = False
    RELATIVE_BANDS = [(1, 4), (4, 8), (8, 13), (13, 20), (20, 30), (30, 45)]

    # ---- Postprocessing (transductive, unsupervised; see predict()) ----
    POSTPROC_BALANCE = True        # equal class proportions in the test subject
    POSTPROC_SELF_TRAINING = True  # refine with the test subject's own feature structure
    SELF_TRAIN_ROUNDS = 5
    SELF_TRAIN_CONF_FRAC = 0.8     # most confident fraction of each class used as pseudo-labels
    SELF_TRAIN_WEIGHT = 0.5        # weight of the trained model vs. the subject-specific LDA

    # Feature selection parameters
    FEATURE_SELECTION = False      # only 25 features, all physiologically motivated
    N_FEATURES_SELECT = 20

    # Reporting settings
    TARGET_ACCURACY = 0.75   # required level
    FIGURE_NAME = 'bci_multi_model_comparison.png'
    SUMMARY_NAME = 'results_summary.txt'

    # Plot style: one fixed color per model, so that a model keeps the same
    # color in every panel even if one of the models is skipped.
    MODEL_COLORS = {
        'MLP': '#2a78d6',           # blue
        'SVM': '#eb6834',           # orange
        'RF': '#1baf7a',            # aqua
        'SelfSelected': '#4a3aa7',  # violet
    }
    FALLBACK_COLOR = '#8a8985'
    REFERENCE_COLOR = '#52514e'     # target / bonus reference lines
    HEATMAP_CMAP = 'Blues'          # sequential, single hue

    # Other settings
    RANDOM_STATE = 42

def create_segments(data, segment_length_samples, overlap_samples):
    """Split a single round of continuous EEG signal into multiple segments"""
    if len(data) < segment_length_samples:
        return []

    segments = []
    start = 0
    step = segment_length_samples - overlap_samples

    while start + segment_length_samples <= len(data):
        segment = data[start:start + segment_length_samples]

        # ==========================================
        # === STUDENT PREPROCESSING HERE (Part 1)===
        # ==========================================
        # Time-domain cleaning of this segment only (no labels, no other segments):
        #   1. remove the DC offset (BrainLink sits around +40) and slow linear drift
        #   2. zero-phase notch at the mains frequency (60 Hz in Taiwan)
        # No band-pass and no artifact rejection: on Fp1 the eye-movement band
        # (<1 Hz) and the muscle band (>45 Hz) carry task information (reading in
        # Stroop vs. fixating in Focus vs. eyes closed in Relax).
        segment = np.nan_to_num(np.asarray(segment, dtype=float))
        segment = detrend(segment, type='linear')
        if Config.NOTCH_HZ:
            b_notch, a_notch = iirnotch(Config.NOTCH_HZ, Config.NOTCH_Q, fs=Config.SAMPLING_RATE)
            segment = filtfilt(b_notch, a_notch, segment)

        segments.append(segment)
        start += step

    return segments

def extract_features(segments):
    """
    Perform feature engineering on segments
    """
    features = []
    for seg in segments:
        # ==========================================
        # === STUDENT PREPROCESSING HERE (Part 2)===
        # ==========================================
        # Band analysis (頻段分析): Welch PSD -> power in each frequency band -> log10.
        # Absolute (not relative) power is used: in this dataset subject b13901016 has a
        # strong pulse artifact (~75 bpm) that dominates the 1-4 Hz band, so dividing by
        # the 1-45 Hz total distorts every relative band of that subject.
        eps = 1e-12
        fs = Config.SAMPLING_RATE
        nperseg = min(len(seg), int(Config.WELCH_WINDOW_SEC * fs))
        freqs, psd = welch(seg, fs=fs, window='hann', nperseg=nperseg,
                           noverlap=nperseg // 2, detrend='constant')

        # bins around 60 / 120 / 180 / 240 Hz (mains and its harmonics)
        w_mains = Config.MAINS_EXCLUDE_HZ
        mains = (((freqs + w_mains) % 60.0) < 2 * w_mains) & (freqs >= 60.0 - w_mains)

        def band_power(lo, hi):
            return psd[(freqs >= lo) & (freqs < hi) & ~mains].sum()

        feats = [np.log10(band_power(lo, hi) + eps) for lo, hi in Config.BANDS.values()]

        if Config.ADD_RELATIVE_POWER:
            total = band_power(1, 45) + eps
            feats += [np.log10(band_power(lo, hi) / total + eps)
                      for lo, hi in Config.RELATIVE_BANDS]

        if Config.ADD_TIME_FEATURES:
            # Amplitude distribution and waveform shape of the segment. Blinks and
            # saccades (reading in Stroop) give heavy tails, which the averaged
            # Welch spectrum cannot show.
            d1 = np.diff(seg)
            d2 = np.diff(d1)
            var0, var1, var2 = seg.var() + eps, d1.var() + eps, d2.var() + eps
            mobility = np.sqrt(var1 / var0)
            complexity = np.sqrt(var2 / var1) / mobility
            z = seg / np.sqrt(var0)
            feats += [
                np.log10(var0),
                np.log10(mobility),
                np.log10(complexity),
                np.log10(np.mean(z ** 4)),                              # kurtosis
                np.mean(z ** 3),                                        # skewness
                np.log10(np.percentile(np.abs(seg), 99) + eps),
                np.log10(1.4826 * np.median(np.abs(seg)) + eps),        # robust amplitude (MAD)
                np.mean(np.signbit(seg[:-1]) != np.signbit(seg[1:])),   # zero-crossing rate
            ]

        if Config.ADD_SPECTRAL_SHAPE:
            in_range = (freqs >= Config.SHAPE_RANGE[0]) & (freqs < Config.SHAPE_RANGE[1])
            p_norm = psd[in_range] / (psd[in_range].sum() + eps)
            feats += [
                np.sum(freqs[in_range] * p_norm),                                    # centroid (Hz)
                -np.sum(p_norm * np.log(p_norm + eps)) / np.log(in_range.sum()),     # entropy, 0..1
            ]

        current_feature = np.nan_to_num(np.array(feats, dtype=float))
        features.append(current_feature)

    return np.array(features)

def load_all_subjects():
    """Load round-based data for all subjects in the group"""
    all_features = []
    all_labels = []
    all_subjects = []

    if not os.path.exists(Config.DATASET_PATH):
        print(f"Error: Directory '{Config.DATASET_PATH}' not found")
        return None, None, None

    subject_folders = sorted([f.path for f in os.scandir(Config.DATASET_PATH) if f.is_dir()])

    if len(subject_folders) < 2:
        print("Error: Not enough subjects. At least 2 subject folders are required for cross-validation.")
        return None, None, None

    print(f"Found {len(subject_folders)} subjects. Loading data...")

    segment_length_samples = int(Config.SEGMENT_LENGTH * Config.SAMPLING_RATE)
    overlap_samples = int(segment_length_samples * Config.OVERLAP_RATIO)

    for subject_folder in subject_folders:
        subject_id = os.path.basename(subject_folder)

        # segments_by_class[k] holds every segment of class k for this subject
        segments_by_class = [[] for _ in Config.CLASS_NAMES]

        for class_idx, class_name in enumerate(Config.CLASS_NAMES):
            # task number in the file name is class_idx + 1 (_1_ / _2_ / _3_)
            pattern = os.path.join(subject_folder, f"*_{class_idx + 1}_*.txt")
            for file in sorted(glob.glob(pattern)):
                try:
                    data = np.loadtxt(file)
                    segs = create_segments(data, segment_length_samples, overlap_samples)
                    segments_by_class[class_idx].extend(segs)
                except Exception as e:
                    print(f"Error reading {file}: {e}")

        if any(len(segs) == 0 for segs in segments_by_class):
            print(f"Warning: Insufficient data for {subject_id}. Skipping.")
            continue

        # Extract features and build labels (0 = Relax, 1 = Focus, 2 = Stroop)
        subject_features = []
        subject_labels = []
        for class_idx, segs in enumerate(segments_by_class):
            feats = extract_features(segs)
            subject_features.append(feats)
            subject_labels.append(np.full(len(feats), class_idx))

        subject_features = np.vstack(subject_features)
        subject_labels = np.hstack(subject_labels)

        all_features.append(subject_features)
        all_labels.append(subject_labels)
        all_subjects.extend([subject_id] * len(subject_labels))

        counts = ", ".join(f"{len(segs)} {name}"
                           for name, segs in zip(Config.CLASS_NAMES, segments_by_class))
        print(f" - {subject_id}: Successfully loaded {counts} segments")

    if not all_features:
        return None, None, None

    return np.vstack(all_features), np.hstack(all_labels), all_subjects


class MultiModelBCIClassifier:
    """Wrapper class supporting multiple classifier evaluations"""
    def __init__(self, model_type='MLP'):
        self.model_type = model_type

        # Model Selection
        if model_type == 'MLP':
            self.model = MLPClassifier(
                hidden_layer_sizes=Config.HIDDEN_LAYERS,
                max_iter=Config.MAX_ITER,
                learning_rate_init=Config.LEARNING_RATE,
                alpha=Config.ALPHA,
                activation='relu',
                solver='adam',
                batch_size=32,
                early_stopping=True,
                random_state=Config.RANDOM_STATE
            )
        elif model_type == 'SVM':
            self.model = SVC(
                kernel=Config.SVM_KERNEL,
                C=Config.SVM_C,
                probability=True,
                random_state=Config.RANDOM_STATE
            )
        elif model_type == 'RF':
            self.model = RandomForestClassifier(
                n_estimators=Config.RF_ESTIMATORS,
                max_depth=Config.RF_MAX_DEPTH,
                random_state=Config.RANDOM_STATE
            )
        elif model_type == 'SelfSelected':
            # ==========================================
            # === STUDENT MODEL HERE ===================
            # ==========================================
            # Shrinkage LDA: one Gaussian per class with a shared covariance matrix,
            # so the decision boundaries are linear. With 21 subjects the linear
            # models generalise to a new subject better than the tree ensembles,
            # and LDA is deterministic and has no hyperparameter to tune.
            self.model = LinearDiscriminantAnalysis(
                solver=Config.LDA_SOLVER,
                shrinkage=Config.LDA_SHRINKAGE
            )
        else:
            raise ValueError(f"Unknown model type: {model_type}")

        self.scaler = StandardScaler()
        self.feature_selector = SelectKBest(f_classif, k=Config.N_FEATURES_SELECT) if Config.FEATURE_SELECTION else None

    def fit(self, X, y):
        if self.model is None:
            raise NotImplementedError("Model is currently blank (None).")

        X_scaled = self.scaler.fit_transform(X)
        if self.feature_selector is not None:
            self.feature_selector.k = min(Config.N_FEATURES_SELECT, X_scaled.shape[1])
            X_selected = self.feature_selector.fit_transform(X_scaled, y)
        else:
            X_selected = X_scaled

        self.model.fit(X_selected, y)
        return self

    def predict(self, X):
        if self.model is None:
            raise NotImplementedError("Model is currently blank (None).")

        X_scaled = self.scaler.transform(X)
        if self.feature_selector is not None:
            X_selected = self.feature_selector.transform(X_scaled)
        else:
            X_selected = X_scaled

        # ==========================================
        # === STUDENT POSTPROCESSING HERE ==========
        # ==========================================
        # Transductive adaptation to the held-out subject. Uses NO labels; it uses
        #   (a) the experimental design: every subject has the same number of
        #       Relax / Focus / Stroop blocks, so predicted class proportions are
        #       rescaled to 1/3 each (Sinkhorn balancing of the class probabilities);
        #   (b) self-training: the most confident segments of each predicted class
        #       train a shrinkage-LDA on this subject's own features, whose
        #       probabilities are mixed back in. This adapts to the subject's own
        #       amplitude level without ever seeing its labels.
        # The order of the rows in X is never used (no temporal smoothing).
        if Config.POSTPROC_BALANCE and hasattr(self.model, 'predict_proba') and len(X_selected) >= 6:
            classes = self.model.classes_
            n_cls = len(classes)

            def balance(P, iters=100):
                P = P.copy()
                for _ in range(iters):
                    P = P / (P.sum(axis=0, keepdims=True) + 1e-12) * (len(P) / n_cls)
                    P = P / (P.sum(axis=1, keepdims=True) + 1e-12)
                return P

            P = balance(self.model.predict_proba(X_selected))

            if Config.POSTPROC_SELF_TRAINING:
                for _ in range(Config.SELF_TRAIN_ROUNDS):
                    y_hat = P.argmax(axis=1)
                    conf = P.max(axis=1)
                    keep = np.zeros(len(P), dtype=bool)
                    for c in range(n_cls):
                        idx = np.where(y_hat == c)[0]
                        n_keep = max(2, int(Config.SELF_TRAIN_CONF_FRAC * len(idx)))
                        keep[idx[np.argsort(-conf[idx])[:n_keep]]] = True
                    if len(np.unique(y_hat[keep])) < n_cls:
                        break
                    lda = LinearDiscriminantAnalysis(solver='lsqr', shrinkage='auto')
                    Q = lda.fit(X_selected[keep], y_hat[keep]).predict_proba(X_selected)
                    P = balance(Config.SELF_TRAIN_WEIGHT * P + (1 - Config.SELF_TRAIN_WEIGHT) * Q)

            return classes[P.argmax(axis=1)]

        return self.model.predict(X_selected)


def leave_one_subject_out_validation(model_type, X, y, subjects):
    """Run LOSO cross-validation for one model on pre-loaded features."""
    n_classes = len(Config.CLASS_NAMES)
    unique_subjects = sorted(set(subjects))
    results = {'accuracies': [], 'confusion_matrices': [], 'subject_names': []}

    for test_subject in tqdm(unique_subjects, desc=f"LOSO ({model_type:12})", leave=False):
        train_mask = [s != test_subject for s in subjects]
        test_mask = [s == test_subject for s in subjects]

        X_train, X_test = X[train_mask], X[test_mask]
        y_train, y_test = y[train_mask], y[test_mask]

        classifier = MultiModelBCIClassifier(model_type=model_type)
        try:
            classifier.fit(X_train, y_train)
            y_pred = classifier.predict(X_test)
        except NotImplementedError:
            return None

        accuracy = accuracy_score(y_test, y_pred)
        cm = confusion_matrix(y_test, y_pred, labels=list(range(n_classes)))

        results['accuracies'].append(accuracy)
        results['confusion_matrices'].append(cm)
        results['subject_names'].append(test_subject)

    return results


# ==============================================================
#  Reporting: accuracy summary + confusion matrix
# ==============================================================

def per_class_metrics(cm):
    """
    Return recall, precision and F1 for every class from a confusion matrix.
    Rows of cm are the true labels, columns are the predicted labels, so
      recall_k    = cm[k, k] / sum(cm[k, :])
      precision_k = cm[k, k] / sum(cm[:, k])
    """
    cm = np.asarray(cm, dtype=float)
    tp = np.diag(cm)
    support = cm.sum(axis=1)      # number of true samples of each class
    predicted = cm.sum(axis=0)    # number of samples predicted as each class

    with np.errstate(divide='ignore', invalid='ignore'):
        recall = np.divide(tp, support, out=np.zeros_like(tp), where=support > 0)
        precision = np.divide(tp, predicted, out=np.zeros_like(tp), where=predicted > 0)
        denom = precision + recall
        f1 = np.divide(2 * precision * recall, denom, out=np.zeros_like(tp), where=denom > 0)

    return recall, precision, f1, support.astype(int), predicted.astype(int)


def format_summary(all_results, best_model_name):
    """Build the text summary (also written to results_summary.txt)."""
    lines = []
    lines.append("=" * 50)
    lines.append("Summary of Classification Results (LOSO):")
    for model_type, res in all_results.items():
        mean_acc = np.mean(res['accuracies'])
        std_acc = np.std(res['accuracies'])
        lines.append(f" - {model_type:12}: {mean_acc:.3f} +/- {std_acc:.3f}")

    best_results = all_results[best_model_name]
    best_acc = np.mean(best_results['accuracies'])
    lines.append("")
    lines.append(f"Best Performing Model: {best_model_name} with Accuracy {best_acc:.3f}")
    if best_acc >= Config.TARGET_ACCURACY:
        lines.append(f"  -> reached the {Config.TARGET_ACCURACY:.0%} target")
    else:
        lines.append(f"  -> below the {Config.TARGET_ACCURACY:.0%} target")

    # Accuracy of every model on every held-out subject
    lines.append("")
    lines.append("Accuracy per held-out subject:")
    subject_names = best_results['subject_names']
    header = f"{'Subject':<16}" + "".join(f"{m:>14}" for m in all_results)
    lines.append(header)
    for i, subject in enumerate(subject_names):
        row = f"{subject:<16}" + "".join(f"{all_results[m]['accuracies'][i]:>14.3f}"
                                         for m in all_results)
        lines.append(row)

    # Per-class report of the best model
    total_cm = np.sum(best_results['confusion_matrices'], axis=0)
    recall, precision, f1, support, predicted = per_class_metrics(total_cm)

    lines.append("")
    lines.append(f"Detailed Class Report for Best Model [{best_model_name}]:")
    for k, class_name in enumerate(Config.CLASS_NAMES):
        tp = int(total_cm[k, k])
        lines.append(f"[{class_name} Class]")
        lines.append(f"  - Accuracy (Recall): {recall[k]:.3f} ({tp}/{support[k]})")
        lines.append(f"  - Precision: {precision[k]:.3f} ({tp}/{predicted[k]})")
        lines.append(f"  - F1-score: {f1[k]:.3f}")
        lines.append("")

    # Confusion matrix of the best model
    lines.append(f"Overall Confusion Matrix [{best_model_name}] (rows = true, cols = predicted):")
    header = f"{'':<10}" + "".join(f"{name:>10}" for name in Config.CLASS_NAMES)
    lines.append(header)
    for k, class_name in enumerate(Config.CLASS_NAMES):
        row = f"{class_name:<10}" + "".join(f"{int(v):>10}" for v in total_cm[k])
        lines.append(row)

    return "\n".join(lines)


def plot_comparison_results(all_results, best_model_name):
    """
    all_results: dict mapping model_type to its LOSO validation results
    Produces a 2x2 figure:
      (a) mean accuracy of every model, with the LOSO standard deviation
      (b) per-subject accuracy of every model
      (c) confusion matrix of the best model, in counts
      (d) confusion matrix of the best model, row-normalized (per-class recall)
    """
    model_types = list(all_results.keys())
    mean_accuracies = [np.mean(all_results[m]['accuracies']) for m in model_types]
    std_accuracies = [np.std(all_results[m]['accuracies']) for m in model_types]
    # Color follows the model, not its rank, so the colors stay consistent
    # between the two panels and when a model is skipped.
    colors = [Config.MODEL_COLORS.get(m, Config.FALLBACK_COLOR) for m in model_types]

    best_results = all_results[best_model_name]
    subject_names = best_results['subject_names']
    class_names = Config.CLASS_NAMES

    fig, axes = plt.subplots(2, 2, figsize=(16, 12))
    fig.suptitle('BCI Model Classification Comparison - LOSO Results', fontsize=16)
    ax_models, ax_subjects, ax_cm, ax_cm_norm = axes.ravel()

    def style_axis(ax):
        """Recessive grid and axes, so that the bars carry the information."""
        ax.set_axisbelow(True)
        ax.yaxis.grid(True, color='#d9d8d3', linewidth=0.8)
        ax.xaxis.grid(False)
        ax.tick_params(length=0)
        for side in ('top', 'right', 'left'):
            ax.spines[side].set_visible(False)
        ax.spines['bottom'].set_color('#d9d8d3')

    # (a) Model comparison bar chart
    bars = ax_models.bar(model_types, mean_accuracies, yerr=std_accuracies,
                         width=0.6, color=colors,
                         error_kw=dict(ecolor=Config.REFERENCE_COLOR,
                                       capsize=4, lw=1.2))
    ax_models.set_title('Overall Mean Accuracy Comparison')
    ax_models.set_ylabel('Mean Accuracy')
    ax_models.set_ylim(0, 1)
    ax_models.axhline(y=Config.TARGET_ACCURACY, color=Config.REFERENCE_COLOR,
                      linestyle='--', linewidth=1.2,
                      label=f'Target: {Config.TARGET_ACCURACY:.2f}')
    ax_models.legend(frameon=False, fontsize=9)
    style_axis(ax_models)
    for bar, mean_acc, std_acc in zip(bars, mean_accuracies, std_accuracies):
        ax_models.text(bar.get_x() + bar.get_width() / 2.0, mean_acc + std_acc + 0.02,
                       f'{mean_acc:.3f}', ha='center', va='bottom',
                       fontweight='bold', color='#0b0b0b')

    # (b) Per-subject accuracy of every model (grouped bars)
    n_models = len(model_types)
    x = np.arange(len(subject_names))
    group_width = 0.78
    width = group_width / n_models
    for i, model_type in enumerate(model_types):
        offset = (i - (n_models - 1) / 2) * width
        ax_subjects.bar(x + offset, all_results[model_type]['accuracies'],
                        width * 0.92,  # small gap between adjacent bars
                        label=model_type, color=colors[i])
    ax_subjects.set_title('Accuracy by Held-out Subject (LOSO)')
    ax_subjects.set_ylabel('Accuracy')
    ax_subjects.set_xticks(x)
    ax_subjects.set_xticklabels(subject_names)
    ax_subjects.set_ylim(0, 1)
    ax_subjects.axhline(y=Config.TARGET_ACCURACY, color=Config.REFERENCE_COLOR,
                        linestyle='--', linewidth=1.2,
                        label=f'Target: {Config.TARGET_ACCURACY:.2f}')
    ax_subjects.legend(frameon=False, fontsize=9, ncol=n_models + 1,
                       loc='upper center', bbox_to_anchor=(0.5, -0.06))
    style_axis(ax_subjects)

    # (c) Confusion matrix of the best model, in counts
    total_cm = np.sum(best_results['confusion_matrices'], axis=0)
    sns.heatmap(total_cm, annot=True, fmt='d', cmap=Config.HEATMAP_CMAP, cbar=False,
                linewidths=2, linecolor='white',
                xticklabels=class_names, yticklabels=class_names, ax=ax_cm)
    ax_cm.set_title(f'Confusion Matrix - counts ({best_model_name})')
    ax_cm.set_xlabel('Predicted')
    ax_cm.set_ylabel('Actual')
    ax_cm.tick_params(length=0)

    # (d) Confusion matrix of the best model, row-normalized
    row_sums = total_cm.sum(axis=1, keepdims=True)
    with np.errstate(divide='ignore', invalid='ignore'):
        cm_norm = np.divide(total_cm, row_sums,
                            out=np.zeros(total_cm.shape, dtype=float),
                            where=row_sums > 0)
    sns.heatmap(cm_norm, annot=True, fmt='.2f', cmap=Config.HEATMAP_CMAP,
                vmin=0, vmax=1, cbar=False, linewidths=2, linecolor='white',
                xticklabels=class_names, yticklabels=class_names, ax=ax_cm_norm)
    ax_cm_norm.set_title(f'Confusion Matrix - row-normalized ({best_model_name})')
    ax_cm_norm.set_xlabel('Predicted')
    ax_cm_norm.set_ylabel('Actual')
    ax_cm_norm.tick_params(length=0)

    plt.tight_layout()
    plt.savefig(Config.FIGURE_NAME, dpi=300, bbox_inches='tight')
    plt.show()


def main():
    print("BCI EEG Classification - Evaluation")
    print("=" * 60)

    # Load the dataset once and reuse it for every model,
    # so that all models are compared on exactly the same features.
    X, y, subjects = load_all_subjects()
    if X is None:
        print("Validation aborted. Please check the dataset directory.")
        return
    print(f"Feature matrix: {X.shape[0]} segments x {X.shape[1]} features")

    models_to_evaluate = ['MLP', 'SVM', 'RF', 'SelfSelected']
    all_results = {}

    # Run Leave-One-Subject-Out validation
    for model_type in models_to_evaluate:
        print(f"\nRunning Cross-Validation for model: [{model_type}]...")
        results = leave_one_subject_out_validation(model_type, X, y, subjects)

        if results is None:
            if model_type == 'SelfSelected':
                print("[Info] 'SelfSelected' is blank/None. Skipping evaluation.")
                continue
            else:
                print(f"Validation failed for model {model_type}.")
                return

        all_results[model_type] = results
        mean_acc = np.mean(results['accuracies'])
        print(f"-> [{model_type}] Overall Mean Accuracy: {mean_acc:.3f}")

    if not all_results:
        print("No model was evaluated successfully.")
        return

    # Pick the best model by mean LOSO accuracy
    best_model_name = max(all_results,
                          key=lambda m: np.mean(all_results[m]['accuracies']))

    # Text summary (printed and saved for the report)
    summary = format_summary(all_results, best_model_name)
    print("\n" + summary)
    with open(Config.SUMMARY_NAME, 'w', encoding='utf-8') as f:
        f.write(summary + "\n")

    # Save comparison charts
    plot_comparison_results(all_results, best_model_name)
    print(f"\nResults saved in '{Config.FIGURE_NAME}' and '{Config.SUMMARY_NAME}'")


if __name__ == "__main__":
    main()
