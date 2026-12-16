"""AD3 ctypes adapter and reproducible synthetic ECG source."""
import ctypes as ct
from ctypes.util import find_library
from dataclasses import dataclass
import math
import os
from pathlib import Path
import random
import sys
import time


@dataclass
class Batch:
    start_index: int
    samples: list[float]
    lost: int = 0
    corrupt: int = 0


def synthetic_sample(t, bpm=75.0, amplitude=0.6, offset=1.65,
                     noise=0.004, polarity=1, rng=None):
    # Known R locations: t = 0.5 + k * 60/bpm. Wrap all morphology by period.
    period = 60 / bpm
    phase = (t - 0.5 + period / 2) % period - period / 2
    def pulse(center, width, height):
        d = (phase - center + period / 2) % period - period / 2
        return height * math.exp(-0.5 * (d / width) ** 2)
    ecg = (pulse(-0.18, 0.025, 0.10) + pulse(-0.025, 0.008, -0.16)
           + pulse(0, 0.010, 1.0) + pulse(0.025, 0.010, -0.25)
           + pulse(min(0.25, period * 0.30), 0.045, 0.22))
    return (offset + polarity * amplitude * ecg + 0.025 * math.sin(2 * math.pi * 0.25 * t)
            + ((rng.gauss(0, noise)) if rng else 0))


class SimulatedSource:
    name = "SIMULATED ECG — 非真人訊號"
    def __init__(self, fs, bpm=75, chunk_ms=10, amplitude=0.6, polarity=1):
        self.fs, self.bpm, self.amplitude, self.polarity = fs, bpm, amplitude, polarity
        self.chunk = max(1, round(chunk_ms * fs / 1000))
        self.index, self.rng = 0, random.Random(42)

    def __enter__(self):
        self.start_monotonic = time.monotonic()
        return self

    def read(self):
        due = self.start_monotonic + (self.index + self.chunk) / self.fs
        time.sleep(max(0, due - time.monotonic()))
        start = self.index
        values = [synthetic_sample(i / self.fs, self.bpm, self.amplitude,
                                  polarity=self.polarity, rng=self.rng)
                  for i in range(start, start + self.chunk)]
        self.index += self.chunk
        return Batch(start, values)

    def __exit__(self, *_):
        pass


def list_serial_ports():
    """回傳可用的序列埠清單；需要 pyserial。"""
    try:
        from serial.tools import list_ports
    except ImportError as exc:
        raise ImportError(SERIAL_IMPORT_HELP) from exc
    return [dict(device=p.device, description=p.description or "",
                 hwid=p.hwid or "") for p in list_ports.comports()]


# USB 序列晶片的廠商代碼：Arduino、Arduino.org、CH340、FTDI、CP210x、Adafruit、SparkFun
ARDUINO_USB_VIDS = {"2341", "2A03", "1A86", "0403", "10C4", "239A", "1B4F"}


def find_arduino_port(ports):
    """serial_port = "auto" 時用：在 list_serial_ports() 的結果中找唯一一個 USB Arduino 類的序列埠。

    只認 USB 晶片 (依 VID)，不會挑藍牙序列埠，避免拿走 BrainLink 頭戴的埠。
    找不到或不只一個時丟出 ValueError，訊息列出所有埠，請在設定檔指定 serial_port。
    """
    matches = []
    for p in ports:
        hwid = (p.get("hwid") or "").upper()
        if "VID:PID=" in hwid and hwid.split("VID:PID=")[1][:4] in ARDUINO_USB_VIDS:
            matches.append(p["device"])
    if len(matches) == 1:
        return matches[0]
    listing = "；".join(f'{p["device"]} ({p.get("description") or "?"})' for p in ports) or "沒有任何序列埠"
    if not matches:
        raise ValueError("找不到 USB 連接的 Arduino（" + listing + "）。請接上 Arduino；"
                         "藍牙模組請在 bridge_config.json 的 serial_port 填入 COM 埠")
    raise ValueError("有多個像 Arduino 的序列埠：" + "、".join(matches) +
                     "，請在 bridge_config.json 的 serial_port 指定其中一個")


SERIAL_IMPORT_HELP = (
    "序列埠模式需要 pyserial。請在本專案使用的 Python 環境執行：\n"
    "  py -3 -m pip install pyserial      (Windows)\n"
    "  python3 -m pip install pyserial    (macOS / Linux)"
)


class SerialSource:
    """Arduino → USB 或藍牙序列埠 → 本程式。

    支援兩種 Arduino 輸出格式：

    ascii  （預設，搭配 `Serial.println(analogRead(A0))` 這類程式）
           每行一個十進位整數 0..adc_max。格式單純，也能直接用序列繪圖家看波形，
           但沒有序號，**無法偵測遺失的樣本**：序列埠緩衝區溢位時時間軸會被壓縮，
           BPM 會偏高而且不會有任何警告。本類別會持續量測實際到達速率，
           偏離設定值超過 5% 就提醒，請據此調整 --sample-rate-hz 或檢查傳輸。

    packet （搭配 biosignal_500hz_usb.ino 的二進位模式）
           每筆 3 個位元組：1sssssss / 0vvvvvvv / 0vvvvvvv，s 為 7 位元序號、
           v 為樣本值的高 3 位元與低 7 位元。有序號就能算出遺失樣本數，
           填進 Batch.lost 讓時間軸正確前進，BPM 才不會因為掉資料而失準。

    兩種格式都把整數依 value / adc_max * vref_v 換算成電壓，偵測器一律以電壓運算。
    """

    def __init__(self, fs, port, baud=115200, vref_v=5.0, adc_max=1023,
                 fmt="ascii", reset_wait_s=2.0, poll_ms=5.0, read_timeout_s=3.0,
                 open_serial=None):
        if fmt not in ("ascii", "packet"):
            raise ValueError("serial_format 必須為 ascii 或 packet")
        if adc_max < 1 or vref_v <= 0:
            raise ValueError("adc_max 必須 >= 1，vref_v 必須 > 0")
        self.fs, self.port, self.baud = fs, port, baud
        self.vref_v, self.adc_max, self.fmt = vref_v, adc_max, fmt
        self.reset_wait_s, self.poll_ms, self.read_timeout_s = reset_wait_s, poll_ms, read_timeout_s
        self.scale = vref_v / adc_max
        self.index = 0
        self.buf = bytearray()
        self.skip_first_line = fmt == "ascii"   # 開啟時可能落在某一行中間
        self.last_seq = None
        self.received = 0
        self.open_serial = open_serial      # 測試用：注入假的序列埠物件
        self.name = f"Arduino 序列埠 {port} ({fmt})"

    # ---------- 生命週期 ----------

    def __enter__(self):
        if self.open_serial is None:
            try:
                import serial
            except ImportError as exc:
                raise ImportError(SERIAL_IMPORT_HELP) from exc
            opener = lambda port, baud: serial.Serial(port, baud, timeout=0)
        else:
            opener = self.open_serial
        try:
            self.ser = opener(self.port, self.baud)
        except Exception as exc:   # serial.SerialException 等
            raise OSError(
                f"無法開啟序列埠 {self.port}：{exc}\n"
                "序列監控視窗 / 序列繪圖家是否還開著？COM 埠與鮑率是否正確？"
                "（可用 --list-ports 列出）") from exc
        # Uno / Nano 在序列埠被開啟時會自動重開機，要等它重新開始送資料。
        time.sleep(max(0.0, self.reset_wait_s))
        self.ser.reset_input_buffer()
        self.start_monotonic = time.monotonic()
        self.last_data_time = self.start_monotonic
        return self

    def __exit__(self, *_):
        ser = getattr(self, "ser", None)
        if ser is not None:
            try:
                ser.close()
            except Exception:
                pass
            self.ser = None

    # ---------- 讀取 ----------

    def read(self):
        chunk = self.ser.read(self.ser.in_waiting or 1)
        if not chunk:
            if time.monotonic() - self.last_data_time > self.read_timeout_s:
                raise OSError(f"序列埠 {self.port} 超過 {self.read_timeout_s:g} 秒沒有資料；"
                              "請檢查接線、Arduino 是否在送資料、鮑率是否一致。")
            time.sleep(self.poll_ms / 1000)
            return Batch(self.index, [], 0, 0)
        self.last_data_time = time.monotonic()
        values, lost, corrupt = (self._parse_ascii(chunk) if self.fmt == "ascii"
                                 else self._parse_packet(chunk))
        # lost 推進時間軸；corrupt 是已到達但無效的資料，不再推進一次。
        self.index += lost
        start = self.index
        self.index += len(values)
        self.received += len(values)
        return Batch(start, values, lost, corrupt)

    def _parse_ascii(self, chunk):
        self.buf.extend(chunk)
        lines = self.buf.split(b"\n")
        self.buf = bytearray(lines.pop())      # 最後一段可能不完整，留到下次
        if self.skip_first_line and lines:
            lines.pop(0)
            self.skip_first_line = False
        values, corrupt = [], 0
        for line in lines:
            text = line.strip()
            if not text:
                continue
            try:
                raw = int(text.decode("ascii"))
            except (ValueError, UnicodeDecodeError):
                corrupt += 1
                continue
            if not 0 <= raw <= self.adc_max:
                corrupt += 1
                continue
            values.append(raw * self.scale)
        return values, 0, corrupt

    def _parse_packet(self, chunk):
        self.buf.extend(chunk)
        values, lost, corrupt = [], 0, 0
        i, n = 0, len(self.buf)
        while i + 3 <= n:
            b0, b1, b2 = self.buf[i], self.buf[i + 1], self.buf[i + 2]
            if not b0 & 0x80 or b1 & 0x80 or b2 & 0x80:
                corrupt += 1      # 重新對齊：只有封包第一個位元組的最高位是 1
                i += 1
                continue
            seq = b0 & 0x7F
            if self.last_seq is not None:
                lost += (seq - self.last_seq - 1) & 0x7F
            self.last_seq = seq
            values.append(((b1 << 7) | b2) * self.scale)
            i += 3
        del self.buf[:i]
        return values, lost, corrupt

    # ---------- 速率檢查 ----------

    def measured_fs(self):
        """實際到達速率 (Hz)；資料不足時回傳 None。"""
        elapsed = time.monotonic() - self.start_monotonic
        if elapsed < 1 or self.received < 2:
            return None
        return self.received / elapsed


class DwfError(RuntimeError):
    pass


class DwfLibrary:
    def __init__(self, path=None):
        choices = [path or os.environ.get("DWF_LIBRARY")]
        if sys.platform == "darwin":
            choices += ["/Library/Frameworks/dwf.framework/dwf"]
        elif sys.platform == "win32":
            # Keep handles alive; Windows 3.8+ does not search PATH for dependent DLLs.
            self.dll_dirs = []
            for root in (os.environ.get("ProgramFiles(x86)"), os.environ.get("ProgramFiles")):
                if root:
                    folder = Path(root) / "Digilent" / "WaveFormsSDK" / "lib" / ("x64" if ct.sizeof(ct.c_void_p) == 8 else "x86")
                    if folder.is_dir():
                        self.dll_dirs.append(os.add_dll_directory(str(folder)))
                        choices.append(str(folder / "dwf.dll"))
            choices += ["dwf.dll"]
        else:
            choices += [find_library("dwf"), "libdwf.so"]
        errors = []
        for candidate in filter(None, choices):
            try:
                self.lib = ct.CDLL(candidate)
                break
            except OSError as exc:
                errors.append(str(exc))
        else:
            raise DwfError("找不到 WaveForms SDK。請先安裝 Digilent WaveForms（含 Runtime/SDK），"
                           "並確認 Python 與 SDK 位元架構一致。也可設定 DWF_LIBRARY。\n" + "\n".join(errors))
        I, D, B = ct.c_int, ct.c_double, ct.c_ubyte
        PI, PD = ct.POINTER(I), ct.POINTER(D)
        signatures = {
            "FDwfGetLastErrorMsg": [ct.POINTER(ct.c_char)],
            "FDwfEnum": [I, PI],
            "FDwfEnumDeviceType": [I, PI, PI],
            "FDwfEnumDeviceName": [I, ct.POINTER(ct.c_char)],
            "FDwfEnumSN": [I, ct.POINTER(ct.c_char)],
            "FDwfEnumDeviceIsOpened": [I, PI],
            "FDwfDeviceOpen": [I, PI],
            "FDwfDeviceAutoConfigureSet": [I, I],
            "FDwfAnalogInChannelEnableSet": [I, I, I],
            "FDwfAnalogInChannelRangeSet": [I, I, D],
            "FDwfAnalogInChannelRangeGet": [I, I, PD],
            "FDwfAnalogInChannelOffsetSet": [I, I, D],
            "FDwfAnalogInChannelOffsetGet": [I, I, PD],
            "FDwfAnalogInFrequencySet": [I, D],
            "FDwfAnalogInFrequencyGet": [I, PD],
            "FDwfAnalogInAcquisitionModeSet": [I, I],
            "FDwfAnalogInRecordLengthSet": [I, D],
            "FDwfAnalogInTriggerSourceSet": [I, B],
            "FDwfAnalogInConfigure": [I, I, I],
            "FDwfAnalogInStatus": [I, I, ct.POINTER(B)],
            "FDwfAnalogInStatusRecord": [I, PI, PI, PI],
            "FDwfAnalogInStatusData": [I, I, PD, I],
        }
        for name, args in signatures.items():
            fn = getattr(self.lib, name)
            fn.argtypes, fn.restype = args, I
        self.lib.FDwfDeviceClose.argtypes = [I]
        self.lib.FDwfDeviceClose.restype = None

    def call(self, name, *args):
        if not getattr(self.lib, name)(*args):
            message = ct.create_string_buffer(512)
            self.lib.FDwfGetLastErrorMsg(message)
            raise DwfError(f"{name}: {message.value.decode(errors='replace')}")

    def devices(self):
        count = ct.c_int()
        self.call("FDwfEnum", 0, ct.byref(count))
        devices = []
        for i in range(count.value):
            kind, revision, used = ct.c_int(), ct.c_int(), ct.c_int()
            name, serial = ct.create_string_buffer(64), ct.create_string_buffer(64)
            self.call("FDwfEnumDeviceType", i, ct.byref(kind), ct.byref(revision))
            self.call("FDwfEnumDeviceName", i, name)
            self.call("FDwfEnumSN", i, serial)
            self.call("FDwfEnumDeviceIsOpened", i, ct.byref(used))
            devices.append(dict(index=i, type_id=kind.value, name=name.value.decode(errors="replace"),
                                serial=serial.value.decode(errors="replace"), busy=bool(used.value)))
        return devices


class AD3Source:
    def __init__(self, fs, channel=0, range_v=5.0, offset_v=0.0,
                 device_index=None, library_path=None, poll_ms=5.0):
        self.fs, self.channel, self.range_v, self.offset_v = fs, channel, range_v, offset_v
        self.device_index, self.library_path, self.poll_ms = device_index, library_path, poll_ms
        self.handle = ct.c_int()
        self.index = 0

    def __enter__(self):
        self.dwf = DwfLibrary(self.library_path)
        devices = [d for d in self.dwf.devices() if d["type_id"] == 10]
        if self.device_index is not None:
            devices = [d for d in devices if d["index"] == self.device_index]
        if not devices:
            raise DwfError("找不到指定的 Analog Discovery 3。請檢查 USB，或先執行 --list-devices。")
        available = [d for d in devices if not d["busy"]]
        if not available:
            raise DwfError("AD3 正被其他程式使用。請先在 WaveForms 釋放裝置，再啟動本程式。")
        if len(available) != 1:
            raise DwfError("找到多台 AD3，請用 --device-index 明確選擇。")
        chosen = available[0]
        self.name = f'{chosen["name"]} ({chosen["serial"]})'
        self.dwf.call("FDwfDeviceOpen", chosen["index"], ct.byref(self.handle))
        if not self.handle.value:
            raise DwfError("SDK 沒有回傳有效裝置代碼")
        try:
            h, c = self.handle, self.dwf.call
            c("FDwfDeviceAutoConfigureSet", h, 0)
            c("FDwfAnalogInChannelEnableSet", h, -1, 0)
            c("FDwfAnalogInChannelEnableSet", h, self.channel, 1)
            c("FDwfAnalogInChannelRangeSet", h, self.channel, self.range_v)
            c("FDwfAnalogInChannelOffsetSet", h, self.channel, self.offset_v)
            c("FDwfAnalogInFrequencySet", h, self.fs)
            c("FDwfAnalogInAcquisitionModeSet", h, 3)  # acqmodeRecord
            c("FDwfAnalogInRecordLengthSet", h, 0.0)  # indefinite
            c("FDwfAnalogInTriggerSourceSet", h, 0)  # trigsrcNone
            # Apply analog input configuration, allow offset/range to settle, then start.
            c("FDwfAnalogInConfigure", h, 1, 0)
            time.sleep(2.0)
            actual_fs, actual_range, actual_offset = ct.c_double(), ct.c_double(), ct.c_double()
            c("FDwfAnalogInFrequencyGet", h, ct.byref(actual_fs))
            c("FDwfAnalogInChannelRangeGet", h, self.channel, ct.byref(actual_range))
            c("FDwfAnalogInChannelOffsetGet", h, self.channel, ct.byref(actual_offset))
            self.fs, self.range_v, self.offset_v = actual_fs.value, actual_range.value, actual_offset.value
            if not math.isfinite(self.fs) or self.fs <= 0:
                raise DwfError("SDK 回傳無效取樣率")
            self.start_monotonic = time.monotonic()
            c("FDwfAnalogInConfigure", h, 0, 1)
            self.last_data_time = time.monotonic()
            return self
        except BaseException:
            self.__exit__()
            raise

    def read(self):
        state = ct.c_ubyte()
        available, lost, corrupt = ct.c_int(), ct.c_int(), ct.c_int()
        self.dwf.call("FDwfAnalogInStatus", self.handle, 1, ct.byref(state))
        self.dwf.call("FDwfAnalogInStatusRecord", self.handle, ct.byref(available), ct.byref(lost), ct.byref(corrupt))
        if min(available.value, lost.value, corrupt.value) < 0:
            raise DwfError("SDK 回傳無效的樣本數")
        if available.value > 1_000_000:
            raise DwfError("SDK 回傳異常大的資料批次；請重新連接 AD3")
        # Lost samples advance the acquisition timeline; corrupt samples belong to
        # the available block and must NOT advance it a second time.
        self.index += lost.value
        start = self.index
        values = []
        if available.value:
            buf = (ct.c_double * available.value)()
            self.dwf.call("FDwfAnalogInStatusData", self.handle, self.channel, buf, available.value)
            values = list(buf)
            self.index += len(values)
            self.last_data_time = time.monotonic()
        elif state.value == 2:  # DwfStateDone: an indefinite stream should not end.
            raise DwfError("AD3 擷取意外停止")
        elif time.monotonic() - self.last_data_time > 3:
            raise DwfError("AD3 超過 3 秒沒有資料；請檢查連線")
        else:
            time.sleep(self.poll_ms / 1000)
        return Batch(start, values, lost.value, corrupt.value)

    def __exit__(self, *_):
        if self.handle.value:
            self.dwf.lib.FDwfDeviceClose(self.handle)
            self.handle = ct.c_int()
