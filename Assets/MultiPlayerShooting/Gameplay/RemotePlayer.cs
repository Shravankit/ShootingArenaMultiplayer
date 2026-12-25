using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace MultiplayerShooting.Gameplay
{
    [RequireComponent(typeof(CharacterController))]
    public class RemotePlayer : MonoBehaviour
    {
        [Tooltip("Render this far in the past (~2 snapshot intervals).")]
        [SerializeField] private float interpolationDelay = 0.12f;
        [SerializeField] private float maxExtrapolation = 0.15f;
        [SerializeField] private float teleportDistance = 4f;

        private struct Sample { public float time; public Vector3 pos; public float yaw; }

        private readonly List<Sample> buffer = new();
        private CharacterController cc;
        private int lastCheckpointSequence = -1;
        private int lastInputSequence = -1;
        private bool alive = true;
        private bool hasCheckpoint;
        private bool aim;
        private float pitch;
        private float horizontalSpeed;
        private Vector3 lastPos;

        public bool IsMoving => horizontalSpeed > 0.15f;
        public bool IsAiming => aim;
        public float Pitch => pitch;
        public bool IsVisible => alive && hasCheckpoint;
        public float Height => cc != null ? cc.height : 2f;

        private void Awake()
        {
            cc = GetComponent<CharacterController>();
            UpdateVisibility();
        }

        public void Apply(JToken state, JToken input, int checkpointSequence)
        {
            if (input != null)
            {
                int s = input.Value<int?>("seq") ?? -1;
                if (s > lastInputSequence)
                {
                    lastInputSequence = s;
                    aim = input.Value<bool?>("aim") ?? false;
                    pitch = input.Value<float?>("pitch") ?? pitch;
                }
            }

            if (state == null || state["x"] == null) return;
            if (checkpointSequence <= lastCheckpointSequence) return;
            lastCheckpointSequence = checkpointSequence;

            var sample = new Sample
            {
                time = Time.time,
                pos = new Vector3((float)state["x"], (float)state["y"], (float)state["z"]),
                yaw = state.Value<float?>("yaw") ?? transform.eulerAngles.y
            };

            // Respawn / teleport: drop history so we never interpolate across it.
            if (buffer.Count > 0 &&
                (sample.pos - buffer[buffer.Count - 1].pos).magnitude > teleportDistance)
                buffer.Clear();

            buffer.Add(sample);
            if (buffer.Count > 32) buffer.RemoveAt(0);

            if (!hasCheckpoint)
            {
                hasCheckpoint = true;
                SetPosition(sample.pos);
                lastPos = sample.pos;
                UpdateVisibility();
            }
        }

        private void Update()
        {
            if (!hasCheckpoint || !alive || buffer.Count == 0) return;

            float renderTime = Time.time - interpolationDelay;
            while (buffer.Count >= 3 && buffer[1].time <= renderTime)
                buffer.RemoveAt(0);

            Vector3 pos;
            float yaw;

            if (buffer.Count == 1)
            {
                pos = buffer[0].pos;
                yaw = buffer[0].yaw;
            }
            else
            {
                Sample a = buffer[0], b = buffer[1];
                float span = Mathf.Max(b.time - a.time, 1e-3f);
                float t = Mathf.Clamp((renderTime - a.time) / span, 0f, 1f + maxExtrapolation / span);
                pos = Vector3.LerpUnclamped(a.pos, b.pos, t);
                yaw = Mathf.LerpAngle(a.yaw, b.yaw, Mathf.Clamp01(t));
            }

            if ((pos - transform.position).sqrMagnitude > 1e-8f) SetPosition(pos);
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);

            Vector3 d = pos - lastPos;
            d.y = 0f;
            float speed = d.magnitude / Mathf.Max(Time.deltaTime, 1e-4f);
            horizontalSpeed = Mathf.Lerp(horizontalSpeed, speed, 0.3f);
            lastPos = pos;
        }

        private void SetPosition(Vector3 position)
        {
            cc.enabled = false;
            transform.position = position;
            cc.enabled = true;
        }

        public void SetAlive(bool value)
        {
            alive = value;

            foreach (Collider c in GetComponentsInChildren<Collider>())
                if (c != cc) c.enabled = alive;

            if (alive && buffer.Count > 1)
                buffer.RemoveRange(0, buffer.Count - 1); // snap to latest after respawn

            if (!alive) { aim = false; horizontalSpeed = 0f; }
            UpdateVisibility();
        }

        private void UpdateVisibility()
        {
            bool visible = alive && hasCheckpoint;
            foreach (Renderer r in GetComponentsInChildren<Renderer>())
                r.enabled = visible;
        }
    }
}