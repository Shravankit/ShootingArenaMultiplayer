using System.Collections.Generic;
using System.Linq;
using MultiplayerShooting.Gameplay.Combat;
using MultiplayerShooting.Network.Data;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace MultiplayerShooting.Gameplay.UI
{
    /// <summary>
    /// Shooter-style HUD built in code with UI Toolkit: compass, match bar, segmented health,
    /// weapon/ammo panel, crosshair + hit markers, elimination popups, kill feed, Tab scoreboard,
    /// death screen and floating health bars over other players.
    /// Loads Resources/HUDPanelSettings and Resources/UI/GameHUD.uss, so no scene setup is needed.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class GameHUD : MonoBehaviour
    {
        private const float RespawnSeconds = 3f;          // display only; server decides the real time
        public static float MatchDurationSeconds = 300f;  // display only until the server owns the match clock
        private const float NameplateMaxDistance = 60f;
        private const float KillFeedSeconds = 5f;
        private const int HealthSegments = 4;
        private const float CompassWidth = 460f;       // keep in sync with .compass width in GameHUD.uss
        private const float CompassPixelsPerDegree = 3f;

        private const float MinimapRange = 30f;   // metres from you to the map edge
        private const float MinimapHeight = 40f;  // camera height above you

        private class Bar
        {
            public VisualElement root, fill, trail;
            public float shown = 1f, trailValue = 1f;
        }

        private class Plate
        {
            public RemotePlayer player;
            public HealthController health;
            public VisualElement root, dot;
            public Bar bar;
        }

        private class Score { public int kills, deaths; }

        private VisualElement timerBox;
        private VisualElement root, crosshair, hitmarker, vignette, deathOverlay, killFeed, popups,
                              compassStrip, pips, scoreboard, scoreRows, respawnFill;
        private Label healthName, healthValue, ammoValue, ammoReserve, ammoHint, weaponName, deathKiller,
                      deathTimer, killsLabel, timerLabel, playersLabel;
        private Bar healthBar;

        private VisualElement connectionOverlay;

        private Label mvpLabel;
        private bool matchOver;
        private readonly List<VisualElement> healthSegments = new();
        private readonly List<VisualElement> pipList = new();

        private VisualElement minimapView;
        private Camera minimapCam;
        private RenderTexture minimapTexture;
        private Transform localPlayer;

        private HealthController localHealth;
        private WeaponController localWeapon;
        private string localId;
        private float deathTime, matchStart, lastShotTime = -1f;
        private int lastHealth = -1, lastAmmo = -1, killStreak;

        private readonly Dictionary<string, Plate> plates = new();
        private readonly Dictionary<string, Score> scores = new();

        public static GameHUD Create()
        {
            var go = new GameObject("GameHUD");
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = Resources.Load<PanelSettings>("HUDPanelSettings");
            if (doc.panelSettings == null) Debug.LogError("[HUD] Resources/HUDPanelSettings missing");
            return go.AddComponent<GameHUD>();
        }

        private void OnEnable()
        {
            root = GetComponent<UIDocument>().rootVisualElement;
            root.pickingMode = PickingMode.Ignore;
            var uss = Resources.Load<StyleSheet>("UI/GameHUD");
            if (uss != null) root.styleSheets.Add(uss);
            matchStart = Time.time;
            Build();
        }

        //================== Reconnecting ============
        public void SetReconnecting(bool on)
        {
            if (connectionOverlay == null)
            {
                connectionOverlay = Make("death-overlay death-overlay--on");
                connectionOverlay.Add(MakeLabel("RECONNECTING…", "death-title"));
                root.Add(connectionOverlay);
            }
            connectionOverlay.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
        }

        // ================= Binding =================

        public void BindLocal(string id, HealthController health, WeaponController weapon)
        {
            localId = id;
            localHealth = health;
            localWeapon = weapon;
            localPlayer = health.GetComponentInParent<LocalPlayer>().transform;
            ScoreOf(id);
            healthName.text = PlayerNames.Get(id).ToUpperInvariant();

            health.HealthChanged += OnLocalHealthChanged;
            health.DeadChanged += OnLocalDeadChanged;
            OnLocalHealthChanged(health.CurrentHealth, health.MaxHealth);

            weaponName.text = weapon.Definition != null ? weapon.Definition.weaponId.ToUpperInvariant() : "RIFLE";
            BuildPips(weapon.Definition != null ? weapon.Definition.magazineSize : 30);

            // The HUD draws its own crosshair; switch off the old IMGUI one.
            foreach (CrossHair c in FindObjectsByType<CrossHair>()) c.enabled = false;
        }

        public void BindCombat(CombatNetworkHandler combat) => combat.PlayerDied += OnPlayerDied;

        public void AddPlayer(string id, RemotePlayer player, HealthController health)
        {
            RemovePlayer(id);
            ScoreOf(id);

            var plate = new Plate { player = player, health = health };
            plate.root = Make("nameplate");
            plate.root.EnableInClassList("nameplate--ally", PlayerNames.GetTeam(id) == PlayerNames.GetTeam(localId));
            plate.root.Add(MakeLabel(PlayerNames.Get(id).ToUpperInvariant(), "nameplate-name"));
            plate.bar = MakeBar();
            plate.root.Add(plate.bar.root);
            plate.root.style.display = DisplayStyle.None;
            root.Insert(0, plate.root); // under the rest of the HUD
            plates[id] = plate;

            plate.dot = Make("minimap-dot");
            plate.dot.EnableInClassList("minimap-dot--ally", PlayerNames.GetTeam(id) == PlayerNames.GetTeam(localId));
            minimapView.Add(plate.dot);

            // Hit marker: a remote lost health right after we fired.
            int prev = health.CurrentHealth;
            health.HealthChanged += (cur, _) =>
            {
                if (cur < prev && Time.time - lastShotTime < 0.35f) ShowHitmarker(cur <= 0);
                prev = cur;
            };
        }

        public void RemovePlayer(string id)
        {
            if (!plates.Remove(id, out Plate p)) return;
            p.root.RemoveFromHierarchy();
            p.dot.RemoveFromHierarchy();
        }

        // ================= Build =================

        private void Build()
        {
            root.Clear();
            var hud = Make("hud-root");
            root.Add(hud);

            vignette = Make("damage-vignette");
            hud.Add(vignette);

            if (GameInput.IsTouch)
            {
                hud.AddToClassList("hud-touch");
                hud.Add(new TouchControls());
            }

            BuildTop(hud);
            BuildMinimap(hud);
            BuildCrosshair(hud);
            BuildHealth(hud);
            BuildWeapon(hud);

            killFeed = Make("killfeed");
            hud.Add(killFeed);

            popups = Make("popups");
            hud.Add(popups);

            BuildDeath(hud);
            BuildScoreboard(hud);
        }

        private void BuildTop(VisualElement hud)
        {
            var top = Make("top");

            var compass = Make("compass");
            compassStrip = Make("compass-strip");
            for (int deg = -360; deg <= 720; deg += 15)
            {
                int d = ((deg % 360) + 360) % 360;
                string text = d switch
                {
                    0 => "N",
                    90 => "E",
                    180 => "S",
                    270 => "W",
                    45 => "NE",
                    135 => "SE",
                    225 => "SW",
                    315 => "NW",
                    _ => null
                };
                var tick = Make(text != null ? "compass-tick compass-tick--major" : "compass-tick");
                tick.style.left = deg * CompassPixelsPerDegree;
                tick.Add(text != null
                    ? MakeLabel(text, text.Length == 1 ? "compass-letter compass-letter--cardinal" : "compass-letter")
                    : MakeLabel(d.ToString(), "compass-number"));
                compassStrip.Add(tick);
            }
            compass.Add(compassStrip);
            compass.Add(Make("compass-marker"));
            top.Add(compass);

            var matchBar = Make("matchbar");
            matchBar.Add(MakeStat("KILLS", out killsLabel));
            timerBox = Make("matchbar-timer");
            timerLabel = MakeLabel("00:00", "matchbar-time");
            timerBox.Add(timerLabel);
            matchBar.Add(timerBox);
            matchBar.Add(MakeStat("PLAYERS", out playersLabel));
            top.Add(matchBar);

            hud.Add(top);
        }

        private void BuildMinimap(VisualElement hud)
        {
            Resources.Load<VisualTreeAsset>("UI/Minimap").CloneTree(hud);
            minimapView = hud.Q("minimap-view");

            minimapTexture = new RenderTexture(256, 256, 24);
            minimapCam = new GameObject("MinimapCamera").AddComponent<Camera>();
            minimapCam.transform.SetParent(transform);
            minimapCam.orthographic = true;
            minimapCam.orthographicSize = MinimapRange;
            minimapCam.clearFlags = CameraClearFlags.SolidColor;
            minimapCam.backgroundColor = new Color(0.07f, 0.09f, 0.11f);
            minimapCam.GetUniversalAdditionalCameraData().renderShadows = false;
            // shortcut: draws the map again every frame, use a static map image if FPS drops
            minimapCam.targetTexture = minimapTexture;
            minimapView.style.backgroundImage = Background.FromRenderTexture(minimapTexture);
        }

        private static VisualElement MakeStat(string caption, out Label value)
        {
            var box = Make("matchbar-stat");
            value = MakeLabel("0", "matchbar-value");
            box.Add(value);
            box.Add(MakeLabel(caption, "matchbar-caption"));
            return box;
        }

        private void BuildCrosshair(VisualElement hud)
        {
            crosshair = Make("crosshair");
            AddBar(crosshair, "crosshair-bar", -14, -1, 8, 2);
            AddBar(crosshair, "crosshair-bar", 6, -1, 8, 2);
            AddBar(crosshair, "crosshair-bar", -1, -14, 2, 8);
            AddBar(crosshair, "crosshair-bar", -1, 6, 2, 8);
            crosshair.Add(Make("crosshair-dot"));
            hud.Add(crosshair);

            hitmarker = Make("hitmarker");
            var rot = Make("hitmarker-rot");
            AddBar(rot, "hitmarker-bar", -16, -1, 9, 2);
            AddBar(rot, "hitmarker-bar", 7, -1, 9, 2);
            AddBar(rot, "hitmarker-bar", -1, -16, 2, 9);
            AddBar(rot, "hitmarker-bar", -1, 7, 2, 9);
            hitmarker.Add(rot);
            hud.Add(hitmarker);
        }

        private void BuildHealth(VisualElement hud)
        {
            var panel = Make("health-panel");

            healthName = MakeLabel("PLAYER", "health-name");
            panel.Add(healthName);

            var row = Make("health-row");
            var icon = Make("health-icon");
            AddBar(icon, "health-cross", 7, 2, 4, 14);
            AddBar(icon, "health-cross", 2, 7, 14, 4);
            row.Add(icon);
            healthValue = MakeLabel("100", "health-value");
            row.Add(healthValue);

            var segs = Make("health-segments");
            for (int i = 0; i < HealthSegments; i++)
            {
                var seg = Make("health-seg");
                var fill = Make("health-seg-fill");
                seg.Add(fill);
                segs.Add(seg);
                healthSegments.Add(fill);
            }
            row.Add(segs);
            panel.Add(row);

            healthBar = MakeBar(); // not shown; drives the eased segment values
            hud.Add(panel);
        }

        private void BuildWeapon(VisualElement hud)
        {
            var panel = Make("weapon-panel");

            var head = Make("weapon-head");
            head.Add(MakeLabel("1", "weapon-slot"));
            weaponName = MakeLabel("RIFLE", "weapon-name");
            head.Add(weaponName);
            panel.Add(head);

            var nums = Make("ammo-row");
            ammoValue = MakeLabel("30", "ammo-value");
            ammoReserve = MakeLabel("90", "ammo-reserve");
            nums.Add(ammoValue);
            nums.Add(MakeLabel("/", "ammo-slash"));
            nums.Add(ammoReserve);
            panel.Add(nums);

            pips = Make("pips");
            panel.Add(pips);

            ammoHint = MakeLabel("[R] RELOAD", "ammo-hint");
            ammoHint.style.display = DisplayStyle.None;
            panel.Add(ammoHint);

            hud.Add(panel);
        }

        private void BuildPips(int count)
        {
            pips.Clear();
            pipList.Clear();
            for (int i = 0; i < count; i++)
            {
                var p = Make("pip");
                pips.Add(p);
                pipList.Add(p);
            }
        }

        private void BuildDeath(VisualElement hud)
        {
            deathOverlay = Make("death-overlay");
            var card = Make("death-card");
            card.Add(MakeLabel("YOU WERE ELIMINATED", "death-title"));

            var killer = Make("death-killer");
            killer.Add(MakeLabel("KILLED BY", "death-caption"));
            deathKiller = MakeLabel("", "death-killer-name");
            killer.Add(deathKiller);
            card.Add(killer);

            deathTimer = MakeLabel("", "death-timer");
            card.Add(deathTimer);
            var track = Make("respawn-track");
            respawnFill = Make("respawn-fill");
            track.Add(respawnFill);
            card.Add(track);

            deathOverlay.Add(card);
            hud.Add(deathOverlay);
        }

        private void BuildScoreboard(VisualElement hud)
        {
            scoreboard = Make("scoreboard");
            var card = Make("scoreboard-card");

            var title = Make("scoreboard-title-row");
            title.Add(MakeLabel("DEATHMATCH", "scoreboard-title"));
            title.Add(MakeLabel("ARENA", "scoreboard-map"));
            card.Add(title);

            mvpLabel = MakeLabel("", "mvp-name");
            mvpLabel.style.display = DisplayStyle.None;
            card.Add(mvpLabel);

            var header = Make("score-row score-row--header");
            header.Add(MakeLabel("#", "score-rank"));
            header.Add(MakeLabel("PLAYER", "score-name"));
            header.Add(MakeLabel("K", "score-num"));
            header.Add(MakeLabel("D", "score-num"));
            header.Add(MakeLabel("K/D", "score-num"));
            card.Add(header);

            scoreRows = Make("score-rows");
            card.Add(scoreRows);

            scoreboard.Add(card);
            scoreboard.style.display = DisplayStyle.None;
            hud.Add(scoreboard);
        }

        private void RefreshScoreboard()
        {
            scoreRows.Clear();
            int rank = 1;
            foreach (var kv in scores.OrderByDescending(s => s.Value.kills).ThenBy(s => s.Value.deaths))
            {
                var row = Make(kv.Key == localId ? "score-row score-row--self" : "score-row");
                row.Add(MakeLabel(rank++.ToString(), "score-rank"));
                row.Add(MakeLabel(PlayerNames.Get(kv.Key).ToUpperInvariant(), "score-name"));
                row.Add(MakeLabel(kv.Value.kills.ToString(), "score-num"));
                row.Add(MakeLabel(kv.Value.deaths.ToString(), "score-num"));
                float kd = kv.Value.deaths == 0 ? kv.Value.kills : (float)kv.Value.kills / kv.Value.deaths;
                row.Add(MakeLabel(kd.ToString("0.00"), "score-num"));
                scoreRows.Add(row);
            }
        }

        // ================= Helpers =================

        private static void AddBar(VisualElement parent, string cls, float x, float y, float w, float h)
        {
            var bar = Make(cls);
            bar.style.left = x; bar.style.top = y; bar.style.width = w; bar.style.height = h;
            parent.Add(bar);
        }

        private static VisualElement Make(string classes)
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            foreach (string c in classes.Split(' ')) e.AddToClassList(c);
            return e;
        }

        private static Label MakeLabel(string text, string classes)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            foreach (string c in classes.Split(' ')) l.AddToClassList(c);
            return l;
        }

        private static Bar MakeBar()
        {
            var b = new Bar { root = Make("bar-track"), trail = Make("bar-trail"), fill = Make("bar-fill") };
            b.root.Add(b.trail);
            b.root.Add(b.fill);
            return b;
        }

        private Score ScoreOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return new Score();
            if (!scores.TryGetValue(id, out Score s)) scores[id] = s = new Score();
            return s;
        }

        /// <summary>Toggle a class after a delay so USS transitions play.</summary>
        private static void Pop(VisualElement e, string cls, bool add, long delayMs = 16) =>
            e.schedule.Execute(() => e.EnableInClassList(cls, add)).StartingIn(delayMs);

        // ================= Events =================

        private void OnLocalHealthChanged(int current, int max)
        {
            healthValue.text = current.ToString();
            if (lastHealth >= 0 && current < lastHealth) FlashDamage();
            lastHealth = current;
        }

        private void OnLocalDeadChanged(bool dead)
        {
            if (dead)
            {
                deathTime = Time.time;
                killStreak = 0;
                deathOverlay.style.display = DisplayStyle.Flex;
                Pop(deathOverlay, "death-overlay--on", true);
            }
            else
            {
                deathOverlay.RemoveFromClassList("death-overlay--on");
                deathOverlay.schedule.Execute(() =>
                {
                    if (localHealth == null || !localHealth.IsDead) deathOverlay.style.display = DisplayStyle.None;
                }).StartingIn(400);
            }
            crosshair.style.display = dead ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void OnPlayerDied(string victimId, string killerId)
        {
            ScoreOf(victimId).deaths++;
            bool suicide = string.IsNullOrEmpty(killerId) || killerId == victimId;
            if (!suicide) ScoreOf(killerId).kills++;

            if (victimId == localId)
                deathKiller.text = suicide ? "YOURSELF" : PlayerNames.Get(killerId).ToUpperInvariant();

            if (killerId == localId && !suicide)
            {
                killStreak++;
                ShowElimination(victimId);
            }

            AddKillFeed(victimId, killerId, suicide);
            if (scoreboard.style.display == DisplayStyle.Flex) RefreshScoreboard();
        }

        private void AddKillFeed(string victimId, string killerId, bool suicide)
        {
            var entry = Make("kill-entry kill-entry--hidden");
            entry.EnableInClassList("kill-entry--self", killerId == localId || victimId == localId);

            if (!suicide)
            {
                var k = MakeLabel(PlayerNames.Get(killerId).ToUpperInvariant(), "kill-name kill-name--killer");
                k.EnableInClassList("kill-name--me", killerId == localId);
                entry.Add(k);
            }

            var icon = Make("kill-icon");
            AddBar(icon, "kill-icon-part", 0, 4, 22, 3);
            AddBar(icon, "kill-icon-part", 13, 6, 4, 6);
            AddBar(icon, "kill-icon-part", 0, 3, 5, 5);
            entry.Add(icon);

            var v = MakeLabel(PlayerNames.Get(victimId).ToUpperInvariant(), "kill-name kill-name--victim");
            v.EnableInClassList("kill-name--me", victimId == localId);
            entry.Add(v);

            killFeed.Add(entry);
            while (killFeed.childCount > 5) killFeed.RemoveAt(0);

            Pop(entry, "kill-entry--hidden", false);
            Pop(entry, "kill-entry--hidden", true, (long)(KillFeedSeconds * 1000));
            entry.schedule.Execute(entry.RemoveFromHierarchy).StartingIn((long)(KillFeedSeconds * 1000) + 400);
        }

        private void ShowElimination(string victimId)
        {
            popups.Clear();
            var pop = Make("elim elim--enter");
            string title = killStreak switch { 2 => "DOUBLE KILL", 3 => "TRIPLE KILL", >= 4 => "RAMPAGE", _ => "ELIMINATED" };
            pop.Add(MakeLabel(title, "elim-title"));
            var row = Make("elim-row");
            row.Add(MakeLabel(PlayerNames.Get(victimId).ToUpperInvariant(), "elim-name"));
            row.Add(MakeLabel("+100", "elim-xp"));
            pop.Add(row);
            popups.Add(pop);

            Pop(pop, "elim--enter", false);
            Pop(pop, "elim--exit", true, 1800);
            pop.schedule.Execute(pop.RemoveFromHierarchy).StartingIn(2200);
        }

        private void ShowHitmarker(bool kill)
        {
            hitmarker.EnableInClassList("hitmarker--kill", kill);
            hitmarker.AddToClassList("hitmarker--on");
            hitmarker.schedule.Execute(() => hitmarker.RemoveFromClassList("hitmarker--on")).StartingIn(kill ? 260 : 120);
        }

        private void FlashDamage()
        {
            vignette.AddToClassList("damage-vignette--on");
            vignette.schedule.Execute(() => vignette.RemoveFromClassList("damage-vignette--on")).StartingIn(80);
        }

        // ================= Per frame =================

        private void LateUpdate()
        {
            UpdateTop();
            UpdateHealth();
            UpdateWeapon();

            if (localHealth != null && localHealth.IsDead)
            {
                float t = Mathf.Clamp01((Time.time - deathTime) / RespawnSeconds);
                float left = RespawnSeconds * (1f - t);
                deathTimer.text = left > 0f ? $"RESPAWNING IN {Mathf.CeilToInt(left)}" : "RESPAWNING…";
                respawnFill.style.width = Length.Percent(t * 100f);
            }

            bool tab = matchOver || GameInput.Scores;
            bool showing = scoreboard.style.display == DisplayStyle.Flex;
            if (tab != showing)
            {
                if (tab) RefreshScoreboard();
                scoreboard.style.display = tab ? DisplayStyle.Flex : DisplayStyle.None;
            }

            UpdateNameplates();
            UpdateMinimap();
            GameInput.EndFrame();
        }

        private void UpdateTop()
        {
            int s = Mathf.Max(0, Mathf.CeilToInt(MatchDurationSeconds - (Time.time - matchStart)));
            timerLabel.text = $"{s / 60:00}:{s % 60:00}";
            timerBox.EnableInClassList("matchbar-timer--low", s <= 30);
            killsLabel.text = localId != null ? ScoreOf(localId).kills.ToString() : "0";
            playersLabel.text = (plates.Count + (localId != null ? 1 : 0)).ToString();

            Camera cam = Camera.main;
            if (cam != null)
                compassStrip.style.left = CompassWidth * 0.5f - cam.transform.eulerAngles.y * CompassPixelsPerDegree;
        }

        private void UpdateHealth()
        {
            if (localHealth == null) return;

            float ratio = (float)localHealth.CurrentHealth / Mathf.Max(1, localHealth.MaxHealth);
            UpdateBar(healthBar, ratio);

            for (int i = 0; i < healthSegments.Count; i++)
            {
                float segFill = Mathf.Clamp01(healthBar.shown * HealthSegments - i);
                VisualElement f = healthSegments[i];
                f.style.width = Length.Percent(segFill * 100f);
                f.EnableInClassList("health-seg-fill--mid", ratio <= 0.5f && ratio > 0.25f);
                f.EnableInClassList("health-seg-fill--low", ratio <= 0.25f);
            }
            healthValue.EnableInClassList("health-value--low", ratio <= 0.25f);
        }

        private void UpdateWeapon()
        {
            if (localWeapon == null) return;

            int ammo = localWeapon.Ammo;
            if (lastAmmo >= 0 && ammo < lastAmmo) lastShotTime = Time.time;
            lastAmmo = ammo;

            int mag = Mathf.Max(1, pipList.Count);
            bool low = ammo <= mag / 4;
            ammoValue.text = ammo.ToString();
            ammoReserve.text = localWeapon.ReserveAmmo.ToString();
            ammoValue.EnableInClassList("ammo-value--empty", ammo == 0);
            ammoValue.EnableInClassList("ammo-value--low", ammo > 0 && low);

            for (int i = 0; i < pipList.Count; i++)
                pipList[i].EnableInClassList("pip--spent", i >= ammo);

            ammoHint.text = ammo == 0 && localWeapon.ReserveAmmo == 0 ? "NO AMMO" : GameInput.IsTouch ? "RELOAD" : "[R] RELOAD";
            ammoHint.style.display = low ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void UpdateNameplates()
        {
            Camera cam = Camera.main;
            if (cam == null || root.panel == null) return;

            foreach (Plate p in plates.Values)
            {
                if (p.player == null) { p.root.style.display = DisplayStyle.None; continue; }

                Vector3 head = p.player.transform.position + Vector3.up * (p.player.Height + 0.35f);
                Vector3 vp = cam.WorldToViewportPoint(head);
                bool visible = p.player.IsVisible && (p.health == null || !p.health.IsDead)
                               && vp.z > 0f && vp.z < NameplateMaxDistance
                               && vp.x > -0.1f && vp.x < 1.1f && vp.y > -0.1f && vp.y < 1.1f;

                p.root.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (!visible) continue;

                Vector2 pos = RuntimePanelUtils.CameraTransformWorldToPanel(root.panel, head, cam);
                p.root.style.left = pos.x;
                p.root.style.top = pos.y;
                p.root.style.opacity = Mathf.Lerp(1f, 0.35f, vp.z / NameplateMaxDistance);

                if (p.health != null)
                    UpdateBar(p.bar, (float)p.health.CurrentHealth / Mathf.Max(1, p.health.MaxHealth));
            }
        }

        private void UpdateMinimap()
        {
            if (localPlayer == null) return;

            minimapCam.transform.SetPositionAndRotation(
                localPlayer.position + Vector3.up * MinimapHeight,
                Quaternion.Euler(90f, localPlayer.eulerAngles.y, 0f));

            foreach (Plate p in plates.Values)
            {
                bool show = p.player != null && p.player.IsVisible;
                p.dot.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                if (!show) continue;

                // Players outside the range stay on the edge of the map.
                Vector3 vp = minimapCam.WorldToViewportPoint(p.player.transform.position);
                p.dot.style.left = Length.Percent(Mathf.Clamp(vp.x, 0.04f, 0.96f) * 100f);
                p.dot.style.top = Length.Percent((1f - Mathf.Clamp(vp.y, 0.04f, 0.96f)) * 100f);
            }
        }

        /// <summary>Fill eases to the new value; the pale trail behind it drains slowly.</summary>
        private static void UpdateBar(Bar b, float target)
        {
            target = Mathf.Clamp01(target);
            b.shown = target > b.shown ? target : Mathf.MoveTowards(b.shown, target, Time.deltaTime * 4f);
            b.trailValue = target >= b.trailValue ? target : Mathf.MoveTowards(b.trailValue, target, Time.deltaTime * 0.8f);

            b.fill.style.width = Length.Percent(b.shown * 100f);
            b.trail.style.width = Length.Percent(b.trailValue * 100f);
            b.fill.EnableInClassList("bar-fill--mid", target <= 0.5f && target > 0.25f);
            b.fill.EnableInClassList("bar-fill--low", target <= 0.25f);
        }

        public void SyncClock(float secondsLeft) =>
    matchStart = Time.time + secondsLeft - MatchDurationSeconds;

        public void ShowMatchOver(string mvpId, JArray finalScores)
        {
            matchOver = true; // LateUpdate keeps the scoreboard open
            scores.Clear();
            foreach (JToken s in finalScores)
                scores[(string)s["id"]] = new Score { kills = (int)s["kills"], deaths = (int)s["deaths"] };

            mvpLabel.text = mvpId == null ? "NO MVP" : $"MVP  {PlayerNames.Get(mvpId).ToUpperInvariant()}";
            mvpLabel.style.display = DisplayStyle.Flex;
            deathOverlay.style.display = DisplayStyle.None;
            crosshair.style.display = DisplayStyle.None;
            RefreshScoreboard();
        }


        private void OnDestroy()
        {
            if (minimapTexture != null) minimapTexture.Release();
            if (localHealth != null)
            {
                localHealth.HealthChanged -= OnLocalHealthChanged;
                localHealth.DeadChanged -= OnLocalDeadChanged;
            }
        }
    }
}
