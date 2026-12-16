"""One writer thread; bounded memory, explicit failure rather than silent raw loss."""
import csv
from datetime import datetime, timezone
import json
from pathlib import Path
from queue import Full, Queue
from threading import Thread
import time
import uuid


class Recorder:
    def __init__(self, root, metadata, classes=('Relax', 'Focus', 'Stroop'), extra_columns=()):
        self.classes, self.extra_columns = list(classes), list(extra_columns)
        stamp = datetime.now().strftime('%Y%m%d_%H%M%S')
        self.path = Path(root) / f'session_{stamp}_{uuid.uuid4().hex[:8]}'
        self.path.mkdir(parents=True, exist_ok=False)
        (self.path / 'session.json').write_text(json.dumps({
            'started_utc': datetime.now(timezone.utc).isoformat(), **metadata},
            ensure_ascii=False, indent=2), encoding='utf-8')
        self.queue = Queue(maxsize=65536)
        self.error = None
        self.thread = Thread(target=self._run, name='recording', daemon=True)
        self.thread.start()

    def write(self, kind, data):
        if self.error:
            raise RuntimeError(f'Recording failed: {self.error}')
        try:
            self.queue.put_nowait((kind, data))
        except Full as exc:
            raise RuntimeError('Recording queue full; stopped to avoid unreported data loss') from exc

    def _run(self):
        try:
            with (self.path / 'raw.csv').open('w', newline='', encoding='utf-8') as raw, \
                 (self.path / 'events.jsonl').open('w', encoding='utf-8') as events, \
                 (self.path / 'predictions.csv').open('w', newline='', encoding='utf-8') as pred:
                rw, pw = csv.writer(raw), csv.writer(pred)
                rw.writerow(['sample_index', 'received_unix', 'received_monotonic', 'raw'])
                pw.writerow(['sample_index', 'window_end_unix', 'status', 'state', 'confidence',
                             *self.classes, *self.extra_columns, 'estimated_hz', 'inference_ms'])
                last_flush = time.monotonic()
                while True:
                    item = self.queue.get()
                    if item is None:
                        break
                    kind, d = item
                    if kind == 'raw':
                        rw.writerow(d)
                    else:
                        events.write(json.dumps({'kind': kind, **d}, ensure_ascii=False, allow_nan=False) + '\n')
                        if kind == 'prediction':
                            pw.writerow([d[k] for k in ['sample_index', 'window_end_unix', 'status',
                                         'state', 'confidence']] +
                                        [d['probabilities'][k] for k in self.classes] +
                                        [d[k] for k in self.extra_columns] +
                                        [d['estimated_hz'], d['inference_ms']])
                    if time.monotonic() - last_flush > 1:
                        for f in (raw, events, pred):
                            f.flush()
                        last_flush = time.monotonic()
        except Exception as exc:
            self.error = exc

    def close(self):
        while self.thread.is_alive():
            try:
                self.queue.put(None, timeout=0.2)
                break
            except Full:
                continue
        self.thread.join()
        if self.error:
            raise RuntimeError(f'Recording failed: {self.error}')
