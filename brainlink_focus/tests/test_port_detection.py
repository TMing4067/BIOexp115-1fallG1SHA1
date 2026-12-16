"""Automatic BrainLink port detection (brainlink.acquisition.find_brainlink_port) with fake ports:
no Bluetooth or serial device is opened."""
from pathlib import Path
import sys
import threading
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

import serial  # noqa: E402

from brainlink import acquisition  # noqa: E402


def packet(value):
    payload = bytes([0x80, 0x02, (value >> 8) & 0xFF, value & 0xFF])     # ThinkGear raw sample
    return bytes([0xAA, 0xAA, len(payload)]) + payload + bytes([(~sum(payload)) & 0xFF])


STREAM = b''.join(packet(v) for v in range(40))
# Windows names both Bluetooth ports alike; only the hardware id tells them apart
PORTS = [
    {'port': 'COM1', 'description': 'Communications Port (COM1)', 'hwid': 'ACPI\\PNP0501\\0'},
    {'port': 'COM5', 'description': '透過藍牙連結的標準序列 (COM5)',
     'hwid': 'BTHENUM\\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&0000\\7&7DB253D&2&000000000000_00000018'},
    {'port': 'COM4', 'description': '透過藍牙連結的標準序列 (COM4)',
     'hwid': 'BTHENUM\\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&0002\\7&7DB253D&2&5C3616346390_C00000000'},
]


class FakeSerial:
    """behaviour per device: bytes to stream, b'' for silence, or an exception to raise on open."""
    behaviour = {}
    opened = []

    def __init__(self, device, baudrate, timeout):
        FakeSerial.opened.append(device)
        b = self.behaviour[device]
        if isinstance(b, Exception):
            raise b
        self.data = bytearray(b)

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False

    def reset_input_buffer(self):
        pass

    def read(self, n):
        chunk, self.data = bytes(self.data[:n]), self.data[n:]
        return chunk

    def write(self, data):
        raise AssertionError('detection must never write to a port')


def detect(behaviour):
    FakeSerial.behaviour, FakeSerial.opened = behaviour, []
    with mock.patch.object(acquisition, 'ports', return_value=PORTS), \
            mock.patch.object(acquisition.serial, 'Serial', FakeSerial), \
            mock.patch.object(acquisition, 'PROBE_SECONDS', 0.05):
        return acquisition.find_brainlink_port()


class PacketCountTests(unittest.TestCase):
    def test_counts_only_packets_with_a_valid_checksum(self):
        self.assertEqual(acquisition.count_thinkgear_packets(STREAM), 40)
        bad = bytearray(packet(7))
        bad[-1] ^= 0xFF
        self.assertEqual(acquisition.count_thinkgear_packets(bytes(bad) * 5), 0)
        self.assertEqual(acquisition.count_thinkgear_packets(b'\xaa\xaa' * 50), 0)   # sync bytes alone
        self.assertEqual(acquisition.count_thinkgear_packets(STREAM[5:-3]), 38)     # cut mid-packet


class DetectionTests(unittest.TestCase):
    def test_finds_the_streaming_port_and_tries_outgoing_bluetooth_first(self):
        port, report = detect({'COM1': b'', 'COM5': b'', 'COM4': STREAM})
        self.assertEqual(port, 'COM4')
        self.assertEqual(FakeSerial.opened, ['COM4'])
        self.assertEqual(report[0][0], 'COM4')

    def test_reports_why_each_port_failed(self):
        denied = serial.SerialException(
            "could not open port 'COM4': PermissionError(13, 'Access is denied.', None, 5)")
        port, report = detect({'COM1': b'', 'COM5': b'', 'COM4': denied})
        self.assertIsNone(port)
        self.assertEqual(dict(report), {'COM4': 'in use by another program', 'COM1': 'no data',
                                        'COM5': 'no data'})
        self.assertEqual(FakeSerial.opened, ['COM4', 'COM1', 'COM5'])   # incoming BT port last

    def test_other_serial_data_is_not_mistaken_for_brainlink(self):
        port, report = detect({'COM1': b'hello\r\n' * 100, 'COM5': b'', 'COM4': b'\xaa\xaa' * 100})
        self.assertIsNone(port)
        self.assertIn('not BrainLink packets', dict(report)['COM1'])

    def test_live_with_auto_port_uses_the_detected_port(self):
        settings = {'port': 'auto', 'baudrate': 115200}
        opened = []

        class StopAfterOpen(Exception):
            pass

        def fake_serial(device, baudrate, timeout):
            opened.append(device)
            raise StopAfterOpen()
        with mock.patch.object(acquisition, 'find_brainlink_port', return_value=('COM4', [])), \
                mock.patch.object(acquisition, 'load_sdk', return_value=lambda *a: None), \
                mock.patch.object(acquisition.serial, 'Serial', fake_serial), \
                mock.patch('builtins.print'):
            with self.assertRaises(StopAfterOpen):
                acquisition.live(mock.Mock(), threading.Event(), ROOT / 'sdk', settings)
        self.assertEqual(opened, ['COM4'])
        self.assertEqual(settings['port'], 'COM4')

    def test_open_retries_while_windows_releases_the_bluetooth_link(self):
        attempts = []

        def flaky(device, baudrate, timeout):
            attempts.append(device)
            if len(attempts) < 3:
                raise serial.SerialException(f"could not open port '{device}': OSError(22, 'Element not found.', None, 1168)")
            return 'stream'
        with mock.patch.object(acquisition.serial, 'Serial', flaky), mock.patch.object(acquisition.time, 'sleep'):
            self.assertEqual(acquisition.open_port('COM4', 115200), 'stream')
        self.assertEqual(len(attempts), 3)

    def test_open_fails_at_once_when_another_program_holds_the_port(self):
        attempts = []

        def held(device, baudrate, timeout):
            attempts.append(device)
            raise serial.SerialException(f"could not open port '{device}': PermissionError(13, 'Access is denied.', None, 5)")
        with mock.patch.object(acquisition.serial, 'Serial', held):
            with self.assertRaisesRegex(RuntimeError, 'in use by another program'):
                acquisition.open_port('COM4', 115200)
        self.assertEqual(len(attempts), 1)

    def test_live_with_auto_port_explains_failure(self):
        report = [('COM4', 'in use by another program'), ('COM5', 'no data')]
        with mock.patch.object(acquisition, 'find_brainlink_port', return_value=(None, report)), \
                mock.patch.object(acquisition, 'load_sdk', return_value=lambda *a: None), \
                mock.patch('builtins.print'):
            with self.assertRaisesRegex(RuntimeError, 'COM4: in use by another program'):
                acquisition.live(mock.Mock(), threading.Event(), ROOT / 'sdk', {'port': 'auto', 'baudrate': 115200})


class StreamThenFail:
    """An open port that delivers `data`, then raises on read (headset switched off)."""
    def __init__(self, data, stop, stop_after=False):
        self.data, self.stop, self.stop_after = bytearray(data), stop, stop_after

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False

    @property
    def in_waiting(self):
        return len(self.data)

    def read(self, n):
        if not self.data:
            if self.stop_after:
                self.stop.set()
                return b''
            raise serial.SerialException('ClearCommError failed (device disconnected)')
        chunk, self.data = bytes(self.data[:n]), self.data[n:]
        return chunk


class WaitForHeadsetTests(unittest.TestCase):
    """game_bridge.py --wait-for-headset (started by the game): search until found, reconnect."""

    def run_live(self, searches, streams):
        stop, engine, parsed, seen = threading.Event(), mock.Mock(), [], []
        engine.searching = None
        settings = {'port': 'auto', 'baudrate': 115200, 'wait_for_headset': True}
        searches = list(searches)

        def fake_find(baudrate, progress=None, stop=None):
            seen.append(engine.searching)
            return searches.pop(0)

        def fake_open(port, baudrate, stop_event=None):
            return streams.pop(0)(stop)

        class Parser:
            def __init__(self, *callbacks):
                pass

            def parse(self, chunk):
                parsed.append(chunk)
        with mock.patch.object(acquisition, 'find_brainlink_port', side_effect=fake_find),                 mock.patch.object(acquisition, 'open_port', side_effect=fake_open),                 mock.patch.object(acquisition, 'load_sdk', return_value=Parser),                 mock.patch.object(acquisition, 'SEARCH_RETRY_SECONDS', 0.01),                 mock.patch('builtins.print'):
            acquisition.live(engine, stop, ROOT / 'sdk', settings)
        return engine, b''.join(parsed), seen, settings

    def test_keeps_searching_until_the_headset_is_on_then_reconnects_after_losing_it(self):
        busy = (None, [('COM4', 'in use by another program'), ('COM5', 'no data')])
        off = (None, [('COM4', 'no data'), ('COM5', 'no data')])
        engine, data, seen, settings = self.run_live(
            [busy, off, ('COM4', []), ('COM4', [])],
            [lambda stop: StreamThenFail(STREAM[:50], stop),
             lambda stop: StreamThenFail(STREAM[50:], stop, stop_after=True)])
        self.assertEqual(data, STREAM)                      # both connections were read
        self.assertEqual(seen, ['scanning', 'busy', 'not_found', 'lost'])   # what the game is told
        self.assertIsNone(engine.searching)                 # connected again at the end
        self.assertEqual(settings['port'], 'COM4')

    def test_a_silent_port_counts_as_lost(self):
        class Silent(StreamThenFail):
            def read(self, n):
                return b''
        with mock.patch.object(acquisition, 'SILENT_RECONNECT_SECONDS', 0.05):
            engine, data, seen, _ = self.run_live(
                [('COM4', []), ('COM4', [])],
                [lambda stop: Silent(b'', stop), lambda stop: StreamThenFail(STREAM, stop, stop_after=True)])
        self.assertEqual(seen, ['scanning', 'lost'])
        self.assertEqual(data, STREAM)

    def test_engine_reports_searching_until_connected(self):
        from brainlink.engine import Engine
        predictor = mock.Mock()
        predictor.cfg.window_samples, predictor.cfg.hop_seconds, predictor.classes = 3072, 0.5, ['Relax', 'Focus']
        engine = Engine(predictor, mock.Mock(), {'stale_seconds': 2, 'signal_timeout_seconds': 3})
        engine.searching = 'busy'
        view = engine.view()
        self.assertEqual((view['status'], view['searching']), ('searching', 'busy'))
        engine.searching = None
        self.assertEqual(engine.view()['status'], 'waiting_for_signal_status')


if __name__ == '__main__':
    unittest.main()
