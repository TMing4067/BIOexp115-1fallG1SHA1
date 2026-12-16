# AD3 ECG → Unity 心跳事件橋接程式

這是一個獨立專案：持續讀取 Analog Discovery 3 的 ECG，偵測 R 波，將「每次心跳」以本機 UDP 傳送給 Unity。遊戲與靶標腳本不需要現在修改；Unity 尚未接收時，這個程式仍可正常執行。

預設輸出：`127.0.0.1:5005`，UTF-8 JSON，一次心跳一個事件。狀態封包另外每 0.5 秒傳送一次。

> **Arduino 使用者看這裡**：`--source serial` 可以直接讀 Arduino 從 COM 埠送出的
> ADC 取樣值，不需要 AD3，而且會另外送出 BCI Darts 遊戲看得懂的純文字 `beat` 訊息，
> 遊戲端完全不用改。完整說明見 **[ARDUINO.md](ARDUINO.md)**。

## 先開始：不接 AD3，也不用先改 Unity

需要 **Python 3.10 以上**。Python 程式沒有第三方套件依賴，不需要安裝 NumPy、SciPy 或 pip 套件。

Windows 可雙擊 `start_windows.bat`，選 **2：Simulated ECG**。

macOS 可執行 `start_macos.command`，選 **2：Simulated ECG**。如果系統不允許雙擊，請在專案資料夾的終端機執行下方指令，不需要變更系統安全設定。

也可以在專案資料夾執行：

```bash
# macOS / Linux
python3 run.py --source simulate

# Windows
py -3 run.py --source simulate
```

程式先學習訊號約 2 秒，之後會顯示：

```text
♥ #1  R=2.100s  BPM=等待下一拍  偵測延遲=...
♥ #2  R=2.900s  BPM=75.1       偵測延遲=...
```

第一拍就會輸出心跳事件；第二拍開始才有有效 RR 和 BPM。按 `Ctrl+C` 停止。

預設是 **模擬模式**，不能當作真人測量結果。訊息的 `source` 欄位會明確標示 `simulate` 或 `ad3`；AD3 連線失敗時會報錯停止，不會自動切換成假資料。

## 現在沒有 Unity 接收功能，怎麼看輸出？

開兩個終端機，切到本專案資料夾。

第一個終端機先執行測試接收工具：

```bash
python3 tools/udp_monitor.py
```

第二個終端機執行模擬來源：

```bash
python3 run.py --source simulate
```

Windows 將 `python3` 換成 `py -3` 即可。接收工具會印出原始 JSON。這些是本機程式間的資料，不會送到外部伺服器。

**接收工具與 Unity 接收元件請擇一使用同一個連接埠。** 接 Unity 前先關閉測試接收工具；同一個遊戲中也只放一個 `EcgUdpReceiver`。

## 切換成 AD3 真實擷取

1. 安裝 Digilent 官方 **WaveForms，包含 Runtime／SDK**。Python 與 SDK 的架構須一致，建議均為 64 位元。
2. 先使用 ECG 模擬器測試你的類比電路，確認輸出沒有飽和、雜訊或接線問題。
3. 在 WaveForms 檢查波形後，關閉／釋放裝置，避免與本程式同時占用 AD3。
4. 依你的輸出電壓設定 `bridge_config.json` 的 `range_v`、`offset_v`，必要時調整偵測振幅。
5. 執行：

```bash
python3 run.py --list-devices
python3 run.py --source ad3
```

Windows 同樣使用 `py -3`。啟動時約有 2 秒類比輸入穩定時間，之後再有約 2 秒偵測器學習時間。

程式只會選擇 **Analog Discovery 3**。若有多台可用 AD3，須加上 `--device-index 0` 等明確指定。裝置索引以 `--list-devices` 的結果為準。

### 你的自製類比電路

目前預期訊號路徑為：

```text
電極 → pre-amp → notch → band-pass → post-amp → shifter
     → 經確認的人體安全隔離介面 → 儀器端 ECG 輸出 → AD3
```

**放大器、濾波器、shifter 與 AD3 的差動輸入都不能當成人體安全隔離。** 接上 AD3／電腦會改變整套電路的接地路徑。人體連接前，請讓授課老師確認供電、訊號及接地路徑的安全隔離；確認前使用 ECG 模擬訊號。程式不能判斷或提供電氣隔離。

以下接法只適用於模擬訊號測試，或已確認安全隔離的儀器端單端輸出：

| 儀器端 | AD3 |
|---|---|
| ECG OUT | Scope 1+ |
| 輸出參考地 | Scope 1− |
| 儀器端 GND | AD3 GND |

實際接點以你的隔離介面設計為準，不要把人體側接地跨接到儀器側。

### Shifter 與輸入範圍

`range_v` 是差動輸入的全幅電壓範圍，`offset_v` 是輸入量測中心。SDK 可能將要求的範圍調整到硬體支援的範圍，程式會讀回並顯示實際值。

預設 `range_v=5`、`offset_v=0` 名義上涵蓋約 −2.5～+2.5 V。**若 shifter 波形超過此範圍，預設值不適用，必須調整。**

例如，只有在你確認輸出約為 0～3.3 V、基線約為 1.65 V 時，才可使用這組起始設定：

```bash
python3 run.py --source ad3 --range-v 5 --offset-v 1.65
```

不要把這個例子當作你電路的實際數值。程式會自動追蹤並去除 DC 基線，不必手動在軟體中固定扣除 1.65 V。

## 即時波形視窗（確認真的收到心電訊號）

`run.py` 一收到第一批樣本就會自動開啟「ECG 即時波形」視窗（遊戲自動啟動 `run.py` 時也一樣），顯示：

- 最近 5 秒的原始波形（伏特），最新的在最右邊；紅色三角形是偵測器判定的 R 波。
- 大字 BPM、偵測狀態（追蹤中、暖機中、等待心跳、干擾太大、截波…），以及實際收到的取樣率。
- 檢查提示：超過 1 秒沒收到資料、訊號幾乎是平的（電極或 A0 接線）、撞到 ADC 上下限（截波）。

關閉這個視窗不影響遊戲與心跳；`run.py` 結束時視窗會在約 2.5 秒後自動關閉。
不想開啟：`bridge_config.json` 設 `"viewer": false`，或加 `--no-viewer`；`"viewer_seconds"` 改顯示秒數。
視窗由 `ecg_bridge/viewer.py` 繪製，只用 Python 內建的 tkinter；開不起來時主控台會印出原因，細節在 `outputs/ecg_viewer.log`。

## 設定與校正

設定檔是 `bridge_config.json`；命令列選項優先於設定檔。

| 設定 | 預設 | 用途 |
|---|---:|---|
| `source` | `simulate` | `serial` 讀 Arduino（見 ARDUINO.md），`ad3` 讀 Analog Discovery 3 |
| `serial_port` | `""` | Arduino 的序列埠，例如 `COM5`；`--list-ports` 可列出 |
| `serial_baud` | 115200 | 要和 Arduino 的 `Serial.begin()` 一致 |
| `serial_format` | `ascii` | `ascii` 每行一個整數；`packet` 為含序號的 3 位元組封包 |
| `vref_v` / `adc_max` | 5.0 / 1023 | ADC 參考電壓與滿刻度，用來換算成電壓 |
| `game_text` | true | 另外送 BCI Darts 用的純文字 `beat` 訊息 |
| `port` | 5005 | Unity 與發送端須一致 |
| `channel` | 1 | AD3 Scope 1 或 2，對應 SDK 通道 0 或 1 |
| `sample_rate_hz` | 1000 | 支援 250～5000 Hz，時間計算使用 SDK 讀回的實際值 |
| `range_v` | 5.0 | 輸入全幅範圍，依波形設定 |
| `offset_v` | 0.0 | 輸入量測中心，依 shifter 輸出設定 |
| `min_peak_v` | 0.03 | 去除基線後的最小 R 峰振幅，單位 V |
| `warmup_s` | 2.0 | 每次開始或資料中斷後重新學習的時間 |
| `refractory_s` | 0.28 | 防止同一次 QRS 重複觸發；也限制可偵測的最高心率 |
| `confirmation_s` | 0.08 | 超過門檻後觀察的時間；影響延遲與穩定度 |
| `max_rr_s` | 2.5 | 超過此時間沒有新 R 波，舊 RR 失效 |
| `max_step_v` | 0.8 | 單個樣本跳變太大時重設偵測器，依放大倍率校正 |
| `rail_min_v` / `rail_max_v` | `null` | 可設定前端飽和邊界，例如供電軌附近；不能由程式猜測 |
| `max_backlog_s` | 0.25 | 資料積壓／處理停頓時丟棄舊資料，不補播心跳 |
| `record` | false | 是否另建記錄資料夾保存波形與事件 |

假設 R 峰只有 10 mV，預設 30 mV 振幅門檻可能漏判，可以先以模擬器與已知波形調整 `--min-peak-v 0.008`。門檻太小則容易把雜訊視為心跳。這不是自動校正完成的醫療演算法。

偵測路徑包含有狀態的 5 Hz 高通、25 Hz 低通、15 ms 絕對值包絡、自適應門檻、確認視窗及防重複期間；峰值定位使用近期去基線波形的絕對值，因此支援倒置 ECG。類比電路已有濾波，但此處的數位濾波仍用於 QRS 強調。不同 band-pass、放大倍率、移動雜訊與波形形態都需要實測調參。

其他範例：

```bash
# 以 120 BPM、倒置 ECG 測試
python3 run.py --source simulate --simulate-bpm 120 --simulate-polarity -1

# 只執行 10 秒，並建立新的記錄資料夾
python3 run.py --source simulate --duration 10 --record

# 保存 AD3 原始波形與事件，供之後調整演算法
python3 run.py --source ad3 --record

# 使用不同連接埠；接收端也須改成相同值
python3 run.py --source ad3 --port 6000

# 查看所有選項
python3 run.py --help
```

記錄位置預設是設定檔旁的 `recordings/日期時間_隨機碼/`，每次建立新資料夾，不覆寫舊記錄。包含 `metadata.json`、`samples.csv` 和 `events.jsonl`。記錄只保存在本機；長時間記錄會占用磁碟空間。損壞資料批次不寫成有效 ECG 樣本，資料缺口另記為事件。

## 之後才接 Unity：不必重做遊戲

適用於 Unity **桌面版 Editor／Windows／macOS／Linux**。這個 UDP 接收元件不適用於 WebGL。

1. 把 `unity/EcgUdpReceiver.cs` 複製進現有遊戲的 `Assets/Scripts/`。
2. 在場景建立空物件，例如 `ECG Input`，掛上 `EcgUdpReceiver`。
3. Port 設為 `5005`，先關閉 `udp_monitor.py`。
4. 在 Inspector 的 **On Heartbeat** 事件中，把靶標物件拖進去，選擇你已有的公開抖動方法。
5. 執行 Unity，再啟動模擬模式，每拍應觸發一次。
6. 確認遊戲接收正常後，將發送端切成 `--source ad3`。

如果靶標已有抖動方法，保留你的遊戲行為，只透過事件觸發，例如：

```csharp
public void ShakeOnce()
{
    // 呼叫你遊戲中已完成的單次抖動邏輯
}
```

若要在程式中取得詳細時間，可以訂閱接收元件的事件：

```csharp
using EcgUnityBridge;
using UnityEngine;

public class MyTargetInput : MonoBehaviour
{
    [SerializeField] private EcgUdpReceiver receiver;

    private void OnEnable()  { receiver.Heartbeat += OnHeartbeat; }
    private void OnDisable() { receiver.Heartbeat -= OnHeartbeat; }

    private void OnHeartbeat(EcgPacket beat)
    {
        // 此處已在 Unity 主執行緒，可觸發靶標。
        // beat.r_time_s：量測串流中的 R 波時間
        // beat.rr_ms：上一拍到這一拍的間隔，先檢查 beat.rr_valid
        ShakeOnce();
    }

    private void ShakeOnce() { /* 既有遊戲方法 */ }
}
```

Inspector 的 On Heartbeat 和 C# 的 `Heartbeat` 事件擇一連接同一個抖動方法，避免一拍觸發兩次。**不要用每幀檢查 `SignalValid == true` 的方式抖動**，它表示訊號狀態，不是新心跳。

`unity/HeartbeatTargetImpulse.cs` 是可選的抖動示例，不是必需部分。若使用，請指定專門顯示靶標的子物件 `visualChild`，讓父物件繼續由既有遊戲移動。此示例會設定該子物件的 localPosition，不要與其他移動腳本同時控制同一個子物件。

接收端會忽略重複、倒序、過時及不支援的封包，於來源重新啟動後接受新的 session；斷訊超過 1.5 秒會清除有效訊號狀態。UDP 沒有送達保證，漏收時不重送舊心跳。

## 訊息格式與時間定義

完整欄位與範例請看 `PROTOCOL.md`。

最重要的是：

- `type="heartbeat"`：這一拍已確認，可以觸發一次靶標抖動。
- `r_time_s`：R 波樣本位置 ÷ 實際取樣率，從本次擷取開始計時。
- `rr_ms`：相鄰有效 R 波間隔；`rr_valid=false` 時不可拿來計算心率。
- `detector_delay_ms`：R 波位置到演算法確認之間的樣本時間。
- `dispatch_delay_ms`：加上批次等待與當批處理時間的估計，不含全部 USB／OS／Unity 顯示延遲。
- `type="status"`：程式與訊號狀態，不能用來觸發抖動。

**R 波時間不是遊戲收到事件的時間，也不是精確還原的人體電氣事件時間。** 類比濾波、數位處理、USB、作業系統與 Unity 畫面都會產生延遲。預設確認時間 80 ms；合成測試中的偵測延遲約在此量級，不能保證實際靶標也在相同延遲內顯示。

目前需求是「每拍收到事件後抖動」，因此不需要先同步兩套時鐘。若之後做玩家操作與心跳的毫秒級評分，需要另外校正時鐘映射和整體延遲；不要直接比較 `r_time_s` 與 `Time.time`。

## 常見問題

| 現象 | 檢查方式 |
|---|---|
| 找不到 WaveForms SDK | 安裝官方 Runtime／SDK；必要時用 `--library-path` 指向 SDK 動態函式庫，或設定 `DWF_LIBRARY` |
| 找不到 AD3 | 先執行 `--list-devices`；檢查 USB 與 SDK 安裝；程式不會改用其他型號 |
| AD3 正被占用 | 先在 WaveForms 或其他擷取程式釋放裝置 |
| 有波形但沒心跳 | 檢查輸入是否截波、最小峰值、類比 band-pass、振幅與前端飽和邊界 |
| `invalid_or_clipped` | 超出量測範圍或指定的前端 rail 邊界，或出現非有限數值 |
| `voltage_step` | 單樣本電壓跳變過大，偵測器重新學習 |
| `interference` | 超過門檻的包絡持續太久，可能是干擾，該候選峰不輸出 |
| `no_recent_beat` | 超過 max_rr_s 沒有新心跳，舊 RR 已失效 |
| `data_gap` | SDK 回報遺失／損壞樣本，或樣本編號不連續；跨缺口 RR 不計算 |
| `backlog_discarded` / `read_stall` / `processing_stall` | 舊資料丟棄並重新學習，避免補播過期抖動 |
| `no_data` | 近期沒有新樣本，不再宣告有效追蹤 |
| Unity 沒反應 | 關閉測試接收工具；檢查同一連接埠、元件是否啟用、事件是否連到靶標方法 |

## 驗證與限制

執行測試：

```bash
python3 -m unittest discover -s tests -v
python3 tools/validate_synthetic.py
```

測試需要允許本機 loopback socket。第一個命令包含真正啟動發送程式、收 UDP 和記錄檔的整合測試。

`TEST_REPORT.md` 說明此版本已做的驗證。尚未在這台電腦上驗證實體 AD3、自製類比電路或 Unity 編譯／執行，因為環境沒有這些設備與軟體。合成 ECG 測試不能代表實際人體訊號的準確率；移動雜訊、特殊 QRS、強 T 波及電極脫落仍可能誤判。軟體不具醫療診斷或電極脫落辨識認證。

## 官方參考

- [Digilent WaveForms SDK 入門與目前安裝包範例](https://digilent.com/reference/test-and-measurement/guides/waveforms-sdk-getting-started)
- [WaveForms SDK 參考手冊：Record、狀態與遺失樣本](https://digilent.com/reference/_media/reference/software/waveforms/waveforms-sdk/waveformssdk_reference_manual.pdf)
- [AD3 官方規格資料](https://files.digilent.com/datasheets/Analog-Discovery-3-Datasheet.pdf)
- [Analog Devices ECG 評估板人體安全說明](https://www.analog.com/media/en/technical-documentation/user-guides/AD8232-EVALZ_UG-514.pdf)
- [Unity：大部分 API 應由主執行緒呼叫](https://docs.unity3d.com/cn/2023.2/Manual/overview-of-dot-net-in-unity.html)
