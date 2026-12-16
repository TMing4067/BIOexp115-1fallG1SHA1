import importlib
import json
from pathlib import Path
import platform
import re
import sys
import time

import numpy as np
import serial
from serial.tools import list_ports


def ports():
    return [{'port': p.device, 'description': p.description, 'hwid': p.hwid}
            for p in list_ports.comports()]


# ---- automatic port detection ----
# A paired headset gets an *outgoing* Bluetooth serial port whose hardware id carries the
# headset's address (Windows: BTHENUM\{00001101-...}\...&<12 hex digits>_...). The *incoming*
# port Windows creates next to it has address 000000000000 and never receives data. Port numbers
# change when the headset is re-paired, so the port is found by listening for ThinkGear packets.
PROBE_SECONDS = 3.0           # listening time after the port is open (opening itself takes 1-5 s)
PROBE_MIN_PACKETS = 3
_BT_ADDRESS = re.compile(r'&([0-9A-F]{12})_', re.IGNORECASE)
_NAME_HINTS = ('brainlink', 'macrotellect', 'bluetooth', 'rfcomm', '藍牙', '蓝牙')


def count_thinkgear_packets(data):
    """Complete ThinkGear packets with a valid checksum: AA AA <len 1-169> <payload> <checksum>."""
    count, i, n = 0, 0, len(data)
    while i + 3 <= n:
        if data[i] != 0xAA or data[i + 1] != 0xAA:
            i += 1
            continue
        length = data[i + 2]
        end = i + 3 + length
        if length == 0 or length > 169 or end >= n:
            i += 1
            continue
        if (~sum(data[i + 3:end])) & 0xFF == data[end]:
            count += 1
            i = end + 1
        else:
            i += 1
    return count


def _probe_order(port):
    """Outgoing Bluetooth ports first, incoming Bluetooth ports (address 0) last."""
    hwid, desc = (port['hwid'] or '').upper(), (port['description'] or '').lower()
    match = _BT_ADDRESS.search(hwid)
    if 'BTHENUM' in hwid and match:
        return 0 if match.group(1) != '000000000000' else 3
    return 1 if any(h in desc for h in _NAME_HINTS) else 2


def probe_port(device, baudrate=115200, seconds=None):
    """Listen on one port (nothing is written). Returns (is_brainlink, detail)."""
    data = bytearray()
    try:
        with serial.Serial(device, baudrate, timeout=0.2) as stream:
            stream.reset_input_buffer()
            deadline = time.monotonic() + (PROBE_SECONDS if seconds is None else seconds)
            while time.monotonic() < deadline:
                data += stream.read(512)
                if count_thinkgear_packets(data) >= PROBE_MIN_PACKETS:
                    return True, f'BrainLink data ({len(data)} bytes)'
                if len(data) > 65536:
                    break
    except (serial.SerialException, OSError) as exc:
        text = str(exc)
        if 'PermissionError' in text or 'Access is denied' in text or 'denied' in text.lower():
            return False, 'in use by another program'
        return False, f'cannot open ({text})'
    if not data:
        return False, 'no data'
    return False, f'{len(data)} bytes, not BrainLink packets'


def find_brainlink_port(baudrate=115200, progress=None, stop=None):
    """Probe every serial port (outgoing Bluetooth ports first) for a live BrainLink stream.
    Returns (port or None, [(port, detail), ...]). progress(text) is called before each probe."""
    report = []
    for p in sorted(ports(), key=_probe_order):
        if stop is not None and stop.is_set():
            break
        if progress:
            progress(f'  {p["port"]} ({p["description"]})...')
        ok, detail = probe_port(p['port'], baudrate)
        report.append((p['port'], detail))
        if ok:
            return p['port'], report
    return None, report


def _not_found_message(report):
    return ('BrainLink not found (' + ('; '.join(f'{p}: {d}' for p, d in report) or 'no serial ports') +
            '). Turn the headset on, check it is paired, and close other programs '
            'using its port (e.g. 115-1_brainlink.exe)')


SEARCH_RETRY_SECONDS = 3.0
SILENT_RECONNECT_SECONDS = 10.0     # wait_for_headset: no bytes for this long = headset gone


def search_headset(engine, stop, settings, wait):
    """Port of the headset, or None when stopped. wait=False: raise if it is not found;
    wait=True: keep searching (engine.searching tells the game why it is not connected yet)."""
    print('Looking for the BrainLink headset on all serial ports...', flush=True)
    engine.searching = engine.searching or 'scanning'
    last = None
    while not stop.is_set():
        port, report = find_brainlink_port(settings['baudrate'], progress=lambda t: print(t, flush=True),
                                           stop=stop)
        if port:
            print(f'BrainLink found on {port}', flush=True)
            return port
        if stop.is_set():
            break
        if not wait:
            raise RuntimeError(_not_found_message(report))
        engine.searching = ('busy' if any(d == 'in use by another program' for _, d in report)
                            else 'not_found')
        if report != last:
            print(_not_found_message(report) + f'. Searching again every {SEARCH_RETRY_SECONDS:g} s...',
                  flush=True)
            last = report
        stop.wait(SEARCH_RETRY_SECONDS)
    return None


def load_sdk(root):
    if sys.version_info[:2] != (3, 11):
        raise RuntimeError('Bundled BrainLinkParser requires Python 3.11')
    system, machine = platform.system(), platform.machine().lower()
    if system == 'Darwin' and machine == 'arm64':
        folder, name = 'mac_arm64', 'BrainLinkParser.so'
    elif system == 'Windows' and machine in ('amd64', 'x86_64'):
        folder, name = 'windows_x64', 'BrainLinkParser.pyd'
    else:
        raise RuntimeError(f'No bundled SDK for {system}/{machine}; need Mac ARM64 or Windows x64')
    path = Path(root) / folder / name
    if not path.is_file():
        raise RuntimeError(f'Missing SDK: {path}')
    sys.path.insert(0, str(path.parent))
    try:
        return importlib.import_module('BrainLinkParser').BrainLinkParser
    except (ImportError, OSError) as exc:
        raise RuntimeError(f'SDK import failed: {exc}. Check Python 3.11 architecture.') from exc


def sdk_self_test(root):
    """Exercise the native parser without opening Bluetooth or sending any device command."""
    cls = load_sdk(root)
    received = []
    parser = cls(None, None, None, None, received.append)
    payload = bytes([0x80, 0x02, 0x00, 0x7b])  # ThinkGear raw sample = 123
    packet = bytes([0xaa, 0xaa, len(payload)]) + payload + bytes([(~sum(payload)) & 0xff])
    parser.parse(packet[:3])
    parser.parse(packet[3:])
    if received != [123]:
        raise RuntimeError(f'SDK packet self-test failed: {received}')
    return {'sdk_import': 'ok', 'fragmented_raw_packet': 'ok', 'sample': received[0]}


def live(engine, stop, root, settings):
    """Read the headset until stop is set. settings['port'] = 'auto' finds it first; with
    settings['wait_for_headset'] (game_bridge.py started by the game) it also keeps searching
    until the headset is on, and searches again when the connection is lost."""
    cls = load_sdk(root)
    # Callback positional order matches upstream README.
    parser = cls(engine.on_eeg, None, None, None, engine.on_raw)
    port = settings.get('port')
    if not port:
        raise ValueError('Set a port in config or pass --port; use --list-ports first')
    auto = str(port).lower() == 'auto'
    wait = auto and bool(settings.get('wait_for_headset'))
    while not stop.is_set():
        if auto:
            port = search_headset(engine, stop, settings, wait)
            if port is None:
                return
            settings['port'] = port
        try:
            with open_port(port, settings['baudrate'], stop) as stream:
                engine.searching = None
                last_data = time.monotonic()
                while not stop.is_set():
                    chunk = stream.read(max(1, min(stream.in_waiting, 4096)))
                    if chunk:
                        parser.parse(chunk)
                        last_data = time.monotonic()
                    elif wait and time.monotonic() - last_data > SILENT_RECONNECT_SECONDS:
                        raise OSError(f'no data for {SILENT_RECONNECT_SECONDS:g} s')
        except (serial.SerialException, OSError, RuntimeError) as exc:
            if not wait or stop.is_set():
                raise
            engine.searching = 'lost'
            print(f'Lost the headset on {port} ({exc}); searching again...', flush=True)
            continue
        return


OPEN_RETRY_SECONDS = 15.0


def open_port(port, baudrate, stop=None, retry_seconds=None):
    """Open the headset's port, retrying for a while: right after a Bluetooth serial port is
    closed (e.g. by the detection probe) or the headset is switched on, Windows can refuse to
    reopen it for a few seconds (OSError 1168 'element not found', semaphore timeout).
    A port held by another program fails at once."""
    deadline = time.monotonic() + (OPEN_RETRY_SECONDS if retry_seconds is None else retry_seconds)
    while True:
        try:
            return serial.Serial(port, baudrate, timeout=0.2)
        except (serial.SerialException, OSError) as exc:
            text = str(exc)
            if 'PermissionError' in text or 'denied' in text.lower():
                raise RuntimeError(f'{port} is in use by another program (e.g. 115-1_brainlink.exe); '
                                   'close it and try again') from exc
            if time.monotonic() >= deadline or (stop is not None and stop.is_set()):
                raise
            if stop is not None:
                stop.wait(1.0)
            else:
                time.sleep(1.0)


def read_samples(path):
    path = Path(path)
    if path.suffix.lower() == '.csv':
        values = np.genfromtxt(path, delimiter=',', names=True, encoding='utf-8')
        if 'raw' not in (values.dtype.names or ()):
            raise ValueError('Replay CSV must contain a raw column')
        raw = np.atleast_1d(values['raw'])
        session = path.with_name('session.json')
        if not session.exists():
            raise ValueError('Recorded CSV requires its session.json to recover raw scaling')
        meta = json.loads(session.read_text(encoding='utf-8'))
        if meta['mode'] == 'live':
            raw = raw * meta['settings']['raw_scale'] + meta['settings']['raw_offset']
    else:
        raw = np.loadtxt(path)
    if raw.ndim != 1 or len(raw) == 0 or not np.all(np.isfinite(raw)):
        raise ValueError('Replay needs one finite raw column; use one recording/round at a time')
    return raw


def replay(engine, stop, path, speed):
    """path: one file, or a list of files played back to back (the joins are not real
    transitions, so windows across a join are only useful for a pipeline demo)."""
    paths = path if isinstance(path, (list, tuple)) else [path]
    raw = np.concatenate([read_samples(p) for p in paths])
    base_mono, base_unix = time.monotonic(), time.time()
    for i, value in enumerate(raw):
        if stop.is_set():
            break
        elapsed = i / engine.cfg.sampling_rate
        if speed > 0 and stop.wait(max(0, base_mono + elapsed / speed - time.monotonic())):
            break
        # File sample clock: replay is a pipeline test, not a test of live packet timing.
        engine.on_raw(value, base_mono + elapsed, base_unix + elapsed)
