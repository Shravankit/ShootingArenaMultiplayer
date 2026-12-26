using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace MultiplayerShooting.Gameplay.UI
{
    /// <summary>
    /// On-screen controls for mobile: move stick on the left, drag anywhere else to look, buttons on the right.
    /// Each finger is captured by the element it started on, so move, look and fire work together.
    /// </summary>
    public class TouchControls : VisualElement
    {
        private const float StickRadius = 60f; // how far the knob travels; .touch-stick in GameHUD.uss is 160px wide

        public TouchControls()
        {
            GameInput.ResetTouch();
            AddToClassList("touch-layer");

            // The full-screen layer itself is the look area; everything added below sits on top of it.
            Track(this, look: true);

            var stick = new VisualElement();
            stick.AddToClassList("touch-stick");
            var knob = new VisualElement { pickingMode = PickingMode.Ignore };
            knob.AddToClassList("touch-knob");
            stick.Add(knob);
            Add(stick);

            void MoveStick(Vector2 local)
            {
                Vector2 offset = Vector2.ClampMagnitude(local - stick.contentRect.center, StickRadius);
                knob.style.left = stick.contentRect.center.x + offset.x;
                knob.style.top = stick.contentRect.center.y + offset.y;
                GameInput.TouchMove = new Vector2(offset.x, -offset.y) / StickRadius; // UI y points down
            }
            Track(stick, look: false, down: MoveStick, move: MoveStick, up: () =>
            {
                knob.style.left = StyleKeyword.Null; // back to the centre from the USS
                knob.style.top = StyleKeyword.Null;
                GameInput.TouchMove = Vector2.zero;
            });

            // Dragging the fire button also looks, so you can track a target while shooting.
            AddButton("FIRE", "touch-fire", true, () => GameInput.TouchFire = true, () => GameInput.TouchFire = false);
            AddButton("JUMP", "touch-jump", false, () => GameInput.TouchJump = true);
            AddButton("RELOAD", "touch-reload", false, () => GameInput.TouchReload = true);
            AddButton("SCORE", "touch-scores", false, () => GameInput.TouchScores = true, () => GameInput.TouchScores = false);
        }

        private void AddButton(string text, string cls, bool look, Action down, Action up = null)
        {
            var b = new Label(text);
            b.AddToClassList("touch-button");
            b.AddToClassList(cls);
            Track(b, look,
                down: _ => { b.AddToClassList("touch-button--on"); down(); },
                up: () => { b.RemoveFromClassList("touch-button--on"); up?.Invoke(); });
            Add(b);
        }

        /// <summary>Follow one finger from touch down to release, even when it slides off the element.</summary>
        private static void Track(VisualElement e, bool look, Action<Vector2> down = null, Action<Vector2> move = null, Action up = null)
        {
            int finger = -1;
            Vector2 last = default;

            e.RegisterCallback<PointerDownEvent>(evt =>
            {
                evt.StopPropagation(); // a button press must not also start a look drag
                if (finger != -1) return;
                finger = evt.pointerId;
                last = evt.position;
                e.CapturePointer(finger);
                down?.Invoke(evt.localPosition);
            });
            e.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (evt.pointerId != finger) return;
                Vector2 pos = evt.position;
                if (look) GameInput.TouchLook += new Vector2(pos.x - last.x, last.y - pos.y);
                last = pos;
                move?.Invoke(evt.localPosition);
            });
            e.RegisterCallback<PointerUpEvent>(evt => Release(evt.pointerId));
            e.RegisterCallback<PointerCancelEvent>(evt => Release(evt.pointerId));
            e.RegisterCallback<PointerCaptureOutEvent>(evt => Release(evt.pointerId));

            void Release(int id)
            {
                if (id != finger) return;
                finger = -1; // first, because ReleasePointer raises PointerCaptureOut
                e.ReleasePointer(id);
                up?.Invoke();
            }
        }
    }
}
