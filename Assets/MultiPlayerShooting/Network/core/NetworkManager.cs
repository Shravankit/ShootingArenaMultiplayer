using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using MultiplayerShooting.Core.Architecture;
using MultiplayerShooting.Interfaces;
using MultiplayerShooting.Network.Data.Events;
using MultiplayerShooting.Network.Messaging;
using MultiplayerShooting.Network.Serialization;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace MultiplayerShooting.Network.core
{
    public class NetworkManager : MonoBehaviour, INetworkService
    {
        private const byte K_UNREL = 1;
        private const byte K_REL = 2;
        private const byte K_ACK = 3;
        private const byte K_KEEP = 4;
        private const byte K_BYE = 5;
        private const byte F_MORE = 1;

        private const int Mtu = 1200;
        private const int ReliableHeader = 6;
        private const int ReliableChunk = Mtu - ReliableHeader;
        private const int MaxPayloadBytes = 64 * 1024;
        private const int MaxReorder = 256;
        private const int MaxRetries = 8;
        private const int RtoMs = 100;
        private const int KeepaliveMs = 2000;
        private const int PingIntervalMs = 5000;
        private const float DiscoverySeconds = 3f;

        private const float ServerTimeoutSeconds = 6f;

        // Must match DISCOVERY in server/src/Transport.js exactly.
        private static readonly byte[] DiscoveryProbe = { 6, (byte)'S', (byte)'A', (byte)'M', (byte)'1' };

        [Header("UDP Server")]
        [Tooltip("Leave empty to find a server on the local network. Set an address to connect directly.")]
        [SerializeField] private string serverHost = "";
        [SerializeField] private int serverPort = 8080;
        [SerializeField] private string playerName = "Player";

        public bool IsConnected { get; private set; }
        public string PlayerId { get; private set; }

        private UdpClient udp;
        private UdpClient discovery;
        private Thread receiveThread;
        private volatile bool receiveRunning;
        private volatile bool shuttingDown;
        private bool initialized;
        private bool connecting;
        private string resumeToken;

        private readonly ConcurrentQueue<byte[]> incoming = new();
        private readonly Dictionary<string, Action<JObject>> handlers = new();
        private readonly Dictionary<uint, PendingPacket> pending = new();
        private readonly SortedDictionary<uint, ReceivedPacket> receiveBuffer = new();
        private readonly List<byte[]> fragments = new();

        private readonly object sendLock = new object();
        private uint txSequence;
        private uint rxExpected;
        private int stateSequence;
        private int fragmentBytes;
        private float nextPingTime;
        private float nextKeepaliveTime;
        private float lastReceiveTime;

        private sealed class PendingPacket
        {
            public byte[] Bytes;
            public float SentAt;
            public int Attempts;
        }

        private sealed class ReceivedPacket
        {
            public byte Flags;
            public byte[] Payload;
        }

        public void Initialize()
        {
            if (initialized) return;

            shuttingDown = false;
            initialized = true;

            if (!ServiceRegistry.Has<INetworkService>())
                ServiceRegistry.Register<INetworkService>(this);

            Connect();
        }

        public void SetPlayerName(string name)
        {
            if (!string.IsNullOrWhiteSpace(name))
                playerName = name.Trim();
        }

        public void Connect()
        {
            if (shuttingDown || IsConnected || connecting || udp != null)
                return;

            if (!string.IsNullOrWhiteSpace(serverHost))
            {
                OpenConnection(serverHost.Trim());
                return;
            }

            try
            {
                discovery = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            }
            catch (Exception e)
            {
                Debug.LogError($"[Network] LAN discovery failed: {e.Message}");
                EventBus.Publish(new NetworkDisconnectedEvent());
                return;
            }

            connecting = true;
            StartCoroutine(DiscoverThenConnect(discovery));
        }

        private IEnumerator DiscoverThenConnect(UdpClient socket)
        {
            float deadline = Time.unscaledTime + DiscoverySeconds;
            float nextProbe = 0f;

            // CleanupSocket clears the field, which cancels this search.
            while (discovery == socket && Time.unscaledTime < deadline)
            {
                if (Time.unscaledTime >= nextProbe)
                {
                    nextProbe = Time.unscaledTime + 0.5f;
                    SendProbe(socket, IPAddress.Loopback); // server on this machine
                    SendProbe(socket, IPAddress.Broadcast);
                }

                if (TryReadProbeReply(socket, out string host))
                {
                    CleanupSocket();
                    OpenConnection(host);
                    yield break;
                }

                yield return null;
            }

            if (discovery != socket) yield break;

            CleanupSocket();
            connecting = false;
            Debug.LogWarning($"[Network] No server found on the local network (UDP {serverPort}).");
            EventBus.Publish(new NetworkDisconnectedEvent());
            HandleMessage(new JObject { ["t"] = "error", ["message"] = "No server found on this network" });
        }

        private void SendProbe(UdpClient socket, IPAddress address)
        {
            try
            {
                socket.Send(DiscoveryProbe, DiscoveryProbe.Length, new IPEndPoint(address, serverPort));
            }
            catch (SocketException)
            {
                // No route or no server at this address; the other target may still answer.
            }
        }

        private static bool TryReadProbeReply(UdpClient socket, out string host)
        {
            host = null;
            try
            {
                while (socket.Available > 0)
                {
                    IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
                    if (!socket.Receive(ref from).AsSpan().SequenceEqual(DiscoveryProbe)) continue;
                    host = from.Address.ToString();
                    return true;
                }
            }
            catch (SocketException)
            {
                // Windows reports "port unreachable" here when no local server is running.
            }
            return false;
        }

        private void OpenConnection(string host)
        {
            try
            {
                connecting = true;
                udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Connect(host, serverPort);

                receiveRunning = true;
                receiveThread = new Thread(ReceiveLoop)
                {
                    IsBackground = true,
                    Name = "Multiplayer UDP Receive"
                };
                receiveThread.Start();

                txSequence = 0;
                rxExpected = 0;
                pending.Clear();
                receiveBuffer.Clear();
                fragments.Clear();
                fragmentBytes = 0;

                nextPingTime = Time.unscaledTime + 2f;
                nextKeepaliveTime = Time.unscaledTime + 2f;
                lastReceiveTime = Time.unscaledTime;

                JObject hello = new JObject
                {
                    ["t"] = "hello",
                    ["name"] = playerName,
                    ["v"] = 1
                };

                if (!string.IsNullOrEmpty(resumeToken))
                    hello["token"] = resumeToken;

                // The server only creates a UDP channel after receiving K_REL.
                SendReliable(Encoding.UTF8.GetBytes(
                    hello.ToString(Newtonsoft.Json.Formatting.None)));

                Debug.Log($"[Network] UDP connecting to {host}:{serverPort}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[Network] UDP connect failed: {e.Message}");
                CleanupSocket();
                connecting = false;
                EventBus.Publish(new NetworkDisconnectedEvent());
            }
        }

        private void ReceiveLoop()
        {
            IPEndPoint endpoint = new IPEndPoint(IPAddress.Any, 0);

            while (receiveRunning)
            {
                try
                {
                    byte[] packet = udp.Receive(ref endpoint);
                    if (packet != null && packet.Length > 0)
                        incoming.Enqueue(packet);
                }
                catch (SocketException)
                {
                    if (receiveRunning) incoming.Enqueue(Array.Empty<byte>());
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception e)
                {
                    break;
                }
            }
        }

        private void Update()
        {
            while (incoming.TryDequeue(out byte[] packet))
            {
                if (packet.Length == 0)
                {
                    HandleTransportLost();
                    continue;
                }

                ProcessPacket(packet);
            }

            if (udp == null || shuttingDown) return;

            if (Time.unscaledTime - lastReceiveTime > ServerTimeoutSeconds)
            {
                HandleTransportLost();
                return;
            }

            MaintainReliablePackets();

            if (Time.unscaledTime >= nextPingTime)
            {
                nextPingTime = Time.unscaledTime + PingIntervalMs / 1000f;
                Send(new JObject
                {
                    ["t"] = "ping",
                    ["ct"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                });
            }

            if (Time.unscaledTime >= nextKeepaliveTime)
            {
                nextKeepaliveTime = Time.unscaledTime + KeepaliveMs / 1000f;
                SendRaw(new[] { K_KEEP });
            }
        }

        private void ProcessPacket(byte[] packet)
        {
            lastReceiveTime = Time.unscaledTime;

            switch (packet[0])
            {
                case K_KEEP:
                    return;

                case K_BYE:
                    HandleTransportLost();
                    return;

                case K_ACK:
                    if (packet.Length >= 5)
                    {
                        uint ackSequence = ReadUInt32(packet, 1);
                        lock (sendLock) pending.Remove(ackSequence);
                    }
                    return;

                case K_UNREL:
                    if (packet.Length > 1)
                        Deliver(packet, 1, packet.Length - 1);
                    return;

                case K_REL:
                    ProcessReliablePacket(packet);
                    return;
            }
        }

        private void ProcessReliablePacket(byte[] packet)
        {
            if (packet.Length < ReliableHeader) return;

            uint sequence = ReadUInt32(packet, 1);
            byte flags = packet[5];

            if (sequence >= rxExpected &&
                sequence - rxExpected > MaxReorder)
                return;

            // ACK duplicates too, so a lost ACK does not cause endless retransmission.
            byte[] ack = new byte[5];
            ack[0] = K_ACK;
            WriteUInt32(ack, 1, sequence);
            SendRaw(ack);

            if (sequence < rxExpected) return;
            if (receiveBuffer.ContainsKey(sequence)) return;

            byte[] payload = new byte[packet.Length - ReliableHeader];
            Buffer.BlockCopy(packet, ReliableHeader, payload, 0, payload.Length);

            receiveBuffer.Add(sequence, new ReceivedPacket
            {
                Flags = flags,
                Payload = payload
            });

            while (receiveBuffer.TryGetValue(rxExpected, out ReceivedPacket part))
            {
                receiveBuffer.Remove(rxExpected);
                rxExpected++;

                fragmentBytes += part.Payload.Length;
                if (fragmentBytes > MaxPayloadBytes)
                {
                    Debug.LogWarning("[Network] Reliable payload exceeded limit.");
                    Disconnect();
                    return;
                }

                fragments.Add(part.Payload);

                if ((part.Flags & F_MORE) == 0)
                {
                    int total = fragmentBytes;
                    byte[] complete = new byte[total];
                    int offset = 0;

                    foreach (byte[] fragment in fragments)
                    {
                        Buffer.BlockCopy(fragment, 0, complete, offset, fragment.Length);
                        offset += fragment.Length;
                    }

                    fragments.Clear();
                    fragmentBytes = 0;
                    Deliver(complete, 0, complete.Length);
                }
            }
        }

        private void Deliver(byte[] bytes, int offset, int count)
        {
            try
            {
                string json = Encoding.UTF8.GetString(bytes, offset, count);
                JObject message = JObject.Parse(json);
                string type = (string)message["t"];
                if (string.IsNullOrEmpty(type)) return;

                HandleMessage(message);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Network] Invalid UDP message: {e.Message}");
            }
        }

        private void HandleMessage(JObject message)
        {
            string type = (string)message["t"];

            if (type == "room_joined" && !(message.Value<bool?>("resumed") ?? false))
                stateSequence = 0;

            if (type == "welcome")
            {
                PlayerId = (string)message["id"];
                resumeToken = (string)message["token"];
                IsConnected = !string.IsNullOrEmpty(PlayerId);
                connecting = false;

                Debug.Log($"[Network] UDP connected. PlayerId={PlayerId}");
                EventBus.Publish(new NetworkConnectedEvent(PlayerId));
            }

            if (type != null && handlers.TryGetValue(type, out Action<JObject> handler))
                handler?.Invoke(message);
        }

        public void Send(JObject message)
        {
            if (message == null || udp == null || shuttingDown)
            {
                Debug.LogWarning("[Network] Cannot send: UDP client is not available.");
                return;
            }

            try
            {
                byte[] json = Encoding.UTF8.GetBytes(
                    message.ToString(Newtonsoft.Json.Formatting.None));

                string type = (string)message["t"];

                // Keep one monotonically increasing state sequence across lobby and gameplay.
                // The server resets its expected state sequence when a player joins a room.
                if (type == "state")
                {
                    if (message["seq"] == null)
                        message["seq"] = ++stateSequence;
                    else
                        stateSequence = Math.Max(stateSequence, message.Value<int>("seq"));
                }

                // Must match UNRELIABLE_TYPES in server/src/Transport.js exactly.
                if (type == "snapshot" || type == "state" || type == "input" ||
                    type == "ping" || type == "pong")
                {
                    SendUnreliable(json);
                }
                else
                {
                    SendReliable(json);
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"[Network] Send failed: {e.Message}");
            }
        }

        private void SendUnreliable(byte[] json)
        {
            if (json.Length + 1 > Mtu)
            {
                Debug.LogWarning("[Network] Unreliable message exceeds UDP MTU.");
                return;
            }

            byte[] packet = new byte[json.Length + 1];
            packet[0] = K_UNREL;
            Buffer.BlockCopy(json, 0, packet, 1, json.Length);
            SendRaw(packet);
        }

        private void SendReliable(byte[] json)
        {
            lock (sendLock)
            {
                if (udp == null || shuttingDown) return;

                for (int offset = 0; offset < json.Length || offset == 0;)
                {
                    int count = Math.Min(ReliableChunk, json.Length - offset);
                    bool more = offset + count < json.Length;

                    byte[] packet = new byte[ReliableHeader + count];
                    packet[0] = K_REL;
                    WriteUInt32(packet, 1, txSequence);
                    packet[5] = more ? F_MORE : (byte)0;

                    if (count > 0)
                        Buffer.BlockCopy(json, offset, packet, ReliableHeader, count);

                    pending[txSequence] = new PendingPacket
                    {
                        Bytes = packet,
                        SentAt = Time.realtimeSinceStartup,
                        Attempts = 1
                    };

                    txSequence++;
                    SendRaw(packet);
                    offset += count;

                    if (pending.Count > 256)
                    {
                        Debug.LogError("[Network] Reliable send queue overflow.");
                        Disconnect();
                        return;
                    }

                    if (!more) break;
                }
            }
        }

        private void MaintainReliablePackets()
        {
            lock (sendLock)
            {
                if (udp == null) return;

                float now = Time.realtimeSinceStartup;
                List<uint> failed = null;

                foreach (KeyValuePair<uint, PendingPacket> pair in pending)
                {
                    PendingPacket p = pair.Value;
                    float rto = Mathf.Min(
                        RtoMs * Mathf.Pow(2f, p.Attempts - 1), 1000f) / 1000f;

                    if (now - p.SentAt < rto) continue;

                    if (p.Attempts > MaxRetries)
                    {
                        failed ??= new List<uint>();
                        failed.Add(pair.Key);
                        continue;
                    }

                    p.Attempts++;
                    p.SentAt = now;
                    SendRaw(p.Bytes);
                }

                if (failed != null)
                {
                    Debug.LogWarning("[Network] Reliable UDP packet retry limit reached.");
                    Disconnect();
                }
            }
        }

        private void SendRaw(byte[] packet)
        {
            UdpClient current = udp;
            if (current == null || shuttingDown) return;

            try
            {
                current.Send(packet, packet.Length);
            }
            catch (Exception e)
            {
                if (!shuttingDown)
                    Debug.LogWarning($"[Network] UDP send failed: {e.Message}");
            }
        }

        private static uint ReadUInt32(byte[] data, int offset)
        {
            return ((uint)data[offset] << 24) |
                   ((uint)data[offset + 1] << 16) |
                   ((uint)data[offset + 2] << 8) |
                   data[offset + 3];
        }

        private static void WriteUInt32(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)(value >> 24);
            data[offset + 1] = (byte)(value >> 16);
            data[offset + 2] = (byte)(value >> 8);
            data[offset + 3] = (byte)value;
        }

        public void On(string type, Action<JObject> handler)
        {
            if (string.IsNullOrEmpty(type) || handler == null) return;

            if (handlers.TryGetValue(type, out Action<JObject> existing))
                handlers[type] = existing + handler;
            else
                handlers[type] = handler;
        }

        public void Off(string type, Action<JObject> handler)
        {
            if (!handlers.TryGetValue(type, out Action<JObject> existing)) return;

            existing -= handler;
            if (existing == null) handlers.Remove(type);
            else handlers[type] = existing;
        }

        public void SendData<T>(string eventName, T data, string to = null)
        {
            SendJson(eventName, NetworkJson.Serialize(data), to);
        }

        public void SendJson(string eventName, JObject data, string to = null)
        {
            Send(new NetworkEnvelope
            {
                Type = "event",
                Name = eventName,
                Data = data,
                To = to,
                Echo = false
            }.ToJson());
        }

        public Action Subscribe<T>(string eventName, Action<T> callback)
        {
            Action<JObject> handler = message =>
            {
                if ((string)message["name"] != eventName) return;

                try
                {
                    T data = NetworkJson.Deserialize<T>(message["data"]);
                    callback?.Invoke(data);
                }
                catch (Exception e)
                {
                    Debug.LogError($"[Network] Failed to read {eventName}: {e.Message}");
                }
            };

            On("event", handler);
            return () => Off("event", handler);
        }

        public void Disconnect()
        {
            if (shuttingDown) return;

            // BYE is a one-byte transport control packet, not JSON.
            if (udp != null)
            {
                try { SendRaw(new[] { K_BYE }); }
                catch { }
            }

            shuttingDown = true;
            IsConnected = false;
            connecting = false;
            PlayerId = null;

            CleanupSocket();
            EventBus.Publish(new NetworkDisconnectedEvent());
            shuttingDown = false;
        }

        private void HandleTransportLost()
        {
            if (udp == null) return;

            IsConnected = false;
            connecting = false;
            PlayerId = null;
            CleanupSocket();

            EventBus.Publish(new NetworkDisconnectedEvent());
        }

        private void CleanupSocket()
        {
            receiveRunning = false;

            discovery?.Close();
            discovery = null;

            UdpClient old = udp;
            udp = null;

            try { old?.Close(); }
            catch { }

            receiveThread = null;

            lock (sendLock) pending.Clear();
            receiveBuffer.Clear();
            fragments.Clear();
            fragmentBytes = 0;
        }

        public void ShutDown()
        {
            if (ServiceRegistry.Has<INetworkService>() &&
                ReferenceEquals(ServiceRegistry.Get<INetworkService>(), this))
            {
                ServiceRegistry.Unregister<INetworkService>();
            }

            Disconnect();
            handlers.Clear();
            initialized = false;
            shuttingDown = true;
        }

        private void OnDestroy()
        {
            ShutDown();
        }
    }
}