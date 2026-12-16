// 鍵盤滑鼠模擬來源：在還沒接上生理訊號前，用鍵鼠扮演四個通道。
//   視線   = 滑鼠位置
//   眨眼   = 空白鍵 / 滑鼠左鍵
//   專注度 = ↑ / ↓ (按住) 或滾輪
//   心跳   = 依 BPM 自動產生心跳事件，← / → 調整 BPM
using UnityEngine;

namespace BciDarts
{
    public class KeyboardMouseSimulator : MonoBehaviour
    {
        public BioSignalHub hub;

        [Range(0f, 1f)] public float focus = 0.5f;
        [Range(40f, 180f)] public float bpm = 70f;
        [Tooltip("按住 ↑↓ 時專注度每秒變化量")]
        public float focusKeyRate = 0.6f;
        [Tooltip("按住 ←→ 時 BPM 每秒變化量")]
        public float bpmKeyRate = 25f;
        [Tooltip("模擬眼動儀雜訊的幅度 (Viewport 比例)，0 = 關閉。可用來預先體驗視線抖動。")]
        public float gazeNoise = 0f;

        float beatTimer;

        void Update()
        {
            if (hub == null) return;

            // 視線
            Vector2 m = InputCompat.MousePosition;
            Vector2 vp = new Vector2(m.x / Mathf.Max(1, Screen.width), m.y / Mathf.Max(1, Screen.height));
            if (gazeNoise > 0f)
            {
                float t = Time.time * 6f;
                vp.x += (Mathf.PerlinNoise(t, 0.3f) - 0.5f) * 2f * gazeNoise;
                vp.y += (Mathf.PerlinNoise(0.7f, t) - 0.5f) * 2f * gazeNoise;
            }
            hub.PushGaze(SignalSource.Simulated, vp);

            // 專注度
            float df = 0f;
            if (InputCompat.KeyHeld(KeyCode.UpArrow)) df += focusKeyRate * Time.deltaTime;
            if (InputCompat.KeyHeld(KeyCode.DownArrow)) df -= focusKeyRate * Time.deltaTime;
            df += InputCompat.ScrollSign * 0.05f;
            focus = Mathf.Clamp01(focus + df);
            hub.PushFocus(SignalSource.Simulated, focus);

            // 心跳
            if (InputCompat.KeyHeld(KeyCode.RightArrow)) bpm += bpmKeyRate * Time.deltaTime;
            if (InputCompat.KeyHeld(KeyCode.LeftArrow)) bpm -= bpmKeyRate * Time.deltaTime;
            bpm = Mathf.Clamp(bpm, 40f, 180f);
            hub.PushBpm(SignalSource.Simulated, bpm);
            beatTimer -= Time.unscaledDeltaTime;   // 慢動作時心跳不跟著變慢
            if (beatTimer <= 0f)
            {
                hub.PushBeat(SignalSource.Simulated);
                beatTimer += 60f / bpm;
                if (beatTimer < 0f) beatTimer = 60f / bpm;
            }

            // 眨眼
            if (InputCompat.KeyDown(KeyCode.Space) || InputCompat.MouseLeftDown)
                hub.PushBlink(SignalSource.Simulated);
        }
    }
}
