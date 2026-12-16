# BrainLink Lite 即時 EEG × MLP

本專案把 BrainLink Lite 的藍牙序列埠資料，交給原廠 BrainLinkParser 解析，再把原始 EEG 送進你們現有設定的 MLP。終端機與本機瀏覽器畫面會同時輸出最新狀態，並保存量測紀錄。

已附訓練好的模型。第一次使用只需安裝環境，不需要重新訓練。

## 0. 遊戲用：專注／放鬆（focus_binary.py、focus_continuous.py）

飛鏢遊戲只需要分辨 Focus 與 Relax，因此另訓練了二類模型。收訊、訊號品質檢查、紀錄與本機畫面沿用下方原架構；三類 MLP（`realtime.py`）保留不變。

| | `focus_binary.py` | `focus_continuous.py` |
|---|---|---|
| 輸出 | `state`：`Focus`／`Relax`（低於門檻為 `Uncertain`） | `focus_level`：0（Relax）～ 1（Focus） |
| 遊戲用途 | 專注時關閉準心晃動 | 晃動幅度隨專注程度縮小 |

- 視窗 **6 秒**，每 **0.5 秒**更新一次（丟掉最舊 0.5 秒、加入最新 0.5 秒）。第一個結果在收滿 6 秒後出現。
- 特徵：實驗三最終 `main.py` 的 25 個特徵（`reference/main_exp3_final.py`；測試確認數值一致）。
- 模型：StandardScaler + shrinkage LDA，以 JSON 數值保存（`models/focus_lda.json`），不受 scikit-learn 版本影響。
- `focus_level` 是「最近 6 秒有多像 Focus 任務」的模型機率，不是經驗證的注意力刻度：0.7 代表比 0.3 更像 Focus，不代表「70% 專注」。

### 指令（Windows；Mac 的連接埠改成 `/dev/cu.…`）

```bash
# 個人校正（Relax 30 秒、Focus 30 秒，各先略過 3 秒），存成玩家檔
.venv\Scripts\python.exe focus_continuous.py --port auto --calibrate --calibration players/p1.json
# 之後沿用校正檔
.venv\Scripts\python.exe focus_continuous.py --port auto --calibration players/p1.json
.venv\Scripts\python.exe focus_binary.py --port auto --calibration players/p1.json
# 沒有裝置：重播（可接多個檔；--speed 0 為最快）
.venv\Scripts\python.exe focus_binary.py --replay data/training/S01/S01_2_1.txt
```

本機畫面同樣在 http://127.0.0.1:8765（校正時顯示進度；有 `focus_level` 時多一張卡片）。

### 接上 Unity 飛鏢遊戲（game_bridge.py）

**遊戲會自己啟動這個程式**（Unity 按 Play 或開啟執行檔時，見遊戲 README 第三節）：
`game_bridge.py --port auto --wait-for-headset --parent-pid <遊戲> --calibration players/game.json`。
`--wait-for-headset` 讓它在找不到頭戴（未開機、被其他程式占用）或中途斷線時持續重新尋找，並送 `eeg searching <原因>`
給遊戲顯示；`--parent-pid` 讓它在遊戲行程消失時自行結束，遊戲正常結束時則送 `quit`。
`--calibration` 指定的檔案還不存在時不校正，等主選單按 E 校正後寫入。

要手動執行（例如重播範例）時：`run_windows.cmd` 選 **4**（BrainLink，依玩家名稱存取 `players/<名稱>.json`）或 **5**（重播範例，不用裝置，
不寫入玩家校正檔），或：

```bash
.venv\Scripts\python.exe game_bridge.py --port auto --calibrate --calibration players/p1.json
```

每 0.5 秒把 `focus <0～1>` 以 UDP 送到 127.0.0.1:5005（`--mode binary` 改送 0/1，`Uncertain` 不送），
每 0.25 秒（約）送 `eeg <狀態>`；校正進度也會顯示在遊戲畫面上。訊號不正常時不送 focus，遊戲沿用最後的值並顯示原因。
校正沒有完成（訊號不足、裝置錯誤、Ctrl+C）時送 `eeg calibrated failed`，不存校正檔，程式以結束碼 1 結束並印出原因。
遊戲主選單按 E 會送回 `calibrate`，程式不必重開就重新校正（成功時覆寫 `--calibration` 玩家檔，失敗時沿用原本的校正並繼續執行）；
校正中在遊戲按 Esc 會送回 `calibrate cancel`，程式送 `eeg calibrated cancelled`、沿用原本的校正並繼續執行。
放鬆階段請睜眼看著遊戲畫面（模型的 Relax 是閉眼錄的，閉眼校正會讓之後睜眼時專注度偏高）。
完整訊息格式見 `game_bridge.py` 開頭與遊戲的 README 第三節。遊戲在第一次收到 EEG 狀態（連上頭戴後）時自動改用外部專注度（按 8 切換）。
請先執行這個程式再按 Play：遊戲開啟 1.5 秒內收到 EEG 訊息就不會再自己啟動一份（兩份會搶同一個頭戴）。

### 刻意眨眼 → 發射飛鏢（brainlink/blink.py）

每個原始樣本都經過 0.5–10 Hz 帶通（因果濾波），|帶通值| 連續 50 ms 以上超過門檻、且最近 0.6 秒的峰峰值
達到門檻的 2 倍時，送一行 `blink` 給遊戲；之後 1.5 秒內不再觸發（`--blink-cooldown`）。頭戴接觸不良（signal ≥ 200）時暫停，
校正進行中的眨眼不會送出。每次送出都寫進該次紀錄的 `events.jsonl`（`"kind": "blink"`）。

**門檻依玩家校正**：校正多了第三段 **Blink**（Relax、Focus 之後，3 + 15 秒）：每約 2.5 秒用力閉眼再張開一次，共 5 次。
Relax、Focus 兩段裡的自然眨眼和 Blink 段的用力眨眼，用同一個偵測器比對後決定門檻，立即生效並存成
`--calibration` 旁邊的 `<名稱>.blink.json`（遊戲用的是 `players/game.blink.json`），下次啟動自動載入。
緊接在 `eeg calibrated …` 之後送 `eeg blink_ok <門檻>`、`eeg blink_poor <門檻>` 或 `eeg blink_failed`（失敗時沿用原本的門檻）；
結果放在狀態字裡，遊戲現有的 `eeg <狀態> [數字]` 解析不必修改。遊戲在 Blink 段每 2.5 秒顯示「眨！」並發出聲音。

| 參數 | 用途 |
|---|---|
| `--blink-threshold 800` | 手動指定門檻（不錄 Blink 段，也不讀校正檔）；預設沒有校正檔時為 550 |
| `--blink-ptp-factor 2` | 峰峰值門檻 = 這個倍數 × 門檻 |
| `--blink-count 5`、`--blink-seconds 15` | Blink 段要求的次數與長度 |
| `--blink-cooldown 1.5` | 兩次觸發的最短間隔（秒） |
| `--no-blink-calibration` | 只校正專注度，眨眼門檻維持載入的值 |
| `--no-focus-hold` | 見下 |
| `--no-blink` | 關閉眨眼偵測 |

**專注度暫停**：用力眨眼是很大的低頻波，會讓分類器把那 6 秒視窗判成「專注」。分析視窗內有刻意眨眼時不送 focus，
遊戲沿用上一個值（主控台印 `[FOCUS] held`）。

**離線調門檻**：`python blink_tune.py outputs/session_…` 用同一個偵測器重播一次紀錄，列出各門檻會觸發幾次、在第幾秒，
不用戴頭戴。建議錄一段「固定節奏的刻意眨眼 + 一分鐘正常遊玩」，挑仍能抓到每一次刻意眨眼的最高門檻。

### 在遊戲程式中使用（Python 遊戲直接匯入）

```python
from brainlink.session import Session
from focus_continuous import ContinuousFocusPredictor   # 或 focus_binary.BinaryFocusPredictor

session = Session(ContinuousFocusPredictor(calibration='players/p1.json'), port='auto').start()
# 每一幀：
result = session.latest()            # 暖機中、訊號不良或過期時為 None
if result is not None:
    sway = MAX_SWAY * (1 - result['focus_level'])     # 二元版用 result['state'] == 'Focus'
# 結束：
session.stop()
```

遊戲內校正（非阻塞，可畫進度條）：

```python
session.begin_calibration('Relax', seconds=30)        # 前 3 秒自動略過
while not session.calibration_complete():
    draw_progress(session.calibration_progress())     # 0～1；只計入訊號良好的資料
session.end_calibration()
# Focus 同上，然後：
summary = session.finish_calibration(save_to='players/p1.json')
if not summary['separated']:
    ...  # Focus 錄製並不比 Relax 更像 Focus：請玩家檢查配戴後重新校正
```

`http_port=None` 可關閉本機畫面；`on_result=函式` 可在每個新結果時被呼叫（在分析執行緒中）。

### 準確率（`python train_focus.py --evaluate`）

每折完整排除一位受試者，逐一 6 秒視窗判斷，與遊戲中相同（不使用整批後處理）：

| | 平均 | 最差受試者 |
|---|---|---|
| 未校正 | 0.750 | 0.52 |
| 個人校正（Relax、Focus 各 20 秒） | 0.797 | 0.57 |

改為 12 秒視窗約高 1.5～3 個百分點，但狀態改變後的反應時間加倍（`train_focus.py --window-seconds 12 --output models/focus_lda_12s.json`，再以 `--model` 指定）。

### 實機前必須知道

- Relax／Focus 是實驗三的「任務」。遊戲中玩家睜眼看螢幕時的「不專注」不一定像實驗的 Relax；個人校正請在遊戲情境下做（看著遊戲畫面放鬆，再專心瞄準），並用 `outputs/` 的紀錄（含校正時間點 `calibration` 事件）收集遊戲情境資料，日後可重新訓練。
- 0.5 秒更新不等於 0.5 秒反應：狀態改變後約需半個視窗（3 秒）以上，結果才會明顯轉變。
- 尚未以實體 Lite 驗證；原始值單位與 512 Hz 仍需依第 6 節確認。

## 1. 快速開始

### Mac（M 系列）

1. 安裝 **ARM64 Python 3.11**。提供的 `.so` 不支援 Intel Mac，也不要使用 Rosetta 的 x86 Python。
2. 將整個資料夾放在可寫入的位置。
3. 執行 `setup_mac.command` 安裝本專案環境及檢查原廠解析套件。若 Finder 無法直接執行，可在終端機切換到此資料夾後執行：

```bash
bash setup_mac.command
```

4. 執行 `run_mac.command`，或：

```bash
bash run_mac.command
```

5. 選 `2` 可先重播範例，不需要裝置。開啟 [本機畫面](http://127.0.0.1:8765)。
6. 要實際收訊，請自行在系統藍牙設定完成 Lite 配對後選 `1`，再指定實際的 `/dev/cu.…` 連接埠。

### Windows（Intel／AMD x64）

1. 安裝 **Python 3.11 x64**，包含 Python Launcher（`py`）。
2. 複製整個專案，**不要複製 Mac 的 `.venv`**。
3. 雙擊 `setup_windows.cmd`，建立 Windows 自己的環境並檢查 `.pyd`。
4. 雙擊 `run_windows.cmd`；先選 `2` 重播，再測試實際裝置。
5. 實機模式前自行配對 Lite；選擇實際的 `COM…`。如果系統建立輸入／輸出兩個埠，確認裝置的輸出埠。

啟動器不會自動配對、登入、改權限或送出裝置命令。畫面只監聽 `127.0.0.1`，不公開到網路。

### 手動指令

以下在專案資料夾執行，`python` 必須指向專案的 Python 3.11 環境。

```bash
# Mac 可先執行：source .venv/bin/activate
# Windows PowerShell 可直接用 .venv\Scripts\python.exe 取代 python，無須變更執行原則。

python realtime.py --list-ports
python realtime.py --check-sdk

# Mac：以列出的實際連接埠取代下面的名稱
python realtime.py --port /dev/cu.YOUR_BRAINLINK_PORT --keep-open

# Windows：auto 會自動找出頭戴的藍牙序列埠
python realtime.py --port auto --keep-open    # 或指定實際輸出埠，例如 --port COM4

# 沒有裝置時的即時重播（預設原速，約 20 秒）
python realtime.py --replay data/training/S01/S01_2_1.txt --keep-open

# 快速驗證，不開啟畫面
python realtime.py --replay data/training/S01/S01_2_1.txt --speed 0 --no-dashboard
```

使用 `Ctrl+C` 停止並關閉紀錄檔。`--keep-open` 讓重播結束／收訊錯誤後保留畫面，但會隱藏已過期的預測。若 8765 已被使用，可加 `--http-port 8766`。

## 2. 輸出代表什麼

畫面包含：

- **MLP 任務狀態**：`Relax`、`Focus`、`Stroop`，與原資料標籤相同；`Stroop` 不代表「不專注」。
- **模型分數**：三個 `predict_proba` 輸出，未經機率校準，不能視為正確率。最高分小於 0.55 時顯示 `Uncertain`，門檻可調但尚未經實機調校。
- **裝置 attention**：由 Lite 封包直接提供，獨立於 MLP；不拿它取代原本 13 個特徵。重播沒有此指標。
- **訊號狀態與原始波形**：波形是裝置原始數值，僅在顯示端降採樣，不影響模型輸入。

第一次模型輸出需要收滿 **12 秒有效資料**；之後每累積 **1024 筆（512 Hz 時為 2 秒）**更新一次。這是最近 12 秒的實驗條件估計，狀態切換時會混合切換前後資料。

目前的低頻與高頻特徵保留眼動、肌肉等訊號，與你們原程式相同；模型可能利用實驗動作來區分任務。要改成「專注／不專注」兩類，需重新定義標籤及驗證。

## 3. 架構與檔案

```text
Lite 藍牙序列埠 → 接收執行緒 → 原廠 Parser
                                 ├─ raw → 最近 12 秒暫存區
                                 └─ signal / attention
                                             ↓
                            每 2 秒建立視窗快照（有限佇列）
                                             ↓
                   主分析流程：品質檢查 → 前處理 → 13 特徵
                                             ↓
                                  StandardScaler → MLP
                                             ↓
                              終端機 JSON + 本機儀表板

獨立寫檔執行緒：原始資料、裝置指標、預測、斷訊與錯誤
```

```text
brainlink_realtime/
├─ realtime.py             即時／重播入口（三類 MLP）
├─ focus_binary.py         遊戲用：Focus／Relax 二元輸出
├─ focus_continuous.py     遊戲用：focus_level 0～1
├─ train_focus.py          二類模型訓練與 LOSO 評估
├─ game_bridge.py          遊戲用：BrainLink → 專注度 → Unity（UDP 5005）
├─ bci_udp.py              UDP 訊息格式（DartsLink；遊戲組提供，加上 eeg 狀態）
├─ players/                每位玩家的校正檔（第一次校正後產生）
├─ launcher.py             Mac、Windows 共用操作選單
├─ train.py                MLP 訓練與 LOSO 評估
├─ setup_mac.command      Mac 安裝
├─ run_mac.command        Mac 啟動
├─ setup_windows.cmd      Windows 安裝
├─ run_windows.cmd        Windows 啟動
├─ requirements.txt       已驗證的固定套件版本
├─ config/
│  ├─ mac.json
│  └─ windows.json
├─ brainlink/
│  ├─ acquisition.py      序列埠、原廠 SDK、自我測試、重播
│  ├─ engine.py           暫存、排程、品質與狀態管理
│  ├─ processing.py       訓練與即時共用的前處理／特徵
│  ├─ focus.py            二類模型：25 特徵、JSON 模型、個人校正
│  ├─ session.py          背景收訊＋分析，供遊戲匯入；兩個 focus 指令共用
│  ├─ model.py            MLP 與模型載入
│  ├─ recording.py        背景紀錄
│  ├─ dashboard.py        本機畫面伺服器
│  └─ dashboard.html      即時畫面，不依賴外部網路資源
├─ sdk/
│  ├─ mac_arm64/BrainLinkParser.so
│  ├─ windows_x64/BrainLinkParser.pyd
│  └─ UPSTREAM_README.md
├─ models/
│  ├─ focus_lda.json      二類模型（數值、特徵設定、LOSO 結果）
│  ├─ mlp.joblib          已訓練的 StandardScaler + MLP
│  └─ mlp.json            特徵、版本、資料摘要、LOSO 結果
├─ data/training/         原壓縮檔的 21 位匿名受試者，630 個 txt
├─ reference/             你們原始 main.py、設定與結果，未改寫；main_exp3_final.py 為實驗三最終版
├─ tests/                 自動測試
└─ outputs/               每次執行建立獨立 session 資料夾
```

收訊端不執行模型或畫圖；即時分析來不及時捨棄較舊的「分析工作」，原始值仍排入寫檔佇列，畫面提供略過視窗數。寫檔佇列滿或寫入失敗會報錯停止，不默默遺失資料。停止時會排空紀錄佇列；異常斷電仍可能遺失尚未落盤的尾端資料。

## 4. Mac 與 Windows 要改哪裡

| 項目 | Mac | Windows |
|---|---|---|
| Python | 3.11 ARM64 | 3.11 x64 |
| 原廠解析檔 | `sdk/mac_arm64/BrainLinkParser.so` | `sdk/windows_x64/BrainLinkParser.pyd` |
| 連接埠 | 實際 `/dev/cu.…` | 實際 `COM…` |
| 設定檔 | 自動讀 `config/mac.json` | 自動讀 `config/windows.json` |
| 環境安裝 | `setup_mac.command` | `setup_windows.cmd` |
| 啟動 | `run_mac.command` | `run_windows.cmd` |
| 模型、特徵與畫面 | 共用 | 共用 |

SDK 自動依平台選擇。`--port` 可暫時覆蓋設定檔的 `port`；也可用 `--config` 指定完整設定檔。兩邊安裝同一份 requirements，模型可沿用；載入時會核對 scikit-learn 版本與特徵設定。

**自動偵測連接埠：** `--port auto`（或設定檔 `"port": "auto"`；`run_windows.cmd` 選 1、4 時一律自動偵測）會逐一監聽各序列埠，
找到傳送 ThinkGear 封包（校驗碼正確）的埠就使用它；只讀取，不會送任何指令給裝置。Windows 會為配對的頭戴建立兩個名稱相同的藍牙序列埠，
只有「外寄」埠（硬體 ID 含頭戴藍牙位址）有資料，偵測時會先試它；重新配對後埠號常會改變（例如 COM5 → COM4），所以不建議寫死埠號。
找不到時會列出每個埠的原因：「被其他程式占用」＝其他程式（例如 `115-1_brainlink.exe`）已開啟這個埠，一個埠同時只能被一個程式使用；
「沒有資料」＝頭戴未開機、未連線，或不是頭戴的埠。藍牙埠剛關閉後 Windows 需要幾秒才能重新開啟，程式會自動重試約 15 秒。

**配對成功不等於已建立序列埠。** 此版本使用原廠範例所示的藍牙序列埠傳輸，不包含另一套 BLE GATT 協定。如果 `--list-ports` 找不到 Lite，需要先確認該型號／系統的傳輸方式；不能任選其他裝置的埠。

## 5. 前處理與 MLP：沿用與改動

沿用原 `main.py`：

- 512 Hz、12 秒視窗、2 秒步進。
- 每個完整過去視窗各自去線性趨勢，再用 60 Hz、Q=30 的 `filtfilt` notch。這需要等視窗收滿，但不讀取視窗結束之後的資料。
- Welch：4 秒 Hann、50% 重疊；各頻帶 PSD 數值加總後取 log10，**沒有額外乘頻率間距**，與原程式一致。
- 13 個原頻帶，不加入裝置的 Alpha／Beta／attention，不加入相對功率、不做特徵選擇。
- StandardScaler；MLP `(64,32)`、ReLU、Adam、batch=32、alpha=0.01、learning rate=0.002、max_iter=300、early_stopping=True、random_state=42。

改動：取消利用整批測試資料做三類比例平衡與自我訓練，改用當下單一視窗的直接 MLP 預測。標準化器只在訓練資料上 fit，線上僅 transform。

附帶模型用全部 21 位匿名受試者、3139 個視窗訓練。已另做 21 折 LOSO（每折完整排除一位受試者）：**平均準確率 67.48%**，計算的是加上 `Uncertain` 門檻之前的三類最高分分類。

原 `results_summary.txt` 的 MLP 81.1% 包含整批後處理，不能當成此即時版的表現。重播內建訓練資料只驗證流程；新受試者、真實切換延遲、0.55 門檻的覆蓋率與實機表現尚未驗證。

重新訓練（保留原模型，指定新檔名）：

```bash
python train.py --evaluate --output models/mlp_v002.joblib
python realtime.py --model models/mlp_v002.joblib --port YOUR_PORT
```

程式拒絕覆寫既有模型。模型與同名 `.json` 應一起保存。只載入自己訓練或信任的 joblib 檔。

## 6. 訊號檢查與實機確認

| 設定 | 預設 | 行為 |
|---|---:|---|
| `gap_seconds` | 0.5 秒 | 兩筆原始值接收間隔過大，清空視窗重收 |
| `stale_seconds` | 2 秒 | 沒有新 EEG，隱藏舊預測 |
| `signal_timeout_seconds` | 5 秒 | 缺少新 signal 狀態時暫停預測 |
| `bad_signal_min` | 200 | signal 達此值時清空視窗並暫停 |
| `rate_tolerance` | 0.20 | 收訊時間粗估速率偏離 512 Hz 超過 20%，重收 |
| `confidence_threshold` | 0.55 | 最高模型分數不足時輸出 Uncertain |
| `raw_scale`、`raw_offset` | 1、0 | 即時值轉成訓練資料單位：`raw*scale+offset` |

`signal >= 200` 是可調的初始工程門檻；原廠 README 只列出 signal 欄位，未完整定義數值意義。必須在自己的 Lite 上確認良好接觸、未佩戴時的輸出後調整。此檢查不會自動消除眨眼、眼動或肌肉污染。

先確認舊 txt 記錄的是裝置原始整數還是轉換後單位；單靠檔案無法確認。**預設不縮放**，如舊資料有轉換，應核對舊收訊程式後設定 scale／offset，不能盲目猜比例。請同時核對 512 Hz 是否符合實際收到的資料。

原廠封包可能成批到達，因此主機接收時間只能粗略檢查速率與間斷，不能保證每一筆都沒有遺失；沒有裝置逐筆時間戳與序號時，也無法精確重建所有缺樣。若頻繁觸發 gap／rate mismatch，先查明收訊狀況，再調整容許值。

### 建議實機驗收

1. `--check-sdk` 成功後再配對裝置並列出埠。
2. 佩戴良好，確認 waveform、signal 與 attention 有新資料。
3. 收滿有效 12 秒，確認每約 2 秒出現新的模型輸出，粗估速率接近 512 Hz。
4. 取下／關閉裝置，確認預測被隱藏，不持續顯示舊狀態。
5. 恢復連線後應重新累積完整視窗；若連接埠已失效，停止後重新啟動。
6. 用未參與訓練的受試者，依已知任務流程記錄真實標籤，再評估準確率與切換延遲。

## 7. 紀錄與測試

每次執行都建立獨立的 `outputs/session_…/`：

- `raw.csv`：連續 sample index、主機收到的 Unix／monotonic 時間、裝置原始值；沒有先縮放。
- `predictions.csv`：視窗結束時間、狀態、三類分數、粗估速率、運算時間。
- `events.jsonl`：裝置指標、預測、缺口、錯誤與結束資訊。
- `session.json`：模式、設定與完整模型中繼資料。

可以重播某次紀錄的 `raw.csv`，請保留旁邊的 `session.json` 以還原縮放。重播將原始值按 512 Hz 樣本順序送入，**不還原藍牙封包到達節奏、斷線時間或 signal／attention 事件**；若要比較品質事件請看 events。原始錄製檔不要直接當作跨斷線的完整訓練片段。

```bash
python realtime.py --replay outputs/SESSION_NAME/raw.csv --keep-open
python -m unittest discover -s tests -v
```

已驗證：Mac ARM64／Python 3.11 的原廠 SDK 匯入、拆分 raw 封包、原始程式特徵一致性、完整 20 秒封包到 MLP 流程、12 秒／2 秒排程、缺口、低分、不良訊號、平坦訊號、速率不符、過期預測隱藏及錄製縮放重播。本機首頁與狀態 API 均回應 HTTP 200；原速重播產生五次預測，結束後 API 回報 ended 並隱藏預測。

尚未驗證：實體 Lite 藍牙連線與長時間量測、Windows 原生 SDK 執行、瀏覽器實際渲染與實機分類表現。Windows 檔案已確認為 x86-64；不是在 Windows 上跑過的保證。

## 8. 來源

- 模型、匿名資料：使用者提供的 `115_1_g1_exp3 3.zip`；保留原程式於 reference，未改動原壓縮檔。
- 解析套件：使用者提供的 `BrainLinkParser-Python-main.zip`，對應 [Macrotellect 官方專案](https://github.com/Macrotellect/BrainLinkParser-Python)。本專案用 pySerial 接收 bytes，取代範例 CushySerial；Parser 介面沿用原廠。
- [pySerial API](https://pyserial.readthedocs.io/en/latest/pyserial_api.html)
- [MLPClassifier 文件](https://scikit-learn.org/stable/modules/generated/sklearn.neural_network.MLPClassifier.html)
