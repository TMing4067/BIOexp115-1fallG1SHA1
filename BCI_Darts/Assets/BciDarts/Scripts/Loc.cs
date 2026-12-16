// 中英文切換：L.T("中文", "English") 依目前語言回傳其中一個。
//   語言只在黑板選單切換 (「中文 / English」項目或 L 鍵)，記在 PlayerPrefs，下次開遊戲沿用。
//   比賽、報告、提示的文字都是當下才產生，切換後自然是新語言；
//   一開始就建立、之後不再改的字 (HUD 標題、黑板標籤、按鈕) 用 L.Bind() 登記，切換時一起更新。
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BciDarts
{
    public enum Language { Zh, En }

    public static class L
    {
        const string PrefKey = "BciDarts.Language";

        class Binding { public Text text; public string zh, en; public Font zhFont, enFont; }

        static readonly List<Binding> bindings = new List<Binding>();
        static bool loaded;
        static Language current = Language.Zh;

        /// <summary>語言改變時 (Bind 的文字已經更新過)。</summary>
        public static event Action Changed;

        public static Language Current
        {
            get
            {
                if (!loaded)
                {
                    loaded = true;
                    try { current = PlayerPrefs.GetInt(PrefKey, 0) == 1 ? Language.En : Language.Zh; }
                    catch (Exception) { current = Language.Zh; }
                }
                return current;
            }
        }

        public static bool En { get { return Current == Language.En; } }

        public static string T(string zh, string en) { return En ? en : zh; }

        public static void Set(Language lang)
        {
            if (Current == lang) return;
            current = lang;
            try { PlayerPrefs.SetInt(PrefKey, lang == Language.En ? 1 : 0); PlayerPrefs.Save(); }
            catch (Exception) { }
            Refresh();
            if (Changed != null) Changed();
        }

        public static void Toggle() { Set(En ? Language.Zh : Language.En); }

        /// <summary>登記一個固定文字：立刻套用目前語言，之後切換語言時自動更新。enFont = 英文時改用的字型 (null = 不換)。</summary>
        public static Text Bind(Text t, string zh, string en, Font enFont = null)
        {
            if (t == null) return t;
            Binding b = new Binding { text = t, zh = zh, en = en, zhFont = t.font, enFont = enFont };
            bindings.Add(b);
            Apply(b);
            return t;
        }

        static void Refresh()
        {
            for (int i = bindings.Count - 1; i >= 0; i--)
            {
                if (bindings[i].text == null) { bindings.RemoveAt(i); continue; }
                Apply(bindings[i]);
            }
        }

        static void Apply(Binding b)
        {
            b.text.text = En ? b.en : b.zh;
            if (b.enFont != null) b.text.font = En ? b.enFont : b.zhFont;
        }
    }
}
