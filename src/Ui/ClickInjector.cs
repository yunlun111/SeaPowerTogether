using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace SeaPowerTogether.Ui
{
    /// <summary>
    /// In-process click injection / 进程内点击注入.
    ///
    /// External SendInput stopped reaching the game after the 0.8.7 update: the same
    /// coordinates that worked on 0.8.6 do nothing now, while a real mouse works. So
    /// the click has to be produced from inside the game process instead - InputSystem
    /// exposes QueueStateEvent for exactly this, and it feeds the same input state the
    /// game reads.
    ///
    /// Kept as an explicit, logged action rather than anything automatic: a stray click
    /// on a menu can start a mission or quit the game.
    /// </summary>
    public static class ClickInjector
    {
        /// <summary>Press and release the left button at a screen position.</summary>
        public static bool Click(Vector2 screenPos)
        {
            var mouse = Mouse.current;
            if (mouse == null)
            {
                Plugin.Log.LogWarning("[Click] 没有鼠标设备");
                return false;
            }

            try
            {
                // The queued state alone did not move the pointer: the game read the
                // click at whatever position the real cursor was sitting at, hit the
                // wrong menu row and left the rest alone. Warp first, then press.
                mouse.WarpCursorPosition(screenPos);

                var down = new MouseState { position = screenPos, buttons = 1 };
                InputSystem.QueueStateEvent(mouse, down);

                var up = new MouseState { position = screenPos, buttons = 0 };
                InputSystem.QueueStateEvent(mouse, up);

                Plugin.Log.LogInfo("[Click] 注入点击 " + screenPos.ToString("F0"));
                return true;
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning("[Click] 注入失败: " + e.Message);
                return false;
            }
        }

        /// <summary>Diagnostics: is the new input system actually live?</summary>
        public static string Describe()
        {
            var mouse = Mouse.current;
            if (mouse == null) return "无鼠标设备";
            return "pos=" + mouse.position.ReadValue().ToString("F0")
                + " 左键=" + (mouse.leftButton.isPressed ? "按下" : "抬起");
        }
    }
}
