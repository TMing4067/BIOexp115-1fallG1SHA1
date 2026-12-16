# 驗證紀錄

驗證日期：2026-11-11（Asia/Taipei）

- 測試環境：Mac ARM64、Python 3.11.2；套件版本見 requirements.txt。
- 自動測試：11 項通過（python -m unittest discover -s tests -v）。
- 原廠 SDK：可匯入；拆開的模擬 raw 封包可還原數值 123。
- 封包整合測試：把既有 20 秒 EEG 重新編成 raw 封包，經原廠 SDK 到 MLP，於第 6144、7168、8192、9216、10240 筆產生預測。
- 特徵比對：三種任務的測試片段與原 main.py 在 rtol/atol=1e-12 下相符。
- 原速重播：10240 筆 EEG、五次預測、可用 Ctrl+C 正常關閉並結束紀錄。
- HTTP：首頁與 /api/state 回應 200；結束後 status=ended、prediction=null。
- 未用瀏覽器實際檢視渲染，未連接實體 Lite，未在 Windows 執行原生套件。

## 訓練與評估

- 匿名受試者：21 位。
- 原始檔案：630 個。
- 訓練視窗：3139 個；13 個特徵。
- 類別視窗數（Relax/Focus/Stroop）：[1048, 1047, 1044]。
- 最終模型：StandardScaler + MLP(64,32)，未記錄到訓練警告。
- LOSO 平均準確率：0.674794（67.48%）；受試者間標準差 0.145382。
- 此為最高分三類分類，尚未套用 0.55 的 Uncertain 顯示門檻。
- 每折完整排除一位受試者，不使用測試整批平衡或自我訓練。
- 原報告 81.1% 含整批後處理；此版為可逐視窗預測的不同條件。
- 內建範例是訓練資料，重播成功不能用來宣稱新受試者的正確率。

## 遊戲用二類模型（Windows 驗證）

- 測試環境：Windows 11 x64、Python 3.11.3；requirements.txt 套件版本。
- 自動測試：20 項通過（原 11 項＋focus 9 項）。原 `test_feature_parity_with_supplied_main` 在 Windows（cp950）讀檔失敗，已改為指定 UTF-8。
- 原廠 Windows SDK（.pyd）：`--check-sdk` 成功；raw 封包經 SDK 到二類模型，第一個結果在第 3072 筆，之後每 256 筆一次。
- 特徵比對：25 個特徵與 `reference/main_exp3_final.py` 在 rtol/atol=1e-12 下相符。
- JSON 模型與 scikit-learn LDA 的 predict_proba 相符（rtol 1e-10）。
- 校正：略過與錄製長度正確、斷訊時分段不跨越缺口、校正檔存取與模型不符時拒絕載入。
- 重播（Session，遊戲迴圈方式每幀呼叫 `latest()`）：結果正常、HTTP 首頁與 /api/state 回應 200、結束後 `latest()` 為 None。
- 訓練：6295 個 6 秒視窗（1 秒步進），Relax／Focus 各 21 位受試者。
- LOSO（逐視窗，門檻 0.5）：未校正 0.750（最差 0.517）；以 20 秒 Relax＋20 秒 Focus 個人校正 0.797（最差 0.569）。每折結果見 models/focus_lda.json。
- 未連接實體 Lite，未在遊戲情境（睜眼看螢幕）收集資料。

## 遊戲整合（game_bridge.py → Unity BCI_Darts，Windows 驗證）

- Python 自動測試：26 項通過（上述 20 項＋game_bridge 端對端 4 項＋DartsLink 2 項）。
  端對端測試以獨立程序執行 game_bridge.py，用 UDP socket 代替遊戲接收：校正期間不送 focus、校正進度遞增、
  `eeg calibrated` 只出現一次、二元模式只送 0/1、校正未完成送 `eeg calibrated failed` 且結束碼 1、
  訊號來源錯誤時印出真正原因。
- Unity：修改後的腳本以 Unity 6000.6.8f1 編譯（專案仍為 6000.3.28f1，未在該版本編譯）。
  PlayMode 測試 3 項通過（測試只放在暫存副本，未隨專案附上）：
  1. 以 UDP 送出各種 `eeg`／`focus` 訊息：左下角狀態、校正橫條兩個步驟、選單暫時隱藏、結果彈出字在最上層、
     專注度條數值與警示、2 秒無訊息顯示中斷、`stopped`。
  2. 實際執行 game_bridge.py（S09 四段重播、校正各 15 秒、8 倍速）驅動執行中的遊戲：兩個校正步驟都顯示、
     收到一次校正結果、之後專注度在 0.07～0.75 間隨 Relax／Focus 變化。
  3. 實際執行 game_bridge.py 但資料不足以完成校正：遊戲顯示「校正失敗」。
- 經四個角度的獨立審查與反駁驗證，確認並修正 9 項問題（校正畫面遮住鏢靶、結果彈出字被選單蓋住、
  背景執行、校正失敗被隱藏或誤存、UDP 錯誤中斷收訊、範例重播覆寫玩家校正檔、Ctrl+C 時啟動器強制結束子程式等）。
- 未驗證：實體 BrainLink、在 Unity 6000.3.28f1 編譯、輸出執行檔、實際玩家。

## 實機待確認

- Lite 型號是否在目標系統建立藍牙序列埠。
- 512 Hz 取樣率，以及原始值與舊訓練檔的單位／縮放是否相同。
- signal 數值的實際意義與品質門檻。
- 新受試者表現、狀態切換延遲、長時間穩定性與 Windows 相容性。

完整每折結果、模型設定與資料雜湊：models/mlp.json。
