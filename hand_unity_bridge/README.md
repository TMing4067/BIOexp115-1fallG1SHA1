# Hand Tracking → Unity BCI Darts 橋接程式

使用 MediaPipe `HandLandmarker`（食指指尖 Landmark 8 + EMA 平滑 `alpha=0.35`）即時偵測手部位置，並透過 UDP (`127.0.0.1:5005`) 控制 Unity 飛鏢遊戲的準心。

## 首次安裝（拿到攝影機後執行一次）
雙擊 **`setup_windows.cmd`**（會建立 `.venv` 並安裝 `opencv-python`、`mediapipe`、`numpy`）。  
模型檔 `hand_landmarker.task` 已隨附於本資料夾，無須重新下載。

## 啟動方式
**遊戲會自己啟動本程式**（`BCI_Darts` 的 `HandBridgeLauncher.cs`）：按 Play 後執行
`hand_bridge.py --camera 0`，並在**螢幕左下角開攝影機預覽視窗**（手部骨架、瞄準點；ECG 波形視窗在右下）。
預覽視窗出現後鍵盤焦點會還給遊戲；按視窗右上角 X 只關掉預覽，追蹤繼續。遊戲結束時送 `quit` 釋放攝影機，
遊戲當掉時本程式也會自行結束（`--parent-pid`）。攝影機編號、預覽視窗（`handPreview`，預設開；關掉 = `--no-preview`
純背景執行）、邊緣留白在 Unity 的 `DartsGame`（`handCamera`、`handPreview`、`handMargin`）設定；
程式輸出在 `outputs/hand_bridge_unity.log`。只需要先執行一次 `setup_windows.cmd`。

要手動執行時：
1. 先開啟 Unity 遊戲（`BCI_Darts` 按 Play）。遊戲開啟 1.5 秒內已收到本程式的訊息就不會再啟動一份，
   所以也可以先執行本程式再按 Play。
2. 雙擊 **`run_windows.cmd`** 選擇模式：
   - **選項 1**：一般鏡頭手部追蹤（`camera 0`，1:1 對應整張畫面）
   - **選項 2**：邊緣留白 12%（`--margin 0.12`，手不用伸到鏡頭最角落就能瞄完整個鏢靶）
   - **選項 3**：無攝影機模擬模式（`--simulate`，測試 UDP → Unity 連線用）
3. 啟動後 Unity 會自動偵測 `hand` 訊號並把 **`[7]` 瞄準來源**切到外部 UDP（仍可隨時按 `7` 切回滑鼠）。

## 預覽視窗快捷鍵
- **`s`**：開關 EMA 平滑（預設開啟，`alpha = 0.35`）
- **`q` / `Esc`**：結束手部追蹤（只在手動執行時；由遊戲啟動時不作用，以免誤關）
- 視窗右上角 **X**：關掉預覽，追蹤繼續
- 預覽寬度預設 560 像素：`--preview-width 0` = 攝影機原尺寸

## 鏡頭畫面視窗
`--camera-view` 另開「BCI Darts - Camera」視窗：只有攝影機拍到的畫面（鏡像），沒有字與手部骨架，
放在預覽視窗右邊。和手部追蹤共用同一支攝影機（Windows 上兩個程式通常不能同時開同一支攝影機）。
遊戲啟動時預設開啟（`DartsGame` 的 `handCameraView`）；按視窗的 X 只關這個視窗，追蹤繼續。

## UDP 協定（送往 `127.0.0.1:5005`）
- `gaze <x> <y>`：食指指尖正規化座標 `0~1`（左上原點，與 Unity `UdpSignalReceiver` 相容）
- `hand tracking | no_hand | no_camera | stopped`：每 0.25 秒回報追蹤狀態
