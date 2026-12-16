import unittest
from unittest.mock import patch

from ecg_bridge.sources import AD3Source, DwfError


class FakeDwf:
    def __init__(self, fs=999.5, batches=None, devices=None):
        self.fs = fs
        self.batches = iter(batches or [(3, 0, 0)])
        self.device_list = devices if devices is not None else [dict(index=0, type_id=10, name="AD3", serial="TEST", busy=False)]
        self.calls = []
        self.closed = False
        self.lib = self

    def devices(self):
        return self.device_list

    def FDwfDeviceClose(self, handle):
        self.closed = True

    def call(self, name, *args):
        self.calls.append((name, args))
        if name == "FDwfDeviceOpen":
            args[1]._obj.value = 12
        elif name == "FDwfAnalogInFrequencyGet":
            args[1]._obj.value = self.fs
        elif name == "FDwfAnalogInChannelRangeGet":
            args[2]._obj.value = 5
        elif name == "FDwfAnalogInChannelOffsetGet":
            args[2]._obj.value = 1.65
        elif name == "FDwfAnalogInStatus":
            args[2]._obj.value = 3
        elif name == "FDwfAnalogInStatusRecord":
            batch = next(self.batches)
            for ptr, value in zip(args[1:], batch):
                ptr._obj.value = value
        elif name == "FDwfAnalogInStatusData":
            for i in range(args[3]):
                args[2][i] = 1.65 + i * 0.01


class SourceTests(unittest.TestCase):
    def test_continuous_configuration_actual_rate_and_close(self):
        fake = FakeDwf()
        with patch("ecg_bridge.sources.DwfLibrary", return_value=fake), patch("ecg_bridge.sources.time.sleep"):
            with AD3Source(1000) as source:
                self.assertEqual(source.fs, 999.5)
                batch = source.read()
                self.assertEqual(batch.start_index, 0)
                self.assertEqual(len(batch.samples), 3)
                self.assertEqual(source.index, 3)
                self.assertIn(("FDwfAnalogInRecordLengthSet", (source.handle, 0.0)), fake.calls)
            self.assertTrue(fake.closed)

    def test_lost_advances_timeline_corrupt_is_not_double_counted(self):
        fake = FakeDwf(batches=[(10, 100, 3), (4, 0, 0)])
        with patch("ecg_bridge.sources.DwfLibrary", return_value=fake), patch("ecg_bridge.sources.time.sleep"):
            with AD3Source(1000) as source:
                first = source.read()
                second = source.read()
                self.assertEqual((first.start_index, first.lost, first.corrupt), (100, 100, 3))
                self.assertEqual(second.start_index, 110)

    def test_only_ad3_can_be_selected(self):
        fake = FakeDwf(devices=[dict(index=0, type_id=3, name="AD2", serial="X", busy=False)])
        with patch("ecg_bridge.sources.DwfLibrary", return_value=fake):
            with self.assertRaises(DwfError):
                with AD3Source(1000):
                    pass

    def test_busy_and_ambiguous_devices(self):
        for devices in (
            [dict(index=0, type_id=10, name="AD3", serial="A", busy=True)],
            [dict(index=i, type_id=10, name="AD3", serial=str(i), busy=False) for i in range(2)]
        ):
            with patch("ecg_bridge.sources.DwfLibrary", return_value=FakeDwf(devices=devices)):
                with self.assertRaises(DwfError):
                    with AD3Source(1000):
                        pass

    def test_bad_sdk_sample_count_fails(self):
        fake = FakeDwf(batches=[(-1, 0, 0)])
        with patch("ecg_bridge.sources.DwfLibrary", return_value=fake), patch("ecg_bridge.sources.time.sleep"):
            with AD3Source(1000) as source:
                with self.assertRaises(DwfError):
                    source.read()

    def test_configuration_failure_closes_device(self):
        fake = FakeDwf(fs=0)
        with patch("ecg_bridge.sources.DwfLibrary", return_value=fake), patch("ecg_bridge.sources.time.sleep"):
            with self.assertRaises(DwfError):
                with AD3Source(1000):
                    pass
        self.assertTrue(fake.closed)


if __name__ == "__main__":
    unittest.main()
