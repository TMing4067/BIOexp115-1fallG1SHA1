// 生物訊號取樣：500 Hz 讀 A0，經 USB 序列埠（電腦上的 COM 埠）持續送出。
//
// 與原本藍牙版 (biosignal_500hz.ino) 的差別：
//  - 移除 SoftwareSerial 與 HM-10，改用硬體 Serial（USB 線）。
//    SoftwareSerial 傳送時會暫時關閉中斷，可能影響 500 Hz 的取樣時序。
//  - 鮑率 115200（藍牙版為 9600）。
//  - 每筆樣本送完整 10 位元 (0..1023)，藍牙版壓成 8 位元。
//  - 每筆帶 7 位元序號，電腦端可以偵測漏掉的樣本。
//
// 兩種輸出格式（用 OUTPUT_ASCII 切換）：
//  OUTPUT_ASCII 1：每行一個數字。用 Arduino IDE 的「序列繪圖家」(Tools > Serial Plotter，
//                  鮑率 115200) 就能直接看到波形，適合調整類比電路時使用。
//  OUTPUT_ASCII 0：3 位元組二進位封包，給 Python 讀取：
//                    byte0 = 1sssssss   最高位為 1 = 封包開頭，s = 序號低 7 位元
//                    byte1 = 0vvvvvvv   樣本值的高 3 位元
//                    byte2 = 0vvvvvvv   樣本值的低 7 位元
//                  樣本值 = (byte1 << 7) | byte2。只有 byte0 的最高位是 1，
//                  所以電腦從任何位置開始讀都能自行對齊。
//
// 注意：
//  - 電腦開啟這個 COM 埠時，Uno / Nano 會自動重開機，約 2 秒後才開始送資料。
//  - 序列監控視窗與序列繪圖家一次只能開一個，也不能和 Python 同時開同一個 COM 埠。
//  - A0 的輸入電壓必須在 0 到 Vref 之間 (5 V 板子為 0~5 V，3.3 V 板子為 0~3.3 V)。
//  - 上傳程式時，腳位 0 和 1 不要接任何東西。

// 搭配橋接程式的 --serial-format：
//   OUTPUT_ASCII 1  ->  --serial-format ascii   （預設；也能用序列繪圖家看波形）
//   OUTPUT_ASCII 0  ->  --serial-format packet  （有序號，能偵測遺失樣本）
#define OUTPUT_ASCII 1   // 1 = 文字，一行一個數字；0 = 二進位封包
#define TEST_COUNTER 0   // 1 = 送 0..1023 的斜坡（測試傳輸）；0 = 送 A0 的真實取樣

const unsigned long BAUD = 115200;
const unsigned long SAMPLE_INTERVAL_US = 2000;   // 500 Hz -> 每 2000 微秒一筆
// 改取樣率時，橋接程式的 --sample-rate-hz 要一起改（1000 Hz 填 1000）。

unsigned long nextT;
uint8_t seq = 0;
uint16_t ramp = 0;

void setup() {
  Serial.begin(BAUD);
  nextT = micros() + SAMPLE_INTERVAL_US;
}

void loop() {
  if ((long)(micros() - nextT) >= 0) {
    // 固定時程：每次剛好加一個間隔。不要寫成「上次時間 = 現在」，
    // 否則迴圈某一圈被拖慢時會累積誤差。
    nextT += SAMPLE_INTERVAL_US;

#if TEST_COUNTER
    uint16_t v = ramp;
    ramp = (ramp + 1) & 0x3FF;
#else
    uint16_t v = analogRead(A0);          // 10 位元 (0..1023)
#endif

#if OUTPUT_ASCII
    Serial.println(v);
#else
    uint8_t pkt[3];
    pkt[0] = 0x80 | (seq & 0x7F);
    pkt[1] = (v >> 7) & 0x7F;
    pkt[2] = v & 0x7F;
    // 每秒 1500 位元組，115200 鮑率的容量約 11520 位元組/秒，傳送緩衝區不會塞滿，
    // 所以 write 不會卡住取樣時序。
    Serial.write(pkt, 3);
#endif
    seq++;
  }
}
