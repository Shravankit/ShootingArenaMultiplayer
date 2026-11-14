using MultiplayerShooting.Interfaces;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace MultiplayerShooting.Gameplay
{
    [RequireComponent(typeof(CharacterController))]
    public class LocalPlayer : MonoBehaviour
    {
        [SerializeField] private Transform cameraPivot;

        [Header("Movement")]
        [SerializeField] private float moveSpeed = 5f;
        [SerializeField] private float sprintMultiplier = 1.5f;
        [SerializeField] private float jumpForce = 5f;
        [SerializeField] private float lookSensitivity = 2f;

        [Header("Networking")]
        [SerializeField] private float inputSendRate = 30f;
        [SerializeField] private float checkpointSendRate = 20f;

        private CharacterController cc;
        private INetworkService networkService;

        private float pitch;
        private float yVelocity;

        private float nextInputSend;
        private float nextCheckpointSend;

        private int inputSequence;
        private int jumpSequence;

        private Vector2 moveInput;
        private bool sprinting;
        private bool aiming;

        public bool InputLocked { get; set; }

        public void Init(INetworkService service)
        {
            networkService = service;
        }

        private void Awake()
        {
            cc = GetComponent<CharacterController>();
            Cursor.lockState = CursorLockMode.Locked;
        }

        private void Update()
        {
            if (InputLocked)
            {
                moveInput = Vector2.zero;
                sprinting = false;
                aiming = false;
            }
            else
            {
                ReadInput();
                SimulateMovement(Time.deltaTime);
            }

            if (networkService == null || !networkService.IsConnected)
                return;

            SendInput();
            SendCheckpoint();
        }

        private void ReadInput()
        {
            moveInput = new Vector2(
                Input.GetAxisRaw("Horizontal"),
                Input.GetAxisRaw("Vertical"));

            moveInput = Vector2.ClampMagnitude(moveInput, 1f);

            float mouseX = Input.GetAxis("Mouse X");
            float mouseY = Input.GetAxis("Mouse Y");

            transform.Rotate(0f, mouseX * lookSensitivity, 0f);

            pitch = Mathf.Clamp(pitch - mouseY * lookSensitivity, -85f, 85f);

            if (cameraPivot != null)
                cameraPivot.localRotation = Quaternion.Euler(pitch, 0f, 0f);

            sprinting = Input.GetKey(KeyCode.LeftShift);
            aiming = Input.GetMouseButton(1);

            if (Input.GetKeyDown(KeyCode.Space))
                jumpSequence++;
        }

        private void SimulateMovement(float dt)
        {
            Vector3 direction =
                transform.right * moveInput.x +
                transform.forward * moveInput.y;

            direction = Vector3.ClampMagnitude(direction, 1f);

            float speed = moveSpeed * (sprinting ? sprintMultiplier : 1f);

            if (cc.isGrounded)
            {
                yVelocity = -1f;

                if (Input.GetKeyDown(KeyCode.Space))
                    yVelocity = jumpForce;
            }
            else
            {
                yVelocity += Physics.gravity.y * dt;
            }

            Vector3 velocity = direction * speed + Vector3.up * yVelocity;

            cc.Move(velocity * dt);
        }

        private void SendInput()
        {
            if (Time.time < nextInputSend)
                return;

            nextInputSend = Time.time + 1f / inputSendRate;

            networkService.Send(new JObject
            {
                ["t"] = "input",
                ["seq"] = ++inputSequence,
                ["moveX"] = moveInput.x,
                ["moveY"] = moveInput.y,
                ["yaw"] = transform.eulerAngles.y,
                ["pitch"] = pitch,
                ["sprint"] = sprinting,
                ["aim"] = aiming,
                ["jumpSeq"] = jumpSequence
            });
        }

        private void SendCheckpoint()
        {
            if (Time.time < nextCheckpointSend)
                return;

            nextCheckpointSend = Time.time + 1f / checkpointSendRate;

            Vector3 p = transform.position;

            // No "seq" here on purpose: NetworkManager.Send assigns the next value from
            // the single state sequence shared with the lobby "ready" message, so
            // checkpoints are never dropped for colliding with earlier sequence numbers.
            networkService.Send(new JObject
            {
                ["t"] = "state",
                ["data"] = new JObject
                {
                    ["x"] = p.x,
                    ["y"] = p.y,
                    ["z"] = p.z,
                    ["yaw"] = transform.eulerAngles.y,
                    ["pitch"] = pitch
                }
            });
        }

        public void Teleport(Vector3 pos, Quaternion rot)
        {
            cc.enabled = false;

            transform.SetPositionAndRotation(pos, rot);

            cc.enabled = true;

            yVelocity = 0f;
        }
    }
}