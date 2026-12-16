"""BrainLink Lite raw EEG -> original MLP -> console + local dashboard + recording."""
import argparse
import json
from pathlib import Path
from queue import Empty
import sys
from threading import Event, Thread
import time

from threadpoolctl import threadpool_limits

from brainlink.acquisition import live, ports, replay, sdk_self_test
from brainlink.dashboard import serve
from brainlink.engine import Engine
from brainlink.model import Predictor
from brainlink.recording import Recorder
from brainlink.session import load_settings

ROOT = Path(__file__).resolve().parent


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--config', type=Path)
    ap.add_argument('--port', help='Actual Bluetooth serial port, e.g. COM4 or /dev/cu.…, or "auto" to find the headset')
    ap.add_argument('--list-ports', action='store_true')
    ap.add_argument('--check-sdk', action='store_true', help='No device access: native parser self-test')
    ap.add_argument('--model', type=Path, default=ROOT / 'models/mlp.joblib')
    ap.add_argument('--replay', type=Path, help='Replay one original EEG txt or recorded raw.csv')
    ap.add_argument('--speed', type=float, default=1, help='Replay speed; 0 = fast pipeline check')
    ap.add_argument('--no-dashboard', action='store_true')
    ap.add_argument('--http-port', type=int, default=8765)
    ap.add_argument('--duration', type=float, help='Stop after this many wall-clock seconds')
    ap.add_argument('--keep-open', action='store_true', help='Keep ended/error dashboard until Ctrl+C')
    ap.add_argument('--output', type=Path, default=ROOT / 'outputs')
    args = ap.parse_args()
    if args.list_ports:
        print(json.dumps(ports(), indent=2, ensure_ascii=False))
        return 0
    if args.check_sdk:
        print(json.dumps(sdk_self_test(ROOT / 'sdk'), indent=2))
        return 0
    if args.speed < 0 or (args.duration is not None and args.duration <= 0):
        ap.error('speed must be >= 0; duration must be > 0')
    # Live raw conversion is explicit and recorded. Replay values are already in training units.
    try:
        settings = load_settings(args.config, args.port)
    except ValueError as exc:
        ap.error(str(exc))
    if not args.replay and not settings['port']:
        ap.error('Use --list-ports, then specify --port or edit the platform config')
    predictor = Predictor(args.model)
    recorder = Recorder(args.output, {
        'mode': 'replay' if args.replay else 'live', 'settings': settings,
        'model': str(args.model.resolve()), 'model_metadata': predictor.meta,
        'replay_source': str(args.replay.resolve()) if args.replay else None,
        'raw_csv_units': 'device raw; scale/offset applied only before model input in live mode',
        'timestamp_note': 'live timestamps are host receive times, not device acquisition timestamps',
    })
    engine = Engine(predictor, recorder, settings, replay=bool(args.replay))
    stop, done = Event(), Event()
    server = None
    def source():
        try:
            if args.replay:
                replay(engine, stop, args.replay, args.speed)
            else:
                live(engine, stop, ROOT / 'sdk', settings)
        except Exception as exc:
            with engine.lock:
                engine.error = str(exc)
            try:
                recorder.write('error', {'message': str(exc), 'received_unix': time.time()})
            except RuntimeError:
                pass
        finally:
            done.set()
    worker = Thread(target=source, name='acquisition', daemon=True)
    started = time.monotonic()
    exit_code = 0
    try:
        if not args.no_dashboard:
            server = serve(engine, args.http_port)
            print(f'Dashboard: http://127.0.0.1:{server.server_port}', flush=True)
        print(f'Recording: {recorder.path}', flush=True)
        print('MLP: 12 s window / 2 s hop. Ctrl+C to stop.', flush=True)
        worker.start()
        previous_status = None
        with threadpool_limits(limits=1):
            while not done.is_set() or not engine.jobs.empty():
                if args.duration and time.monotonic() - started >= args.duration:
                    stop.set()
                try:
                    result = engine.process(engine.jobs.get(timeout=0.1))
                    if result:
                        print(json.dumps(result, ensure_ascii=False), flush=True)
                except Empty:
                    pass
                if recorder.error:
                    raise RuntimeError(f'Recording failed: {recorder.error}')
                view = engine.view()
                if view['status'] != previous_status:
                    print(f'Status: {view["status"]} ({view["buffer_samples"]}/{view["required_samples"]})', flush=True)
                    previous_status = view['status']
        engine.ended = True
        if engine.error:
            print(f'ERROR: {engine.error}', file=sys.stderr, flush=True)
            exit_code = 1
        if args.keep_open and server:
            print('Source ended. Dashboard remains open; Ctrl+C to close.', flush=True)
            while True:
                time.sleep(0.2)
    except KeyboardInterrupt:
        print('\nStopping…', flush=True)
    except Exception as exc:
        engine.error = str(exc)
        print(f'ERROR: {exc}', file=sys.stderr)
        exit_code = 1
    finally:
        stop.set()
        engine.cancel = True
        if worker.ident is not None:
            worker.join(timeout=3)
            if worker.is_alive():
                engine.error = 'Acquisition did not stop within 3 seconds'
                exit_code = 1
        engine.ended = True
        if server:
            server.shutdown()
            server.server_close()
        try:
            recorder.write('end', {'received_unix': time.time(), 'samples': engine.total,
                                    'error': engine.error, 'exit_code': exit_code})
        finally:
            recorder.close()
    return exit_code


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (ValueError, RuntimeError, OSError, KeyError) as exc:
        print(f'ERROR: {exc}', file=sys.stderr)
        sys.exit(1)
