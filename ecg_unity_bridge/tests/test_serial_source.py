"""序列埠來源（Arduino → COM 埠）與遊戲用純文字訊息的測試，不需要實體硬體。"""
import unittest

from ecg_bridge.bridge import UDPOutput
from ecg_bridge.sources import SerialSource, find_arduino_port, synthetic_sample


class FakeSerial:
    """最小的序列埠替身：依序把預先準備好的位元組交出去。"""

    def __init__(self, data=b"", chunk=7):
        self.data, self.chunk, self.pos, self.closed = bytearray(data), chunk, 0, False

    def feed(self, data):
        self.data.extend(data)

    @property
    def in_waiting(self):
        return min(self.chunk, len(self.data) - self.pos)

    def read(self, n):
        out = bytes(self.data[self.pos:self.pos + n])
        self.pos += len(out)
        return out

    def reset_input_buffer(self):
        self.pos = len(self.data)

    def close(self):
        self.closed = True


def ascii_stream(values):
    return "".join(f"{v}\r\n" for v in values).encode("ascii")


def packet_stream(values, start_seq=0):
    out = bytearray()
    for i, v in enumerate(values):
        seq = (start_seq + i) & 0x7F
        out += bytes([0x80 | seq, (v >> 7) & 0x7F, v & 0x7F])
    return bytes(out)


def drain(source, limit=20000):
    """一直讀到資料用完，回傳 (樣本, 遺失數, 損壞數)。"""
    values, lost, corrupt = [], 0, 0
    for _ in range(limit):
        if not source.ser.in_waiting:
            break
        batch = source.read()
        values += batch.samples
        lost += batch.lost
        corrupt += batch.corrupt
    return values, lost, corrupt


def open_source(data, fmt="ascii", chunk=7, skip_first_line=False, **kwargs):
    fake = FakeSerial(b"", chunk)
    source = SerialSource(1000, "FAKE", fmt=fmt, reset_wait_s=0, poll_ms=0,
                          open_serial=lambda *_: fake, **kwargs)
    source.__enter__()                  # 其中會呼叫 reset_input_buffer
    source.skip_first_line = skip_first_line
    fake.feed(data)                     # 開埠後才開始有資料進來
    return source, fake


class AsciiFormatTests(unittest.TestCase):
    def test_values_converted_to_volts(self):
        source, _ = open_source(ascii_stream([0, 512, 1023]))
        values, lost, corrupt = drain(source)
        self.assertEqual((lost, corrupt), (0, 0))
        self.assertAlmostEqual(values[0], 0.0)
        self.assertAlmostEqual(values[1], 512 * 5.0 / 1023)
        self.assertAlmostEqual(values[2], 5.0)

    def test_arbitrary_chunk_boundaries_and_partial_tail(self):
        expected = [(i * 7) % 1024 for i in range(500)]
        for chunk in (1, 3, 64):
            source, _ = open_source(ascii_stream(expected), chunk=chunk)
            values, _, corrupt = drain(source)
            self.assertEqual(len(values), len(expected), chunk)
            self.assertEqual(corrupt, 0, chunk)
            self.assertAlmostEqual(values[7], expected[7] * 5.0 / 1023)

    def test_garbage_and_out_of_range_counted_as_corrupt_not_samples(self):
        data = b"100\n\n5000\nabc\n200\n\xff\xfe\n300\n"
        source, _ = open_source(data)
        values, lost, corrupt = drain(source)
        self.assertEqual(len(values), 3)      # 100、200、300
        self.assertEqual(corrupt, 3)          # 5000 超出範圍、abc、非 ASCII
        self.assertEqual(lost, 0)             # ASCII 格式無法偵測遺失

    def test_first_partial_line_is_skipped_after_open(self):
        # 開埠的瞬間可能落在某一行中間，例如 "123" 只收到 "23"
        source, _ = open_source(b"23\n400\n500\n", skip_first_line=True)
        values, _, corrupt = drain(source)
        self.assertEqual(len(values), 2)
        self.assertEqual(corrupt, 0)

    def test_index_advances_and_batches_are_contiguous(self):
        source, _ = open_source(ascii_stream(list(range(300))), chunk=5)
        expected_start, total = 0, 0
        for _ in range(500):
            if not source.ser.in_waiting:
                break
            batch = source.read()
            self.assertEqual(batch.start_index, expected_start)
            expected_start += len(batch.samples)
            total += len(batch.samples)
        self.assertEqual(total, 300)


class PacketFormatTests(unittest.TestCase):
    def test_full_stream_decodes_exactly(self):
        expected = [(i * 37) & 0x3FF for i in range(300)]
        source, _ = open_source(packet_stream(expected), fmt="packet", chunk=11)
        values, lost, corrupt = drain(source)
        self.assertEqual((lost, corrupt), (0, 0))
        self.assertEqual(len(values), 300)
        self.assertAlmostEqual(values[5], expected[5] * 5.0 / 1023)

    def test_dropped_packets_are_reported_as_lost(self):
        expected = list(range(200))
        stream = packet_stream(expected)
        broken = stream[:30] + stream[45:]          # 整整掉 5 筆封包
        source, _ = open_source(broken, fmt="packet")
        values, lost, _ = drain(source)
        self.assertEqual(lost, 5)
        self.assertEqual(len(values), 195)

    def test_lost_samples_keep_the_timeline_correct(self):
        """掉資料時 index 仍要前進，否則 R-R 間隔會被壓縮、BPM 偏高。"""
        stream = packet_stream(list(range(100)))
        source, _ = open_source(stream[:30] + stream[45:], fmt="packet")
        drain(source)
        self.assertEqual(source.index, 100)         # 95 筆收到 + 5 筆遺失

    def test_resynchronises_after_a_lost_byte(self):
        expected = list(range(150))
        stream = packet_stream(expected)
        source, _ = open_source(stream[:60] + stream[61:], fmt="packet")
        values, _, corrupt = drain(source)
        self.assertGreater(corrupt, 0)
        self.assertEqual(values[-1], expected[-1] * 5.0 / 1023)


class ScalingTests(unittest.TestCase):
    def test_3v3_board_with_12_bit_adc(self):
        source, _ = open_source(ascii_stream([0, 4095]), vref_v=3.3, adc_max=4095)
        values, _, _ = drain(source)
        self.assertAlmostEqual(values[0], 0.0)
        self.assertAlmostEqual(values[1], 3.3)


class GameTextTests(unittest.TestCase):
    def test_heartbeat_with_valid_rr_carries_bpm(self):
        self.assertEqual(UDPOutput.game_line(
            dict(type="heartbeat", rr_valid=True, bpm=75.04)), "beat 75.0")

    def test_first_beat_without_rr_sends_bare_beat(self):
        # bpm = 0 代表「未知」；送出去會被遊戲夾到 30 BPM，所以只能送 beat。
        self.assertEqual(UDPOutput.game_line(
            dict(type="heartbeat", rr_valid=False, bpm=0.0)), "beat")

    def test_status_never_triggers_a_beat(self):
        # 狀態封包只送 ecg <state> <source>，遊戲用來顯示與回傳 quit，不是心跳
        line = UDPOutput.game_line(
            dict(type="status", state="tracking", source="serial", rr_valid=True, bpm=75.0))
        self.assertEqual(line, "ecg tracking serial")
        self.assertEqual(UDPOutput.game_line(dict(type="status", state="warmup")), "ecg warmup")

    def test_auto_port_picks_the_single_usb_arduino(self):
        ports = [
            dict(device="COM3", description="Standard Serial over Bluetooth link (COM3)",
                 hwid="BTHENUM\\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&0002\\7&2C&0&C4BE84A1B2C3_C00000000"),
            dict(device="COM5", description="USB-SERIAL CH340 (COM5)", hwid="USB VID:PID=1A86:7523 SER= LOCATION=1-2"),
            dict(device="COM1", description="Communications Port (COM1)", hwid="ACPI\\PNP0501\\0"),
        ]
        self.assertEqual(find_arduino_port(ports), "COM5")

    def test_auto_port_never_takes_a_bluetooth_port(self):
        ports = [dict(device="COM3", description="Standard Serial over Bluetooth link (COM3)",
                      hwid="BTHENUM\\{00001101}_LOCALMFG&0002\\7&2C&0&C4BE84A1B2C3_C00000000")]
        with self.assertRaisesRegex(ValueError, "找不到 USB 連接的 Arduino"):
            find_arduino_port(ports)

    def test_auto_port_refuses_to_guess_between_two_arduinos(self):
        ports = [dict(device="COM5", description="Arduino Uno", hwid="USB VID:PID=2341:0043 SER=1"),
                 dict(device="COM6", description="Arduino Uno", hwid="USB VID:PID=2341:0043 SER=2")]
        with self.assertRaisesRegex(ValueError, "COM5、COM6"):
            find_arduino_port(ports)

    def test_game_text_can_be_disabled(self):
        output = UDPOutput("127.0.0.1", 5005, game_text=False)
        try:
            self.assertFalse(output.game_text)
        finally:
            output.close()


class SyntheticEcgThroughSerialTests(unittest.TestCase):
    """用合成 ECG 走完整條序列埠路徑：ADC 整數 → 電壓 → 偵測器 → 心跳。"""

    def test_detects_beats_at_the_expected_rate(self):
        from ecg_bridge.detector import QRSDetector
        fs, bpm, seconds = 1000, 75.0, 12
        # 合成訊號中心 1.65 V、振幅 0.6 V，換算成 10 位元 / 5 V 的 ADC 整數
        counts = [max(0, min(1023, round(synthetic_sample(i / fs, bpm) / 5.0 * 1023)))
                  for i in range(fs * seconds)]
        source, _ = open_source(ascii_stream(counts), chunk=64)
        detector = QRSDetector(fs=fs, warmup_s=2.0, min_peak_v=0.03)
        beats = []
        while source.ser.in_waiting:
            batch = source.read()
            for offset, value in enumerate(batch.samples):
                beat = detector.step(batch.start_index + offset, value)
                if beat is not None:
                    beats.append(beat)
        self.assertGreaterEqual(len(beats), 10)
        # 由 R 波樣本位置算回 R-R 間隔（毫秒），確認和合成的 75 BPM 相符
        rr = [(b.sample_index - a.sample_index) * 1000 / fs for a, b in zip(beats, beats[1:])]
        self.assertGreater(len(rr), 8)
        self.assertAlmostEqual(sum(rr) / len(rr), 60_000 / bpm, delta=15)


if __name__ == "__main__":
    unittest.main()
