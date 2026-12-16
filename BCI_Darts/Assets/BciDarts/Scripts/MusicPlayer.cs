// 背景音樂：主選單 / 遊玩 / 結算 三個階段各一首，切換時自動淡入淡出。
//
// 加入音樂的方法 (二選一)：
//  A. 把音檔 (mp3 / ogg / wav) 放到  Assets/BciDarts/Resources/Music/  並命名為
//       menu   → 主選單
//       play   → 遊玩中
//       result → 結算 (可省略，省略時沿用遊玩音樂)
//     例如 Assets/BciDarts/Resources/Music/menu.mp3。資料夾不存在就自己建立，名稱大小寫要一致。
//  B. 在場景裡掛有 DartsGame 的物件上加 MusicPlayer 元件，把音檔拖到 Inspector 的三個欄位。
//
// 沒有放任何音檔時不會出錯，只是沒有音樂。
using UnityEngine;

namespace BciDarts
{
    public class MusicPlayer : MonoBehaviour
    {
        public AudioClip menuMusic;
        public AudioClip playMusic;
        public AudioClip resultMusic;
        [Range(0f, 1f)] public float volume = 0.45f;
        [Tooltip("切換音樂時的淡入淡出時間 (秒)")]
        public float fadeTime = 1.0f;

        AudioSource a, b, current;
        AudioLowPassFilter lpA, lpB;   // 心流：背景音樂低通 (Atmosphere.cs)
        float pitch = 1f;              // 慢動作：音樂音調 (SlowMotion.cs)

        void Awake()
        {
            a = NewSource(out lpA);
            b = NewSource(out lpB);
            current = a;
            if (menuMusic == null) menuMusic = Resources.Load<AudioClip>("Music/menu");
            if (playMusic == null) playMusic = Resources.Load<AudioClip>("Music/play");
            if (resultMusic == null) resultMusic = Resources.Load<AudioClip>("Music/result");
        }

        // 音樂放在子物件上，低通濾波只影響音樂，不影響音效與心跳聲
        AudioSource NewSource(out AudioLowPassFilter lp)
        {
            GameObject go = new GameObject("Music");
            go.transform.SetParent(transform, false);
            AudioSource s = go.AddComponent<AudioSource>();
            lp = go.AddComponent<AudioLowPassFilter>();
            lp.cutoffFrequency = 22000f;
            s.playOnAwake = false;
            s.loop = true;
            s.spatialBlend = 0f;
            s.volume = 0f;
            return s;
        }

        /// <summary>背景音樂的低通截止頻率 (Hz)；22000 = 不濾波。</summary>
        public void SetLowpass(float hz)
        {
            float f = Mathf.Clamp(hz, 10f, 22000f);
            if (lpA != null) { lpA.cutoffFrequency = f; lpA.enabled = f < 21900f; }
            if (lpB != null) { lpB.cutoffFrequency = f; lpB.enabled = f < 21900f; }
        }

        /// <summary>背景音樂的音調 (慢動作時降低)；1 = 正常。</summary>
        public void SetPitch(float p)
        {
            pitch = Mathf.Clamp(p, 0.1f, 3f);
            if (a != null) a.pitch = pitch;
            if (b != null) b.pitch = pitch;
        }

        public float Pitch { get { return pitch; } }

        public void PlayMenu() { Play(menuMusic); }
        public void PlayGame() { Play(playMusic); }
        public void PlayResult() { if (resultMusic != null) Play(resultMusic); }

        /// <summary>淡入指定音樂並淡出目前的音樂；傳入 null 表示淡出到靜音。</summary>
        public void Play(AudioClip clip)
        {
            if (current.clip == clip && (clip == null || current.isPlaying)) return;
            AudioSource next = current == a ? b : a;
            next.clip = clip;
            next.volume = 0f;
            if (clip != null) next.Play();
            current = next;
        }

        void Update()
        {
            float step = Time.unscaledDeltaTime / Mathf.Max(0.05f, fadeTime) * Mathf.Max(0.01f, volume);
            AudioSource other = current == a ? b : a;
            current.volume = Mathf.MoveTowards(current.volume, current.clip != null ? volume : 0f, step);
            other.volume = Mathf.MoveTowards(other.volume, 0f, step);
            if (other.volume <= 0.0001f && other.isPlaying) other.Stop();
        }
    }
}
