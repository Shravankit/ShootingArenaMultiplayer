using System.Collections.Generic;
using System.Linq;
using MultiplayerShooting.Network.Data;
using UnityEngine;
using UnityEngine.UIElements;

namespace MultiplayerShooting.Lobby
{
    [RequireComponent(typeof(UIDocument))]
    public class LobbyView : MonoBehaviour
    {
        [SerializeField] private LobbyController controller;
        private int MatchSize => controller.MatchSize;
        private Label sizeLabel;
        [Tooltip("Shown in the briefing; keep in sync with the match timer.")]
        [SerializeField] private int MatchDurationSeconds = 300;
        [SerializeField] private int RespawnSeconds = 3;

        private TextField nameField;
        private Button readyButton, leaveButton;
        private Label statusLabel, countLabel, timerLabel, profileName, profileAvatar, modeSub, readyCountLabel;
        private VisualElement statusDot, squad;

        private bool ready;
        private float searchStart;
        private IVisualElementScheduledItem ticker;
        private readonly HashSet<string> shownSlots = new();

        private void OnEnable()
        {
            VisualElement root = GetComponent<UIDocument>().rootVisualElement;

            nameField = root.Q<TextField>("name-field");
            readyButton = root.Q<Button>("ready-button");
            leaveButton = root.Q<Button>("leave-button");
            statusLabel = root.Q<Label>("status-label");
            countLabel = root.Q<Label>("count-label");
            timerLabel = root.Q<Label>("timer-label");
            profileName = root.Q<Label>("profile-name");
            profileAvatar = root.Q<Label>("profile-avatar");
            modeSub = root.Q<Label>("mode-sub");
            sizeLabel = root.Q<Label>("mode-select-label");
            statusDot = root.Q("status-dot");
            squad = root.Q("squad");
            readyCountLabel = root.Q<Label>("ready-count");

            string dur = $"{MatchDurationSeconds / 60}:{MatchDurationSeconds % 60:00}";
            root.Q<Label>("brief-time").text = dur;
            root.Q<Label>("brief-respawn").text = $"{RespawnSeconds}s";
            root.Q<Label>("mode-prev").RegisterCallback<ClickEvent>(_ => controller.ChangeMatchSize(-2));
            root.Q<Label>("mode-next").RegisterCallback<ClickEvent>(_ => controller.ChangeMatchSize(2));

            readyButton.clicked += OnReadyClicked;
            leaveButton.clicked += OnLeaveClicked;
            nameField.RegisterValueChangedCallback(_ => { UpdateProfile(); if (controller.State == LobbyState.Disconnected) RebuildSquad(); });
            root.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Escape) OnLeaveClicked();
                else if ((e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) && !(root.focusController?.focusedElement is VisualElement f && nameField.Contains(f))) OnReadyClicked();
            }, TrickleDown.TrickleDown);

            // Matchmaking timer + pulsing status light.
            ticker = root.schedule.Execute(Tick).Every(500);

            controller.Changed += Refresh;
            controller.ErrorRaised += ShowError;

            sizeLabel.text = $"{MatchSize / 2} V {MatchSize / 2}";
            modeSub.text = $"ARENA · {MatchSize} PLAYERS";
            Refresh();
        }

        private void OnDisable()
        {
            ticker?.Pause();
            if (readyButton != null) readyButton.clicked -= OnReadyClicked;
            if (leaveButton != null) leaveButton.clicked -= OnLeaveClicked;
            if (controller == null) return;
            controller.Changed -= Refresh;
            controller.ErrorRaised -= ShowError;
        }

        private void Tick()
        {
            bool searching = controller.State == LobbyState.Searching ||
                             (controller.State == LobbyState.InRoom && controller.Players.Count < MatchSize);

            statusDot.EnableInClassList("status-dot--pulse", searching && !statusDot.ClassListContains("status-dot--pulse"));

            if (controller.State == LobbyState.Disconnected) { timerLabel.text = ""; return; }
            int s = Mathf.FloorToInt(Time.realtimeSinceStartup - searchStart);
            timerLabel.text = $"{s / 60}:{s % 60:00}";
        }

        private void OnReadyClicked()
        {
            if (controller.State == LobbyState.Disconnected && !ready)
                searchStart = Time.realtimeSinceStartup;
            ready = !ready;
            controller.SetReady(ready, nameField.value);
            Refresh();
        }

        private void OnLeaveClicked()
        {
            if (controller.State == LobbyState.Disconnected) return;
            ready = false;
            if (controller.State == LobbyState.InRoom) controller.LeaveRoom();
            else controller.SetReady(false, nameField.value);
            Refresh();
        }

        private void ShowError(string message)
        {
            statusLabel.text = message.ToUpperInvariant();
            SetDot("status-dot--error");
        }

        private void SetDot(string modifier)
        {
            statusDot.RemoveFromClassList("status-dot--searching");
            statusDot.RemoveFromClassList("status-dot--room");
            statusDot.RemoveFromClassList("status-dot--error");
            if (modifier != null) statusDot.AddToClassList(modifier);
        }

        private void UpdateProfile()
        {
            string n = string.IsNullOrWhiteSpace(nameField.value) ? "Player" : nameField.value.Trim();
            profileName.text = n;
            profileAvatar.text = n.Substring(0, 1).ToUpperInvariant();
        }

        private void Refresh()
        {
            sizeLabel.text = $"{MatchSize / 2} V {MatchSize / 2}";
            modeSub.text = $"ARENA · {MatchSize} PLAYERS";

            LobbyState state = controller.State;
            if (state == LobbyState.Disconnected) ready = false;

            UpdateProfile();
            nameField.SetEnabled(state == LobbyState.Disconnected);
            leaveButton.style.visibility = state == LobbyState.Disconnected ? Visibility.Hidden : Visibility.Visible;

            readyButton.text = !ready ? (state == LobbyState.InRoom ? "READY UP" : "PLAY")
                : state == LobbyState.InRoom ? "UNREADY" : "CANCEL";
            readyButton.EnableInClassList("play-btn--cancel", ready);

            int total = controller.Players.Count;
            int readyCount = controller.Players.Count(p => p.connected && p.ready);
            int shownReady = state == LobbyState.InRoom ? readyCount : (ready ? 1 : 0);
            readyCountLabel.text = $"{shownReady}/{MatchSize}";

            switch (state)
            {
                case LobbyState.Disconnected:
                    SetDot(null);
                    statusLabel.text = "READY TO DEPLOY";
                    countLabel.text = "";
                    break;

                case LobbyState.Searching:
                    SetDot("status-dot--searching");
                    statusLabel.text = "SEARCHING FOR MATCH";
                    countLabel.text = "CONNECTING TO SERVER";
                    break;

                case LobbyState.InRoom:
                    bool full = total >= MatchSize;
                    SetDot(full ? "status-dot--room" : "status-dot--searching");
                    statusLabel.text = !full ? "FINDING PLAYERS"
                        : readyCount < total ? "WAITING FOR SQUAD" : "MATCH STARTING";
                    countLabel.text = $"{total}/{MatchSize} PLAYERS  ·  {readyCount} READY";
                    break;
            }

            RebuildSquad();
        }

        // ---------------- Squad cards ----------------

        private void RebuildSquad()
        {
            squad.Clear();

            if (controller.State != LobbyState.InRoom)
            {
                // Show only yourself until a room is joined.
                squad.Add(MakeSlot("local", nameField.value, true, true, ready && controller.State == LobbyState.Searching, false));
                for (int i = 1; i < MatchSize; i++) squad.Add(MakeEmptySlot());
                return;
            }

            // Own team first, enemies after.
            int myTeam = controller.Players.FirstOrDefault(p => p.id == controller.SelfId)?.team ?? 0;

            foreach (LobbyPlayer p in controller.Players.OrderBy(p => p.team != myTeam))
            {
                VisualElement slot = MakeSlot(p.id, p.name, p.id == controller.SelfId, p.connected, p.ready, true);
                slot.EnableInClassList("slot--enemy", p.team != myTeam);
                squad.Add(slot);
            }

            for (int i = controller.Players.Count; i < MatchSize; i++) squad.Add(MakeEmptySlot());
        }

        private VisualElement MakeSlot(string key, string name, bool self, bool connected, bool isReady, bool showState)
        {
            name = string.IsNullOrWhiteSpace(name) ? "Player" : name.Trim();

            var slot = Cls(new VisualElement(), "slot");
            slot.EnableInClassList("slot--self", self);
            slot.EnableInClassList("slot--offline", !connected);

            // Floating name tag (sits above the operator model).
            var tag = Cls(new VisualElement(), "tag");
            tag.Add(Cls(new VisualElement(), "tag-emblem"));
            var info = new VisualElement();
            info.Add(Cls(new Label(self ? $"{name} (You)" : name), "tag-name"));
            string stateText = !connected ? "Disconnected" : isReady ? "Ready" : showState ? "Not Ready" : "Idle";
            var st = Cls(new Label(stateText), "tag-state");
            st.EnableInClassList("tag-state--ready", connected && isReady);
            st.EnableInClassList("tag-state--offline", !connected);
            info.Add(st);
            tag.Add(info);
            slot.Add(tag);

            // Placeholder figure; swap for a character render later.
            var fig = Cls(new VisualElement(), "figure");
            fig.Add(Cls(new VisualElement(), "figure-head"));
            fig.Add(Cls(new VisualElement(), "figure-body"));
            fig.Add(Cls(new VisualElement(), "figure-base"));
            slot.Add(fig);

            AnimateIn(slot, key);
            return slot;
        }

        private VisualElement MakeEmptySlot()
        {
            var slot = Cls(new VisualElement(), "slot");
            slot.AddToClassList("slot--empty");
            slot.Add(Cls(new Label("+"), "plus"));
            slot.Add(Cls(new Label(controller.State == LobbyState.InRoom ? "SEARCHING…" : "OPEN SLOT"), "plus-text"));
            return slot;
        }

        /// <summary>Slide a card in the first time a player appears.</summary>
        private void AnimateIn(VisualElement slot, string key)
        {
            if (!shownSlots.Add(key)) return;
            slot.AddToClassList("slot--enter");
            slot.schedule.Execute(() => slot.RemoveFromClassList("slot--enter")).StartingIn(30);
        }

        private static T Cls<T>(T e, string cls) where T : VisualElement
        {
            e.AddToClassList(cls);
            return e;
        }
    }
}
