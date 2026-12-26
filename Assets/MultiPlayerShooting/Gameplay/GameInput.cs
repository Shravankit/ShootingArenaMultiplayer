using UnityEngine;

namespace MultiplayerShooting.Gameplay
{
    /// <summary>One place to read player input: keyboard + mouse on PC, TouchControls on mobile.</summary>
    public static class GameInput
    {
        private const float TouchLookScale = 0.125f; // HUD pixels -> mouse axis units
        private const float TouchSprintAt = 0.95f;   // stick pushed to the edge = sprint

        // UnityEngine.Device makes this true in the editor's Device Simulator too.
        public static bool IsTouch => UnityEngine.Device.Application.isMobilePlatform;

        // Written by TouchControls.
        public static Vector2 TouchMove, TouchLook;
        public static bool TouchFire, TouchJump, TouchReload, TouchScores;

        // Unity turns touches into mouse clicks, so mobile must never read the mouse here.
        public static Vector2 Move => IsTouch
            ? TouchMove
            : new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));

        public static Vector2 Look => IsTouch
            ? TouchLook * TouchLookScale
            : new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y"));

        public static bool Sprint => IsTouch ? TouchMove.magnitude > TouchSprintAt : Input.GetKey(KeyCode.LeftShift);
        public static bool Aim => !IsTouch && Input.GetMouseButton(1);
        public static bool Fire => IsTouch ? TouchFire : Input.GetButton("Fire1");
        public static bool JumpDown => IsTouch ? TouchJump : Input.GetKeyDown(KeyCode.Space);
        public static bool ReloadDown => IsTouch ? TouchReload : Input.GetKeyDown(KeyCode.R);
        public static bool Scores => IsTouch ? TouchScores : Input.GetKey(KeyCode.Tab);

        /// <summary>Call in LateUpdate: look and taps last one frame, like GetKeyDown.</summary>
        public static void EndFrame()
        {
            TouchLook = Vector2.zero;
            TouchJump = TouchReload = false;
        }

        public static void ResetTouch()
        {
            EndFrame();
            TouchMove = Vector2.zero;
            TouchFire = TouchScores = false;
        }
    }
}
