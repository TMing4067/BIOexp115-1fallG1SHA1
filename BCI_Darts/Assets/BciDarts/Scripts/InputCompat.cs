// 輸入相容層：同時支援 Unity 舊版 Input Manager 與新版 Input System，
// 不論專案的 Active Input Handling 設成哪一種都能編譯與執行。
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace BciDarts
{
    public static class InputCompat
    {
        public static Vector2 MousePosition
        {
            get
            {
#if ENABLE_INPUT_SYSTEM
                return Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
                return Input.mousePosition;
#endif
            }
        }

        public static bool MouseLeftDown
        {
            get
            {
#if ENABLE_INPUT_SYSTEM
                return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;
#else
                return Input.GetMouseButtonDown(0);
#endif
            }
        }

        /// <summary>滾輪方向：+1 向上、-1 向下、0 無。</summary>
        public static float ScrollSign
        {
            get
            {
#if ENABLE_INPUT_SYSTEM
                float y = Mouse.current != null ? Mouse.current.scroll.ReadValue().y : 0f;
#else
                float y = Input.mouseScrollDelta.y;
#endif
                if (y > 0.01f) return 1f;
                if (y < -0.01f) return -1f;
                return 0f;
            }
        }

        public static bool KeyDown(KeyCode k)
        {
#if ENABLE_INPUT_SYSTEM
            Key key = Map(k);
            return key != Key.None && Keyboard.current != null && Keyboard.current[key].wasPressedThisFrame;
#else
            return Input.GetKeyDown(k);
#endif
        }

        public static bool KeyHeld(KeyCode k)
        {
#if ENABLE_INPUT_SYSTEM
            Key key = Map(k);
            return key != Key.None && Keyboard.current != null && Keyboard.current[key].isPressed;
#else
            return Input.GetKey(k);
#endif
        }

#if ENABLE_INPUT_SYSTEM
        static Key Map(KeyCode k)
        {
            if (k >= KeyCode.A && k <= KeyCode.Z)
                return (Key)((int)Key.A + (int)(k - KeyCode.A));
            switch (k)
            {
                case KeyCode.Space: return Key.Space;
                case KeyCode.Tab: return Key.Tab;
                case KeyCode.Return: return Key.Enter;
                case KeyCode.KeypadEnter: return Key.NumpadEnter;
                case KeyCode.Escape: return Key.Escape;
                case KeyCode.UpArrow: return Key.UpArrow;
                case KeyCode.DownArrow: return Key.DownArrow;
                case KeyCode.LeftArrow: return Key.LeftArrow;
                case KeyCode.RightArrow: return Key.RightArrow;
                case KeyCode.Alpha0: return Key.Digit0;
                case KeyCode.Alpha1: return Key.Digit1;
                case KeyCode.Alpha2: return Key.Digit2;
                case KeyCode.Alpha3: return Key.Digit3;
                case KeyCode.Alpha4: return Key.Digit4;
                case KeyCode.Alpha5: return Key.Digit5;
                case KeyCode.Alpha6: return Key.Digit6;
                case KeyCode.Alpha7: return Key.Digit7;
                case KeyCode.Alpha8: return Key.Digit8;
                case KeyCode.Alpha9: return Key.Digit9;
                default: return Key.None;
            }
        }
#endif
    }
}
