# BCI 飛鏢 — Unity 鍵鼠測試版

整個 3D 場景（飛鏢機、鏢靶、飛鏢、燈光）、HUD 與音效都由程式碼在執行時產生，
專案裡不需要任何模型、貼圖或音檔，也不需要在編輯器裡手動擺物件。

> 注意：目前版本已用專案本身的 Unity 6000.3.28f1（與 6000.6.8f1）編譯，並以 PlayMode 測試確認
> UDP 訊息、校正畫面、專注度條、實際的 `game_bridge.py`、目標區（半徑、漂移、落點、外觀截圖），
> 以及完整的 301 與 Cricket 對局（Cricket 規則另有 26 項檢查）能正常運作；改版後另以「只用指標 + 眨眼」跑完
> 每個模式的選單 → 校正 → 比賽 → 報告 → 再來一局 → 回選單，並檢查慢動作、心流、心跳脈動與取消校正（測試未隨專案附上）。
> 匯入後若 Console 出現紅色錯誤，請把錯誤訊息整段貼回來。

## 一、安裝與執行（第一次使用 Unity）

1. 到 https://unity.com/download 下載並安裝 **Unity Hub**，註冊帳號後選免費的 Personal 授權。
2. Unity Hub → **Installs → Install Editor**，選標示 **LTS** 的 **Unity 6** 版本。附加模組都不用勾。
3. Unity Hub → **Projects → New project**，範本選 **Universal 3D**，名稱例如 `BciDarts`，按 Create。
   第一次建立約需數分鐘。
4. 編輯器開啟後，把壓縮檔裡的 **`Assets/BciDarts` 資料夾**拖進下方 Project 視窗的 `Assets` 裡
   （或用檔案總管複製到 `你的專案/Assets/` 底下）。
5. 等右下角轉圈結束。下方 **Console** 分頁不應有紅色錯誤。
6. 上方中央 **Game** 分頁左上的比例選單選 **16:9 Aspect**（不要選固定解析度，原因見第八節）。
7. 按上方的 **▶ Play**。用滑鼠點一下遊戲畫面讓它取得鍵盤焦點。再按一次 ▶ 結束。

要輸出成執行檔：**File → Build Profiles**（舊版叫 Build Settings）→ 選 Windows/Mac → **Build**。
若輸出後物件變成粉紅色，請到 Edit → Project Settings → Graphics → Always Included Shaders
加入 `Universal Render Pipeline/Lit` 與 `Universal Render Pipeline/Unlit`。
期末展示直接在編輯器按 Play 也可以。

## 二、操作

| 功能 | 測試版按鍵 | 之後對應的訊號 |
|---|---|---|
| 瞄準 | 滑鼠位置 | 視線座標 (Beam Eye Tracker) |
| 發射 | 空白鍵 / 滑鼠左鍵 | 刻意眨眼 (EEG) |
| 專注度 | ↑ / ↓ 按住，或滾輪 | EEG 分類器 |
| 心率 | ← / → 調整 BPM | ECG R 波 |

**全程都可以只用「指標 + 眨眼」操作**（手部追蹤，沒連上時是滑鼠；眨眼沒連上 EEG 時是空白鍵 / 滑鼠左鍵），
做法見下方「黑板選單與眨眼操作」。以下鍵盤操作全部保留當備援：

| 其他按鍵 | 作用 |
|---|---|
| 1 / 2 / 3 / 4（選單中） | 301 / 501 / 701 / Cricket（規則見下方） |
| D / C（選單中） | 雙倍出 / 任意出（Cricket 不適用）；電腦對手 開 / 關 |
| B（選單中） | 難度：Novice → Hard（電腦 ≈ DARTSLIVE Rt17，心跳抖動 ×1.2）→ Pro（電腦 ≈ PDC 世界前 50，心跳抖動 ×1.5），見第四節 |
| E（選單中） | EEG 個人校正：轉到鏢靶 → 校正 → 轉回黑板（EEG 程式未執行時改為重新啟動它，見第三節） |
| Enter | 開始；報告畫面回選單 |
| N / Tab（報告畫面） | 再來一局（相同設定）/ 下一頁 |
| M | 切換控制模式：手指 → 手指+EEG → 手指+EEG+ECG |
| L（選單中） | 切換中文 / English（也可以在黑板右上角選） |
| 7 / 8 / 9 / 0 | 瞄準（手指）/ 專注 / 心跳 / 眨眼 各通道在「模擬」與「外部 UDP」間切換 |
| R 或 Esc | 回主選單（校正中 Esc = 取消校正） |
| H | 顯示 / 隱藏左下角說明 |

### 黑板選單與眨眼操作

- **開始畫面是機台左側牆上的 3D 黑板**（程式產生：板面貼圖、木框、粉筆槽、粉筆、板擦、聚光燈），粉筆字用標楷體 / Ink Free。
  所有設定都在黑板上：遊戲（301 / 501 / 701 / Cricket）、結鏢、電腦對手、難度、控制模式、EEG 個人校正（含校正結果）、
  開始遊戲；右下角是 EEG / ECG / 手部的連線狀態（只寫一句短的，例如「EEG　頭戴被其他程式佔用」；詳細原因按 H 看左下說明）。
  選中的項目用粉筆圈起來。左下角說明在黑板畫面預設隱藏（H 可顯示）。控制模式稱為「手指」（瞄準用手部追蹤的食指）。
- **中文 / English**：黑板右上角選語言（或按 L），整個遊戲（黑板、比賽畫面、提示、報告）立刻切換，下次開遊戲沿用。
  報告存檔的 CSV / JSON 裡的文字欄位（設定、結果、來源）使用當時的語言。
- **游標**：非瞄準畫面是伸出食指的手（點擊位置 = 指尖）；瞄準時才是準心。手部追蹤連線但沒看到手時，手變灰並顯示「未偵測到手」。
- **手部追蹤的指標範圍**：手能舒服移動的範圍大約只有鏢靶那麼大，所以手部追蹤時指標以畫面中心放大——
  黑板上 1.7 倍（左右）/ 1.2 倍（上下），螢幕按鈕（比賽中的「選單」、報告、取消校正）2.3 / 1.25 倍。
  手在鏢靶範圍內移動就能指到每個項目；「選單」按鈕對應的手部位置在靶外（瞄準時不會誤觸）。滑鼠不放大。
  倍率在 `BlinkPointer` 的 `handReachGain` / `handReachGainScreen` 調整；瞄準本身不受影響。
- **選取規則**：指標停在項目上 0.25 秒 → 項目出現粉紅底線、指尖的圓環填滿、顯示「眨眼選擇」→ 這時眨眼才會選取。
  沒有待選項目時眨眼不做任何事；選取後 1 秒內、以及視角 / 畫面轉換開始後 0.8 秒內（含轉換中）眨眼無效。
- **開始遊戲**：鏡頭從黑板轉身走到瞄準視角（約 1.5 秒），之後的瞄準視角與改版前完全相同。
  **EEG 個人校正**：先轉到瞄準視角再送出校正，校正結束（完成、取消或失敗）停 2 秒顯示結果，再轉回黑板。
- **比賽中回選單**：瞄準時眨眼就是射鏢，所以右上角有「選單」按鈕：指標停在上面 1 秒 → 變橘色「待確認」，
  準心換成手 → 這時眨眼回選單（不會射鏢）；指標移開就取消。
  準心移出鏢靶（超過 `offBoardRadius` = 1.3，雙倍區外緣 = 1）就直接變成手，並提示「右上『選單』可回選單」；
  這時眨眼不射鏢。手部追蹤時鏢靶上準心與手 1:1（`handExactRadius` = 1.05 以內，瞄準手感不變），
  鏢靶外才放大（`handOffBoardGain` = x 4、y 3），手稍微移出鏢靶右上就能到「選單」。參數都在 `DartsGame`。
- **校正中取消**：EEG 程式在校正期間不送眨眼，所以「取消校正」按鈕是指標停留 2 秒就取消（原本的 Esc 仍可用）。
- **賽後報告**（每個模式都有）：總覽（勝負、成績、射出時平均專注度與心率、最高 / 最低心率、一句總結）、
  專注度與心率曲線（標出每一鏢）、落點圖（顏色 = 射出時的專注度）。按鈕「再來一局 / 回選單 / 下一頁」用眨眼選。
  使用模擬訊號時報告上會標示「模擬」。每場的資料存在 `<persistentDataPath>/reports/<日期時間>/`
  （Windows：`%USERPROFILE%/AppData/LocalLow/DefaultCompany/BCI_Darts/reports/`）：`samples.csv`（每 0.1 秒）、
  `darts.csv`（每鏢）、`beats.csv`、`summary.json`；路徑顯示在報告下方。中途離開的比賽不存檔。
- **氛圍**：輕微 Bloom、偏暗偏暖的色調、暗角、靶上方的聚光燈。使用 ECG 心跳的模式下，每次心跳：畫面邊緣變暗並泛紅、
  整體微暗、畫面輕微鼓起與色差，緊接一下較小的「咚」，並有心跳聲（比改版初版明顯）；
  BPM 越高越明顯（60 BPM = 1 倍、120 BPM = 2 倍，上限 2.2 倍）。
  **心流**（使用 EEG 專注度的模式、比賽中）：專注度越高（平滑 1.5 秒）周圍越暗、越不飽和、背景越模糊、音樂越悶，靶面保持清晰；
  校正、選單、報告時不作用。這是神經回饋迴圈，預設強度 0.5。
- **關鍵鏢慢動作**：出鏢瞬間靶上有結束區在閃爍（這一鏢可能結束比賽），這一鏢就以慢動作飛行（時間 0.12 倍、鏡頭跟著飛鏢，
  音樂音調降低，整段約 2.2～2.6 秒），不論有沒有打中；打中結束區時閃一下。Cricket 沒有結束區提示，所以沒有慢動作。

瞄準時靶面上會出現**目標區**（仿 FF7 Remake 的射飛鏢，但沒有倒數計時）：

- 黃綠色小圈 = 瞄準點（視線 + 漂移 + 心跳抖動之後的位置）；白色小圓點是原始視線位置。
- 青色光暈 = 誤差範圍。眨眼發射時，落點是以瞄準點為中心的**高斯分布**（越靠中心機率越高），
  並截斷在光暈邊緣的亮線以內；光暈的亮度就是照這個分布畫的。
  越專注圈越小、標準差也越小：半徑完全專注 0.05（比內紅心還小）～完全不專注 0.40（靶半徑 = 1），
  標準差 = 半徑 × 0.5（約 86% 的落點本來就在圈內，超出的重抽）。
  專注度會先經過曲線 (原始值 ^ 1.4) 再使用，需要更高的原始專注度才接近 100%。
- 外圈細弧與三角形會緩慢旋轉，顏色隨專注度由橘（不專注）變淡青（專注）。
- 瞄準點本身只在一個小圓內不規則地隨機漂移：完全不專注時最多 0.08，漂移量 = (1 − 專注度)²，
  專注度 0.5 剩 25%、0.9 只剩約 1%。隨機性主要在落點，不在準心移動。
  僅視線模式（M）不漂移，半徑固定 0.2。

### Cricket（主選單按 4）

- 目標是 **20、19、18、17、16、15 與紅心（BULL）**，每個要打中 3 個標記才「封閉」。
  標記：單倍 1、雙倍 2、三倍 3；外紅心 1、內紅心 2。1～14 與出界沒有標記。
- 自己已封閉、對手還沒封閉的目標，多打的標記每個得該數字的分數（紅心 25）。雙方都封閉 = 死區，再打中沒有作用。
- **七個目標全部封閉且分數不低於對手**就立刻獲勝（分數相同時先封閉完的一方贏）。沒有爆鏢、沒有雙倍出。
- 回合數：Novice / Hard 15 回合，Pro 10 回合。回合用完時分數高者獲勝；分數相同比封閉用的標記數；再相同為平手。
- 對電腦時的**開局分數（讓分）**：Novice、Hard 不讓分，Pro 玩家先得 60 分（Pro 電腦很強，見下方模擬）。
- 沒有電腦對手（C 關閉）= 練習模式：沒有分數，越少回合封閉全部目標越好，結算顯示回合數與 MPR。
- 畫面：左上是計分板（左欄玩家、右欄電腦；`/` = 1、`X` = 2、圈起來的 X = 封閉；死區變暗並劃線）；
  計分列顯示分數（練習時顯示已封閉幾個目標）；左側「本回合」每鏢顯示命中區、有效標記與得分，下方小計為本回合標記數。
- 鏢靶像 DARTSLIVE 一樣換成 Cricket 配色（原本的黑白紅綠不顯示）：**還需要打的目標 = 黃色**（單倍區淡黃、倍數區與內紅心亮黃），
  **其他數字（1～14）= 灰色**；只有玩家封閉的目標 = 藍色，只有電腦封閉 = 紅色，雙方都封閉（死區）= 變回灰色。命中時亮白光。
- 鏢靶以外（機台、牆面、燈條、側邊補光）在 Cricket 時改成黑色系，畫面只剩鏢靶是亮的；主選單選到 [4] 時就會預覽。
  301 / 501 / 701 維持原本的設計。
- 電腦（`CricketBot.cs`）：每鏢在 20～15 的三倍區與紅心中選期望價值最高的——落後就在自己已封閉的數字上得分，
  領先就去封閉對手還能得分的數字；越不準的電腦越晚去打紅心。準度和 01 一樣依難度：
  模擬中單獨封閉全部目標平均 Novice 11.7 回合（MPR 2.3）、Hard 6.0 回合（MPR 4.5，與 Rt17 的校正一致）、Pro 3.5 回合（MPR 7.2）。
- 心跳抖動的難度倍率同樣適用。規則在 `Cricket.cs`。

## 三、接上真實生理訊號

遊戲只從 `BioSignalHub` 讀四個通道，來源是誰它不在乎。目前有兩個來源：

- `KeyboardMouseSimulator`：鍵鼠模擬（來源 = 模擬）
- `UdpSignalReceiver`：監聽 UDP 埠 5005 的文字訊息（來源 = 外部）

你們的 Python 分析程式只要送出以下文字（一個封包可多行）：

```
gaze 0.52 0.31     視線，x y 為 0~1，原點在螢幕左上角
focus 0.8          專注度 0~1（只有兩類就送 0 或 1，遊戲端會平滑）
beat               偵測到一次 R 波；也可寫 beat 72 順便帶 BPM
bpm 72             目前心率（可省略，會由 beat 間隔估算）
blink              偵測到一次刻意眨眼
```

`bci_udp.py`（放在 `brainlink_focus/`）已包好：

```python
from bci_udp import DartsLink
link = DartsLink()
link.focus(0.8); link.beat(); link.blink(); link.gaze(x / screen_w, y / screen_h)
```

測試流程：Unity 按 Play → 另開終端機執行 `python bci_udp.py`（會送假資料）→
左下角 UDP 狀態變成「接收中」→ 按 7/8/9/0 把通道切到外部。
可以一次只切一個通道，例如先接 ECG、其餘繼續用鍵鼠。

### EEG 專注度（已整合：BrainLink → 分類器 → 遊戲）

收訊與分類器在同層資料夾 `brainlink_focus/`（Python 3.11 環境已建好）。執行順序：

1. 打開 BrainLink 頭戴（已在 Windows 藍牙設定配對過即可，不必另外連線），Unity 按 **Play**（或開啟輸出的執行檔）。
2. **遊戲會自己啟動 EEG 程式並連上頭戴**（`EegBridgeLauncher.cs`，不必再執行 `run_windows.cmd`）：
   - 在背景執行 `brainlink_focus/.venv` 的 Python：
     `game_bridge.py --port auto --wait-for-headset --parent-pid <遊戲> --calibration players/game.json`。
   - 自動找出頭戴的藍牙序列埠（重新配對後埠號改變也沒關係）。頭戴還沒開機、被其他程式占用或中途斷線時，
     左下角顯示原因（「找不到頭戴…」「頭戴被其他程式占用」「頭戴斷線，重新尋找中」）並持續重新尋找，
     開機或關掉占用的程式後會自己連上。同一時間只能有一個程式使用頭戴，請關閉 `115-1_brainlink.exe` 等收訊程式。
   - 連上後專注度自動切到「外部 UDP」並跳出「已連上 BrainLink」（之後仍可按 8 切回模擬）。
   - 遊戲結束（或停止 Play）時送 `quit` 讓它正常結束、釋放頭戴；萬一遊戲當掉，它也會在遊戲行程消失後自行結束。
   - 校正檔 `brainlink_focus/players/game.json`：第一次沒有，主選單按 **E** 校正後寫入，之後每次開遊戲沿用。
     換人時按 E 重新校正。
   - 程式輸出在 `brainlink_focus/outputs/game_bridge_unity.log`；意外結束時自動重啟 3 次，之後主選單按 E 重試。
   - 設定在 `DartsGame` 的「EEG (BrainLink) 自動連線」：`autoStartEeg`（關閉 = 不自動啟動）、
     `brainlinkFolder`（留空 = 從專案／執行檔往上層找 `brainlink_focus`）、`eegPlayerFile`（校正檔名稱）。
     輸出執行檔時，`brainlink_focus` 資料夾要放在執行檔的上層資料夾之一（或設定 `brainlinkFolder`）。

   **手動執行**（例如沒有裝置時重播範例資料）：先執行 `brainlink_focus/run_windows.cmd` 選 **4**（BrainLink）
   或 **5**（重播範例），再按 Play。遊戲開啟 1.5 秒內收到 EEG 訊息時就不會再自己啟動一份。
   選 4 時會自動找出頭戴的序列埠，找不到時會列出每個埠的原因，可按 Enter 重試或手動輸入；
   接著輸入玩家名稱：第一次會先做個人校正，校正檔存成 `players/<名稱>.json`，之後可沿用。
   選 5 每次都用範例資料校正 15 秒，不寫入任何玩家的校正檔。
   也可直接下指令：

   ```bash
   cd brainlink_focus
   .venv\Scripts\python.exe game_bridge.py --port auto --calibrate --calibration players/p1.json   # 第一次
   .venv\Scripts\python.exe game_bridge.py --port auto --calibration players/p1.json               # 之後
   .venv\Scripts\python.exe game_bridge.py --port auto --mode binary                               # 只送 0/1
   ```

3. 專注度在 EEG 程式第一次連上時自動切到「外部 UDP」（按 **8** 可切換）。
4. 要重新校正（例如換人、重戴頭戴、校正不佳）：在主選單按 **E**，不必重開 Python。
   遊戲會把 `calibrate` 回傳給 `game_bridge.py`，立刻依序錄製放鬆與專注（秒數同 `--calibration-seconds`），
   完成後套用並覆寫 `--calibration` 指定的玩家檔（沒有指定就只套用不存檔）。
   校正失敗時沿用原本的校正。校正中選單按鍵暫停，Enter 不會開始遊戲。
5. 校正中（啟動時的校正或主選單 E）按 **Esc** 可取消，例如訊號一直不良時（否則每段最多等約 100 秒才判定失敗）。
   取消後沿用原本的校正：主選單發起的就是校正前用的那一份；啟動時的校正則改用 `--calibration` 指定的既有玩家檔
   （沒有就不校正）。玩家檔不會被覆寫。

遊戲端會看到：

- **校正畫面**：校正時（啟動時 `--calibrate`，或主選單按 E）計分列下方出現橫條（不遮住鏢靶；選單／結算畫面暫時隱藏），依序指示
  「放鬆」與「專注」各 30 秒（前 3 秒不計），顯示進度與訊號是否良好。結束時跳出
  「EEG 校正完成」、「校正不佳，請重新校正」或「校正失敗，請檢查頭戴後重新校正」
  （訊號不足、裝置錯誤或中途按 Ctrl+C），按 Esc 取消時跳出「已取消校正，沿用原本的校正」；
  左下角也會保留「校正良好／不佳／失敗」（取消不改變這一項）。
  校正請在遊戲情境下做（**睜眼**看著鏢靶放鬆，再專心瞄準）。分類器的 Relax 是閉眼錄的，
  放鬆階段若閉眼，之後光是睜眼專注度就會偏高。
- 遊戲已設為在背景也繼續執行（`Application.runInBackground`），終端機在前景時校正畫面照樣更新。
- **左下角 EEG 狀態**：啟動 EEG 程式中／尋找頭戴中／頭戴被其他程式占用／收集中 xx%／正常／接觸不良／收訊中斷／已停止等。
- **專注度條**：切到外部後，訊號不正常時標題下方顯示原因（收集中、接觸不良、EEG 未連線…），
  此時專注度停在最後一個有效值（二元模式下可能停在 1 = 完全不晃，請留意這行提示）。

專注度每 0.5 秒更新一次，取最近 6 秒腦波。狀態改變後約需 3 秒以上準心晃動才會明顯改變，
這是視窗長度造成的，不是遊戲延遲。分類器的準確率與限制見 `brainlink_focus/README.md` 第 0 節。

新增的 UDP 訊息（Python 端 `DartsLink.eeg()`；遊戲端 `UdpSignalReceiver` 解析）：

```
eeg ok | uncertain | poor_signal | stale | ...     EEG 狀態，每 0.25 秒一次
eeg searching scanning | not_found | busy | lost   尚未連上頭戴（busy = 被其他程式占用，lost = 斷線）
eeg warming_up 0.4                                 收集中，6 秒視窗已收集 40%
eeg calibrating Relax 0.35 ok                      校正中：階段、進度、訊號狀態
eeg calibrated ok | poor | failed | cancelled      校正結束（poor = 建議重新校正，failed = 未完成，cancelled = 玩家取消）
eeg stopped                                        Python 端結束
```

反方向（遊戲 → Python，送回 `game_bridge.py` 送出 eeg 訊息的埠；Python 端 `DartsLink.receive()`）：

```
calibrate                                          主選單按 E：立刻重新校正
calibrate cancel                                   校正中按 Esc：取消校正
quit                                               遊戲結束：game_bridge.py 結束並釋放頭戴
```

### 手部追蹤與 ECG：遊戲也會自己啟動

和 EEG 一樣，按 Play（或開啟執行檔）後遊戲會在背景啟動另外兩支程式，結束時送 `quit` 讓它們收尾
（釋放攝影機、序列埠），遊戲當掉時它們也會自行結束（`--parent-pid`）。不必再另開視窗執行
`hand_unity_bridge/run_windows.cmd` 或 `ecg_unity_bridge/start_windows.bat`；
遊戲開啟後短時間內已收到它們的訊息（手動執行中）就不會再啟動一份。

| | 手部追蹤（`HandBridgeLauncher.cs`） | ECG（`EcgBridgeLauncher.cs`） |
|---|---|---|
| 執行 | `hand_unity_bridge/hand_bridge.py --camera 0 --camera-view`（開預覽視窗與鏡頭畫面視窗） | `ecg_unity_bridge/run.py`（來源依 `bridge_config.json`） |
| Python | `hand_unity_bridge/.venv`（先執行一次 `setup_windows.cmd`） | 資料夾有 `.venv` 就用，否則用系統的 Python 3（`py -3`；序列埠模式需要 pyserial） |
| 連上後 | 瞄準自動切到攝影機（[7]） | 第一次追蹤到**真實**心跳時心跳切到 ECG（[9]）；模擬訊號不切換 |
| 左下角 | [7] 那一行後面：追蹤中／未偵測到手／找不到攝影機… | [9] 那一行後面：學習訊號中／追蹤中／沒有心跳／訊號不良／資料中斷，模擬時加註（模擬訊號） |
| 紀錄 | `hand_unity_bridge/outputs/hand_bridge_unity.log` | `ecg_unity_bridge/outputs/ecg_bridge_unity.log` |
| 設定（DartsGame） | `autoStartHand`、`handFolder`、`handCamera`、`handPreview`（攝影機預覽視窗，預設開，螢幕左下；按 X 只關預覽）、`handCameraView`（只有畫面、沒有字與骨架的鏡頭視窗，預設開，在預覽右邊）、`handMargin` | `autoStartEcg`、`ecgFolder`、`ecgArguments`（覆寫設定檔） |

- **ECG 訊號來源**：`ecg_unity_bridge/bridge_config.json` 預設 `"source": "simulate"`（假訊號）。
  接 Arduino 時改成 `"source": "serial"`，`"serial_port"` 填 `"auto"`（自動找 USB 連接的 Arduino，
  不會選到藍牙埠，所以不會搶走 BrainLink）或固定的 `"COM5"`；藍牙 ECG 模組一定要填 COM 埠。
  也可以只在遊戲設定 `ecgArguments`，例如 `--source serial --serial-port auto`。
- 程式意外結束時自動重啟 3 次，之後左下角顯示「未執行（按 7／9 重試）」：按 7 或 9 切到外部時會顯示原因並再試一次。
- ECG 比 EEG 早一點啟動：EEG 程式找頭戴時會逐一試開序列埠，先讓 ECG 拿到 Arduino 的埠。

視線對應的前提是遊戲畫面佔滿整個螢幕（輸出執行檔全螢幕，或 Game 視窗選 Play Maximized 後全螢幕），
否則螢幕座標與遊戲畫面座標會有偏移。

若想不經 Python、直接在 Unity 裡接 SDK（例如 Beam 的 Unity 套件），寫一個腳本呼叫
`hub.PushGaze(SignalSource.External, viewport)` 等函式即可，寫法參考 `UdpSignalReceiver.cs`。

## 四、調整手感與難度

想在 Inspector 調參數：Hierarchy 右鍵 → Create Empty → Add Component → 搜尋 `DartsGame`，
之後參數會存在場景裡（記得 Ctrl+S）。主要參數：

- `zoneMinRadius` / `zoneMaxRadius` / `zoneFocusExponent`：目標區（誤差範圍）在完全專注／完全不專注時的半徑與曲線
- `zoneRadiusNoEeg`：僅視線模式的固定半徑
- `landingSigma`：落點標準差 = 半徑 × 此值（預設 0.5；越小越集中在圈心）
- `focusCurveExponent`：遊戲使用的專注度 = 原始專注度 ^ 此值（預設 1.4；1 = 不調整，越大越難接近 100%）
- `driftRadius` / `driftSpeed`：完全不專注時瞄準點隨機漂移的最大距離與速度（0 = 不漂移）
- `driftFocusExponent`：漂移量 = (1 − 專注度) ^ 此值；預設 2，越大越「稍微專注就穩」
- `heartAmplitude` / `heartDecay` / `heartOscillation`：每次心跳的徑向抖動（BPM ≤ 80 時的幅度、衰減、頻率）
- `heartBpmPivot` / `heartBpmGrowth` / `heartMaxAmplitude`：心跳抖動隨 BPM 指數增加：
  幅度 = `heartAmplitude` × `heartBpmGrowth` ^ max(0, BPM − `heartBpmPivot`)，不超過 `heartMaxAmplitude`，
  再乘上難度倍率 `heartScaleNovice` / `heartScaleHard` / `heartScalePro`（預設 1 / 1.2 / 1.5）。
  預設 0.105 × 1.15^(BPM − 80)：80 BPM 與原本相同，85 約 2 倍，90 約 4 倍，約 93 BPM 達上限 0.6（Novice）
- `blinkCooldown`：眨眼冷卻
- `cpuLevel`：難度（主選單 B 切換：電腦對手的準度與玩家的心跳抖動倍率）；`cpuSpread` / `cpuHardSpread` / `cpuProSpread`：三種難度的落點標準差
- `cricketRounds` / `cricketRoundsPro`：Cricket 回合數（預設 15 / Pro 10）；`cricketHandicapNovice` / `Hard` / `Pro`：開局分數差，正 = 玩家先得、負 = 電腦先得（預設 0 / 0 / +60）；
  `cricketTargetColor` / `cricketGreyColor`：目標黃色 / 非目標灰色；`cricketPlayerColor` / `cricketCpuColor`：只有玩家 / 電腦封閉的顏色。
  機台深色主題的顏色在 `SceneBuilder.BuildCabinet()`（每個材質的第二個顏色）與 `ApplyTheme()`
- `BioSignalHub` 上的 `focusSmoothTime`、`externalGazeSmoothTime`：訊號平滑

- 改版的參數（同一個物件上；`Atmosphere`、`SlowMotion` 沒有手動加上時遊戲會自動加，要在 Inspector 調整就先 Add Component）：
  - `DartsGame`：`transitionTime`（視角轉換秒數）、`walkBob`（轉換時的步伐晃動）、`saveReports`（報告存檔）
  - `Atmosphere`：Bloom / 暗角 / 色調 / 聚光燈各自的開關與強度；心跳脈動 `enableHeartPulse`、`heartVignette`、`heartColor` / `heartColorAmount`（泛紅）、`heartExposure`（變暗）、
    `heartBulge`（鼓起）、`heartAberration`（色差）、`heartDoubleBeat`（第二下「咚」）、`heartMaxScale`；
    心流 `enableFlow`、總強度 `flowStrength`（0～1，預設 0.5）、`flowSmoothing`、暗角 / 去飽和 / 景深 / 低通各自的開關與強度
  - `SlowMotion`：`enableSlowMotion`、`forCpu`（電腦的鏢也放慢）、`slowScale`、`rampIn` / `rampOut`、`musicPitch`、`maxRealTime`、`hitFlash`
  - `BlinkPointer`：`smoothTime`（指標平滑）、`selectLockout`、`transitionLockout`

準心與目標區計算集中在 `DartsGame.UpdateAim()`，落點在 `ThrowDart()` 呼叫的 `SampleLanding()`（截斷高斯分布）；
計分在 `Score01()` / `ScoreCricket()`；
目標區外觀在 `SceneBuilder.BuildCrosshair()` / `SetZone()`；鏢靶各圈半徑在 `Board.cs` 開頭。

### 電腦難度

| 難度 | 落點標準差（靶面單位） | 對應水準 | 本遊戲 501 三鏢平均（任意出 / 雙倍出） |
|---|---|---|---|
| Novice | 0.15 | 原本的電腦（換算約 DARTSLIVE Rt8） | 48 / 43 |
| Hard | 0.076 | DARTSLIVE Rt17 | 90 / 86 |
| Pro | 0.039 | PDC 世界前 50（鋼鏢三鏢平均約 93） | 134 / 138 |

- Novice 的瞄準規則與準度都沒有改（`DartsGame.CpuAim()`）。
- Hard / Pro（`CpuBot.cs`）：每一鏢都選讓「打完這局的期望回合數」最少的目標，依自己的命中機率用動態規劃計算
  （爆鏢退回回合開始的分數，規則與遊戲相同）。所以大多時候打 T20，但會依剩餘分數改打 T19 或紅心來避開難收的分數；
  收尾例如 170 → T20、81 → T19 留 D12、剩 50 只剩一鏢時打紅心。雙倍出剩 3 分只剩一鏢時，有時會故意爆鏢
  退回回合開始的分數（規則允許，比留 D1 更容易打完）。模擬驗證：預測的期望回合數與實際模擬相差不到 2%。
  瞄準表在開局時於背景執行緒計算（約 0.2～0.5 秒），之後每鏢不到 1 毫秒。
- 同樣的分數一定選同樣的目標（最佳策略是固定的），加上 Pro 在本靶 T20 命中率約 78%，所以 Pro 每局的開局常常很像
  （連續 T20）；這是準度造成的，不是隨機數的問題。
- 校正方式（腳本在 `Tools/bot_calibration/`，需 numpy）：
  - **Hard**：DARTSLIVE 的 RATING 是 01 與 Cricket 兩項 80% STATS 各自換算等級後平均。
    在本鏢靶上以 DARTSLIVE 計分（整個紅心 50 分）模擬，標準差 0.076 時 01 約 129（Rt17.8）、
    Cricket 約 4.54 MPR（Rt17.2），平均 Rt17.5（Rt17 的中間；Rt17.0～18.0 對應 0.0785～0.0732，腳本 `rt17.py`）。
    （之前的 Rt15 版本為 0.087，三鏢平均 79 / 76。）
    兩項分開看會差約一級，因為本遊戲的紅心比真實電子靶大，整個紅心算 50 分時 01 偏高；
    Cricket 主要看三倍區，所以兩者平均。（最初的 Rt12 版本為 0.106，三鏢平均 66 / 62。）
  - **Pro**：PDC 沒有可直接取得的完整季平均排名，取世界第 50 名左右的三鏢平均約 93（估計值）。
    在標準鋼鏢靶（雙倍區外緣半徑 170 mm）上用同一套收尾策略模擬 501 雙倍出，每軸 7.4 mm 時平均 93
    （T20 命中率約 40%，與職業選手相符），再依電子靶 15.5 吋靶面與投擲距離 2.44 m / 2.37 m 換算為 0.039。
  - 本遊戲的三倍區、雙倍區與紅心都比真實鏢靶寬，所以同樣的選手在這裡分數會比較高
    （Pro 在本靶的三鏢平均 130 以上）。

## 五、背景音樂

把音檔（mp3 / ogg / wav）放到 `Assets/BciDarts/Resources/Music/`，依用途命名：

| 檔名 | 播放時機 |
|---|---|
| `menu` | 主選單 |
| `play` | 遊玩中 |
| `result` | 結算畫面（可省略，省略時沿用遊玩音樂） |

例如 `menu.mp3`、`play.mp3`。放好後回到 Unity 等它匯入完，按 Play 就會播放，
切換階段時自動淡入淡出。沒放檔案不會出錯，只是沒有音樂。

- 音量與淡入淡出時間：`MusicPlayer` 的 `volume`、`fadeTime`。
  要在 Inspector 調整，就在掛 `DartsGame` 的物件上再 Add Component → `MusicPlayer`
  （也可以直接把音檔拖到它的三個欄位，就不必照檔名放）。
- 想加更多階段（例如電腦回合換一首）：在 `MusicPlayer` 加一個 `AudioClip` 欄位，
  然後在 `DartsGame.cs` 對應的位置呼叫 `music.Play(那個欄位)`。
  目前呼叫的位置是 `MenuPhase()`、`PlayPhase()`、`ResultPhase()` 的開頭。
- 音效也能換成真實錄音：在 `Sfx.cs` 把對應的 `AudioClip`（例如 `hit`）改成
  `Resources.Load<AudioClip>("Sfx/hit")`，並把音檔放到 `Resources/Sfx/`。
- 請使用可自由使用的音樂（例如 YouTube 音效庫、Pixabay Music），並留意授權標示要求。

## 六、檔案說明

| 檔案 | 內容 |
|---|---|
| `DartsGame.cs` | 01 與 Cricket 的回合與計分、電腦對手、鏡頭、準心與目標區計算、Cricket 封閉區域上色 |
| `DartsGameFlow.cs` | 流程（partial）：黑板選單 → 視角轉換 → 比賽 → 報告；EEG 校正流程；選單按鈕；慢動作鏡頭；比賽記錄 |
| `BlinkPointer.cs` | 全遊戲共用的「指標 + 眨眼」選取（待選、長按、待確認、防誤觸鎖定、手部追蹤時放大範圍） |
| `HandCursor.cs` | 程式繪製的手形游標（粉筆版 / 白色描邊版、填滿環、點下去動作、未偵測到手） |
| `BlackboardMenu.cs` | 3D 黑板與粉筆字選單 |
| `StrokeGraphic.cs` | 自訂 UI 圖形：粉筆線條、報告曲線、落點圖 |
| `Atmosphere.cs` | URP 後製（Bloom、暗角、色調、景深）、心跳脈動、心流效果、靶上方聚光燈 |
| `SlowMotion.cs` | 關鍵鏢慢動作（timeScale、音樂音調、看門狗） |
| `Loc.cs` | 中英文切換：`L.T("中文", "English")`、固定文字的 `L.Bind`，語言存在 PlayerPrefs |
| `MatchRecorder.cs` | 比賽記錄（每 0.1 秒、每鏢、心跳）與 CSV / JSON 存檔 |
| `ReportView.cs` | 賽後報告畫面（總覽、曲線、落點圖） |
| `CpuBot.cs` | 01 的 Hard / Pro 電腦的出手誤差與瞄準策略 |
| `Cricket.cs` | Cricket 規則（標記、封閉、得分、勝負、讓分、MPR） |
| `CricketBot.cs` | Cricket 的電腦（三種難度） |
| `BioSignalHub.cs` | 四個訊號通道的中樞 |
| `KeyboardMouseSimulator.cs` | 鍵鼠模擬來源 |
| `UdpSignalReceiver.cs` | UDP 外部來源（含 `eeg`、`hand`、`ecg` 狀態訊息） |
| `BridgeLauncher.cs` | 自動啟動外部 Python 程式的共同邏輯（啟動、自動重啟、送 quit、紀錄） |
| `EegBridgeLauncher.cs` | 遊戲開啟時自動啟動 `brainlink_focus/game_bridge.py`（自動找頭戴），結束時關閉 |
| `HandBridgeLauncher.cs` | 遊戲開啟時自動啟動 `hand_unity_bridge/hand_bridge.py`（攝影機手部追蹤），結束時關閉 |
| `EcgBridgeLauncher.cs` | 遊戲開啟時自動啟動 `ecg_unity_bridge/run.py`（ECG 心跳），結束時關閉 |
| `InputCompat.cs` | 新舊輸入系統相容 |
| `Board.cs` | 鏢靶幾何與計分 |
| `SceneBuilder.cs` | 飛鏢機、鏢靶、燈光、準心的建構 |
| `Dart.cs` | 飛鏢模型、拋物線飛行、命中震動 |
| `Hud.cs` | 所有 UI（含 EEG 校正畫面、Cricket 計分板） |
| `LightShow.cs` | 機台 LED 待機動畫、紅心與爆鏢的刷光特效 |
| `MusicPlayer.cs` | 背景音樂與淡入淡出 |
| `ProcMesh.cs` / `Mats.cs` / `Sfx.cs` | 程序化網格、材質、音效 |

## 七、之後想升級美術

目前的機台與飛鏢是用方塊、圓柱和程式產生的網格組成。要換成正式模型時：
用 Blender 建模或從 Unity Asset Store 下載後匯入，再把 `SceneBuilder.BuildCabinet()`
或 `Dart.Create()` 裡產生物件的部分改成 `Instantiate(你的 Prefab)`。
鏢靶分區建議保留程式產生的版本，因為亮燈與計分都依賴它。
想要霓虹發光感，可在場景的 Global Volume 加 Bloom。

## 八、畫面與文字清晰度

- **Game 視窗不要選固定解析度**（如 Full HD 1920x1080）。視窗比 1920x1080 小時，Unity 會先畫成
  1920x1080 再縮小顯示，文字就會糊。請改選 **16:9 Aspect**，並確認旁邊的 **Scale 滑桿在 1x**。
- Play 按鈕左邊的下拉選單選 **Play Maximized**，遊戲畫面會放大到整個編輯器。
- 最清晰的方式是輸出執行檔全螢幕執行。
- 程式啟動時會自動開啟 4x 反鋸齒（MSAA），讓 3D 邊緣較平滑。這會修改專案的 URP 設定檔；
  不想要可把 `DartsGame` 的 `antiAliasing` 取消勾選。

## 九、常見問題

- **物件是粉紅色**：專案的渲染管線與 Shader 不合，確認範本是 Universal 3D。
- **按鍵沒反應**：先用滑鼠點一下 Game 視窗。
- **中文字變方塊**：系統缺少中文字型時才會發生，Windows / macOS 一般不會。
- **UDP 顯示無法開啟**：5005 埠被佔用，改 `DartsGame` 的 `udpPort` 並同步改 Python 端。
- 這份腳本會在任何場景按 Play 時自動建立遊戲；若專案之後有其他場景不想要它，
  刪掉 `DartsGame.cs` 最底下的 `Bootstrap` 類別，並在飛鏢場景手動放一個掛 `DartsGame` 的物件。
