# Arduino → COM 埠 → Unity 飛鏢遊戲

`--source serial` 讓這支橋接程式直接讀 Arduino 從序列埠送出的 ADC 取樣值，
偵測 R 波後送給 Unity。不需要 AD3，也不需要藍牙。

```text
ECG 電路 → Arduino ADC → USB 序列埠 → ecg_unity_bridge → UDP → BCI Darts
```

同時會送兩種 UDP 訊息到同一個埠，互不干擾：

| 訊息 | 收的人 |
|---|---|
| 純文字 `beat` / `beat 75.0` | BCI Darts 遊戲（`UdpSignalReceiver.cs`），遊戲端不用改任何程式 |
| 純文字 `ecg <狀態> <來源>`（每 0.5 秒，例如 `ecg tracking serial`） | BCI Darts 遊戲：左下角顯示 ECG 狀態，並知道遊戲結束時要把 `quit` 送給誰；不會觸發心跳 |
| JSON（`PROTOCOL.md`） | `tools/udp_monitor.py`、`unity/EcgUdpReceiver.cs`，以及記錄檔 |

遊戲只認純文字、工具只認 JSON，各自會忽略看不懂的那種。
不需要純文字時加 `--no-game-text`。

## 1. 安裝

序列埠模式需要 pyserial（其他模式仍然不需要任何套件）：

```bash
py -3 -m pip install pyserial        # Windows
python3 -m pip install pyserial      # macOS / Linux
```

## 2. Arduino 端

`arduino/biosignal_ecg_serial/biosignal_ecg_serial.ino` 可以直接用，或沿用你自己的程式。
只要滿足：**固定取樣率**、**每筆送一個 ADC 整數**、**鮑率一致**即可。

兩種格式用草稿開頭的 `OUTPUT_ASCII` 切換：

| 格式 | Arduino | 橋接程式 | 說明 |
|---|---|---|---|
| `ascii` | `OUTPUT_ASCII 1` | `--serial-format ascii`（預設） | 每行一個整數。可直接用序列繪圖家看波形。**沒有序號，偵測不到遺失的樣本** |
| `packet` | `OUTPUT_ASCII 0` | `--serial-format packet` | 每筆 3 位元組含 7 位元序號，掉資料時會算進時間軸，BPM 不會因此失準 |

最簡單的 ASCII 版 Arduino 程式長這樣（500 Hz）：

```cpp
const unsigned long SAMPLE_INTERVAL_US = 2000;   // 500 Hz
unsigned long nextT;
void setup() { Serial.begin(115200); nextT = micros(); }
void loop() {
  if ((long)(micros() - nextT) >= 0) {
    nextT += SAMPLE_INTERVAL_US;                 // 固定時程，不要寫成 last = now
    Serial.println(analogRead(A0));
  }
}
```

**Arduino 的取樣率要和 `--sample-rate-hz` 一致**，否則 BPM 會同比例失準。

## 3. 先看波形再接遊戲

1. `OUTPUT_ASCII 1` 上傳後，開 Arduino IDE 的序列繪圖家（鮑率 115200）。
2. 確認有規律尖峰、基線穩定、沒有貼在 0 或滿刻度（貼住代表截波，要調類比前端）。
3. 波形正常再往下做。波形不對時，軟體參數怎麼調都沒用。

## 4. 執行

```bash
py -3 run.py --list-ports                              # 查 COM 埠
py -3 run.py --source serial --serial-port COM5        # 開始
py -3 run.py --source serial --serial-port auto        # 自動找 USB 連接的 Arduino
```

Windows 也可以雙擊 `start_windows.bat` 選 **1**，macOS 執行 `start_macos.command` 選 **1**。

`auto` 只會選 USB 序列晶片（Arduino、CH340、FTDI、CP210x 等），**不會選藍牙序列埠**，
所以不會搶走 BrainLink 頭戴的埠；找不到或有好幾個時會列出所有埠，請改填固定的 COM 埠。
藍牙 ECG 模組（例如 HC-05）一定要填 COM 埠。

**BCI Darts 會自己啟動本程式**（`EcgBridgeLauncher.cs`）：訊號來源與序列埠依 `bridge_config.json`，
所以接 Arduino 時把設定檔改成 `"source": "serial"`、`"serial_port": "auto"`（或固定的 COM 埠）即可，
不必再開 `start_windows.bat`。遊戲結束時會送 `quit` 讓本程式釋放序列埠，
遊戲當掉時本程式也會自行結束（`--parent-pid`）。手動執行時加不加這些參數都可以。

**序列監控視窗和序列繪圖家必須先關閉**，同一個 COM 埠不能同時被兩個程式開啟。

開始後會看到：

```text
ADC 0～1023 對應 0～5 V，每階 4.89 mV；R 峰門檻 0.03 V（約 6 階）
已啟動：Arduino 序列埠 COM5 (ascii)；實際取樣率 1000 Hz；暖機 2 秒
♥ #1  R=2.653s  BPM=等待下一拍  偵測延遲=77.0ms
♥ #2  R=3.453s  BPM=75.0  偵測延遲=77.0ms
[速率] 實際約 999.4 Hz，設定 1000 Hz
```

Uno / Nano 在序列埠被開啟時會自動重開機，所以前 2 秒沒有資料，這是正常的。

## 5. 接上 BCI Darts

1. Unity 按 ▶ Play，用滑鼠點一下遊戲畫面。遊戲會自己啟動本程式（見上一節），
   左下角「[9] 心跳」那一行後面顯示 ECG 狀態（學習訊號中 → 追蹤中）。
2. 第一次追蹤到心跳時，「[9] 心跳」會自動變成藍色「外部 UDP」（沒有的話按 **9**）。
   模擬訊號 (`simulate`) 不會自動切換。
3. 按 **M** 切到含 ECG 的模式（「視線 + EEG 專注 + ECG 心跳」）。
4. 進入瞄準畫面，準心應該隨著每次心跳抖一下，右上角 BPM 跟著更新。

**不要**把 `unity/EcgUdpReceiver.cs` 加進 BCI Darts。遊戲已經有自己的 UDP 接收器，
兩個元件搶同一個 5005 埠會綁不起來。那支腳本是給沒有現成接收機制的專案用的。

EEG 橋接程式可以同時執行，兩邊都送到 5005，遊戲依訊息種類自行分辨。

## 6. 參數調整

| 參數 | 預設 | 什麼時候要改 |
|---|---:|---|
| `--sample-rate-hz` | 1000 | 必須等於 Arduino 的實際取樣率 |
| `--vref-v` | 5.0 | 3.3 V 的板子改成 3.3 |
| `--adc-max` | 1023 | 10 位元 1023；12 位元 4095 |
| `--min-peak-v` | 0.03 | 偵測不到心跳就調小，雜訊被當心跳就調大。這是去除基線後的 R 峰振幅 |
| `--refractory-s` | 0.28 | 防止同一個 QRS 重複觸發，也限制可偵測的最高心率（0.28 秒 ≈ 214 BPM） |
| `--serial-baud` | 115200 | 要和 Arduino 的 `Serial.begin()` 一致 |
| `--record` | 關 | 保存波形與事件到 `recordings/`，之後可以離線調參數 |

`min_peak_v` 的換算：5 V / 1023 階 ≈ 每階 4.89 mV，所以 0.03 V 約等於 6 階。
R 峰只有 10 mV 時，預設門檻會完全偵測不到，要降到 0.008 左右。

## 7. 取樣率為什麼要盯著看

ASCII 格式沒有序號。序列埠緩衝區溢位或資料損壞時，樣本會**無聲地**消失，
時間軸被壓縮，R-R 間隔變短，BPM 偏高，而且不會有任何錯誤訊息。

所以程式啟動 10 秒後會印一次實際到達速率。偏離設定值超過 5% 時會特別提醒。
看到提醒時，先確認 Arduino 的取樣率設定，再確認鮑率夠不夠：

- ASCII 每筆約 5 到 6 個位元組，1000 Hz 需要約 6000 位元組/秒。
- 115200 鮑率約可傳 11520 位元組/秒，所以 1000 Hz 沒問題，9600 鮑率則完全不夠。

要徹底避免這個問題，就改用 `packet` 格式，它有序號，掉資料會被算進時間軸。

## 8. 疑難排解

| 現象 | 檢查 |
|---|---|
| 無法開啟序列埠 | 序列監控視窗 / 序列繪圖家還開著？COM 埠對嗎？（`--list-ports`） |
| 超過 3 秒沒有資料 | 接線、Arduino 是否在送資料、鮑率是否一致 |
| 有波形但沒心跳 | 調小 `--min-peak-v`；確認波形沒有截波 |
| `invalid_or_clipped` | ADC 貼在 0 或滿刻度，類比前端飽和 |
| BPM 明顯偏高 | 看 `[速率]` 那行；掉樣本或取樣率設定不符 |
| 心跳正常但遊戲沒反應 | 遊戲按 9 了嗎？按 M 切到含 ECG 的模式了嗎？是否誤加了 `EcgUdpReceiver.cs`？ |
| 遊戲顯示「無法開啟 UDP 埠」 | 5005 被佔用：`udp_monitor.py` 或另一個 Unity 還開著 |

## 9. 安全

這條路徑把人體接到的電路**直接連到電腦的 USB**，會改變整套電路的接地路徑。

- 開發時筆電拔掉充電器、用電池，或使用 USB 隔離器。
- 人體連接前，請讓授課老師確認供電、訊號與接地的隔離方式。
- 確認之前先用 ECG 模擬訊號或 `--source simulate` 測試。

放大器、濾波器與 ADC 都不是人體安全隔離，軟體也無法判斷或提供隔離。

## 10. 已驗證與未驗證

已驗證（`python3 -m unittest discover -s tests`，42 項通過）：

- ASCII 與 packet 兩種格式的解析，含任意切片、損壞資料、重新對齊、遺失樣本計數。
- 3.3 V / 12 位元等不同換算。
- 遊戲用純文字訊息的內容與時機（只有心跳才送，RR 未成立時不送 BPM）。
- 以合成 ECG 走完整條序列埠路徑，偵測出的 R-R 與設定的 75 BPM 相符。
- 以 pty 模擬序列埠裝置實際執行 `run.py --source serial`，JSON 與純文字數量一致、BPM 正確。

未驗證：**實體 Arduino、真正的 pyserial、你們的類比電路、Unity 實機接收**。
這些都需要在你們的電腦與硬體上測試。
