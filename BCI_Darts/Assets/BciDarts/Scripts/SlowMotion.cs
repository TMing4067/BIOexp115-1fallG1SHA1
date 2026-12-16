// 關鍵鏢慢動作：玩家出鏢的那一刻靶上有結束區在閃爍 (這一鏢有機會結束比賽)，這一鏢就慢動作飛行，不論有沒有打中。
//   Time.timeScale 約 0.2 秒內降到 0.12，命中後 0.4 秒內恢復到 1；音樂音調同步降低 (心跳聲不受影響)。
//   整段 (含恢復) 控制在約 2.6 秒實際時間內：飛行時間依此計算 (FlightDuration)。(試玩後調慢：原本 0.3 / 1.5 秒)
//   所有計時用 unscaled 時間。任何離開比賽的路徑都要呼叫 ForceRestore()；另有看門狗，超時自動還原。
using UnityEngine;

namespace BciDarts
{
    public class SlowMotion : MonoBehaviour
    {
        [Tooltip("玩家的關鍵鏢使用慢動作")]
        public bool enableSlowMotion = true;
        [Tooltip("電腦的關鍵鏢也放慢")]
        public bool forCpu = false;
        [Range(0.05f, 1f)] public float slowScale = 0.12f;
        [Tooltip("降到慢速所需的實際時間 (秒)")]
        public float rampIn = 0.2f;
        [Tooltip("命中後恢復所需的實際時間 (秒)")]
        public float rampOut = 0.4f;
        [Tooltip("慢動作時音樂的音調")]
        [Range(0.3f, 1f)] public float musicPitch = 0.5f;
        [Tooltip("整段慢動作 (含恢復) 的實際時間上限 (秒)")]
        public float maxRealTime = 2.6f;
        [Tooltip("打中結束區時的閃光")]
        public bool hitFlash = true;

        /// <summary>正常速度 (測試加速用；一般為 1)。</summary>
        public static float BaseTimeScale = 1f;

        public MusicPlayer music;
        enum Phase { Off, In, Out }
        Phase phase = Phase.Off;
        float phaseStart, startTime, outFrom = 1f;

        public bool Active { get { return phase != Phase.Off; } }

        /// <summary>慢動作中飛鏢的飛行時間 (遊戲時間)：讓實際飛行約 maxRealTime - rampOut 秒。</summary>
        public float FlightDuration
        {
            get
            {
                float real = Mathf.Max(0.3f, maxRealTime - rampOut - 0.1f);
                // 降速期間平均約 (1 + slow) / 2，之後是 slow
                return rampIn * (1f + slowScale) * 0.5f + Mathf.Max(0f, real - rampIn) * slowScale;
            }
        }

        public void Begin()
        {
            phase = Phase.In;
            phaseStart = startTime = Time.unscaledTime;
        }

        /// <summary>飛鏢命中後呼叫：rampOut 秒內恢復正常速度。</summary>
        public void EndAfterHit()
        {
            if (phase == Phase.Off) return;
            outFrom = Time.timeScale / Mathf.Max(0.001f, BaseTimeScale);
            phase = Phase.Out;
            phaseStart = Time.unscaledTime;
        }

        /// <summary>立即還原 timeScale 與音樂音調 (離開比賽、例外、停用時)。</summary>
        public void ForceRestore()
        {
            phase = Phase.Off;
            Time.timeScale = BaseTimeScale;
            if (music != null) music.SetPitch(1f);
        }

        void Update()
        {
            if (phase == Phase.Off) return;
            float now = Time.unscaledTime;
            float k;   // 1 = 正常、slowScale = 最慢
            if (phase == Phase.In)
                k = Mathf.Lerp(1f, slowScale, Mathf.SmoothStep(0f, 1f, (now - phaseStart) / Mathf.Max(0.01f, rampIn)));
            else
            {
                float u = (now - phaseStart) / Mathf.Max(0.01f, rampOut);
                k = Mathf.Lerp(outFrom, 1f, Mathf.SmoothStep(0f, 1f, u));
                if (u >= 1f) { ForceRestore(); return; }
            }
            // 看門狗：飛鏢的協程被中斷 (例如例外) 時不會呼叫 EndAfterHit，超時就自動還原
            if (now - startTime > maxRealTime + 1.5f) { ForceRestore(); return; }
            Time.timeScale = BaseTimeScale * k;
            if (music != null) music.SetPitch(Mathf.Lerp(1f, musicPitch, Mathf.InverseLerp(1f, slowScale, k)));
        }

        void OnDisable() { if (phase != Phase.Off) ForceRestore(); }
        void OnApplicationQuit() { ForceRestore(); }
    }
}
