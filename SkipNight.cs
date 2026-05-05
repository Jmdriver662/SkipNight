using System;
using System.Collections.Generic;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("SkipNight", "JMdriver/AI", "1.3.0")]
    [Description("Allows players to vote to skip nighttime with an on-screen GUI")]
    class SkipNight : RustPlugin
    {
        // ─────────────────────────────────────────────────────────────
        //  Config
        // ─────────────────────────────────────────────────────────────
        private Configuration config;

        class Configuration
        {
            public string NightStartTime      = "20:00";
            public string NightEndTime        = "06:00";
            public float  VotePassPercent     = 0.51f;
            public float  VoteDurationSeconds = 300f;
            public string SkipToTime          = "07:00";
            public float  VoteCooldownSeconds = 300f;
            public string ChatPrefix          = "<color=#e8c97e>[SkipNight]</color>";

            // Chat messages — supports {prefix} placeholder
            public string MsgVoteStarted      = "{prefix} Vote to skip night started! Type /y or /n.";
            public string MsgVotePassed       = "{prefix} Vote passed! Skipping to dawn...";
            public string MsgVoteFailed       = "{prefix} Vote failed. Endure the night.";
            public string MsgAlreadyVoted     = "{prefix} You have already voted.";
            public string MsgNoVoteActive     = "{prefix} No vote is currently active.";
            public string MsgNotNight         = "{prefix} It is not night time.";
            public string MsgCooldown         = "{prefix} Please wait {seconds}s before starting another vote.";
            public string MsgVoteAlreadyActive= "{prefix} A vote is already in progress.";
            public string MsgVoteInitiated    = "{prefix} You started a skip-night vote!";
            public string MsgYouVotedYes      = "{prefix} You voted YES.";
            public string MsgYouVotedNo       = "{prefix} You voted NO.";
            public string MsgNoPermission     = "{prefix} You don't have permission.";
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try   { config = Config.ReadObject<Configuration>(); }
            catch { config = new Configuration(); SaveConfig(); }
        }

        protected override void SaveConfig() => Config.WriteObject(config);
        protected override void LoadDefaultConfig() => config = new Configuration();

        // ─────────────────────────────────────────────────────────────
        //  State
        // ─────────────────────────────────────────────────────────────
        private readonly HashSet<ulong> _yesVoters = new HashSet<ulong>();
        private readonly HashSet<ulong> _noVoters  = new HashSet<ulong>();
        private readonly HashSet<ulong> _guiOpen   = new HashSet<ulong>();

        private readonly Dictionary<ulong, (int yes, int secs)> _lastSent
            = new Dictionary<ulong, (int, int)>();

        // Tracks the last integer second displayed — only redraws when a full second boundary is crossed
        private int _lastDisplayedSec = -1;

        private bool  _voteActive         = false;
        private float _voteEndTime;
        private float _lastVoteEndTime    = -999f;
        private bool  _nightVoteTriggered = false;
        private Timer _voteTimer;
        private Timer _tickTimer;
        private Timer _voteTickTimer;

        private const string UI_OVERLAY = "SkipNight_Overlay";

        // ─────────────────────────────────────────────────────────────
        //  Permissions
        // ─────────────────────────────────────────────────────────────
        private const string PERM_VOTE  = "skipnight.vote";
        private const string PERM_FORCE = "skipnight.force";

        // ─────────────────────────────────────────────────────────────
        //  Lang
        // ─────────────────────────────────────────────────────────────
        //  Messages — read from config, support {prefix} and {seconds}
        // ─────────────────────────────────────────────────────────────
        string Msg(string raw, int seconds = 0) => raw
            .Replace("{prefix}", config.ChatPrefix)
            .Replace("{seconds}", seconds.ToString());

        // ─────────────────────────────────────────────────────────────
        //  Hooks
        // ─────────────────────────────────────────────────────────────
        void OnServerInitialized()
        {
            permission.RegisterPermission(PERM_VOTE, this);
            permission.RegisterPermission(PERM_FORCE, this);
            // Lightweight night-check timer — only watches for night, no GUI work
            _tickTimer = timer.Every(2f, OnNightCheck);
        }

        void Unload()
        {
            _voteTimer?.Destroy();
            _tickTimer?.Destroy();
            _voteTickTimer?.Destroy();
            foreach (var player in BasePlayer.activePlayerList)
                DestroyGui(player);
        }

        void OnPlayerConnected(BasePlayer player)
        {
            if (!_voteActive) return;
            _lastSent.Clear();
            foreach (var p in BasePlayer.activePlayerList)
                BuildGui(p);
        }

        void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            _yesVoters.Remove(player.userID);
            _noVoters.Remove(player.userID);
            _guiOpen.Remove(player.userID);
            _lastSent.Remove(player.userID);
            if (!_voteActive) return;
            CheckVoteResult(false);
            // Rebuild GUI for remaining players so needed count reflects new player count
            if (_voteActive)
            {
                _lastSent.Clear();
                foreach (var p in BasePlayer.activePlayerList)
                    BuildGui(p);
            }
        }

        // ─────────────────────────────────────────────────────────────
        //  Commands
        // ─────────────────────────────────────────────────────────────
        [ChatCommand("skipnight")]
        void CmdSkipNight(BasePlayer player, string cmd, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, PERM_VOTE))
            { SendReply(player, Msg(config.MsgNoPermission)); return; }

            if (!IsNight())
            { SendReply(player, Msg(config.MsgNotNight)); return; }

            if (_voteActive)
            { SendReply(player, Msg(config.MsgVoteAlreadyActive)); return; }

            float cooldownLeft = config.VoteCooldownSeconds - (Time.realtimeSinceStartup - _lastVoteEndTime);
            if (cooldownLeft > 0)
            { SendReply(player, Msg(config.MsgCooldown, Mathf.CeilToInt(cooldownLeft))); return; }

            StartVote(player);
        }

        [ChatCommand("forceskip")]
        void CmdForceSkip(BasePlayer player, string cmd, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, PERM_FORCE))
            { SendReply(player, Msg(config.MsgNoPermission)); return; }

            if (_voteActive)
            { SendReply(player, Msg(config.MsgVoteAlreadyActive)); return; }

            StartVote(player);
        }

        [ChatCommand("y")]
        void CmdVoteYes(BasePlayer player, string cmd, string[] args) => CastVote(player, true);

        [ChatCommand("n")]
        void CmdVoteNo(BasePlayer player, string cmd, string[] args) => CastVote(player, false);

        [ConsoleCommand("skipnight.vote")]
        void ConCmdVote(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player == null) return;
            CastVote(player, arg.GetString(0).ToLower() == "yes");
        }

        [ConsoleCommand("skipnight.close")]
        void ConCmdClose(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player != null) DestroyGui(player);
        }

        // ─────────────────────────────────────────────────────────────
        //  Vote logic
        // ─────────────────────────────────────────────────────────────
        void StartAutoVote()
        {
            _voteActive = true;
            _yesVoters.Clear();
            _noVoters.Clear();
            _voteEndTime = Time.realtimeSinceStartup + config.VoteDurationSeconds;
            _lastDisplayedSec = -1;

            Server.Broadcast(Msg(config.MsgVoteStarted));

            foreach (var p in BasePlayer.activePlayerList)
                BuildGui(p);

            _voteTimer     = timer.Once(config.VoteDurationSeconds, () => EndVote());
            _voteTickTimer = timer.Every(0.5f, OnVoteTick);
        }

        void StartVote(BasePlayer initiator)
        {
            _voteActive = true;
            _yesVoters.Clear();
            _noVoters.Clear();
            _voteEndTime = Time.realtimeSinceStartup + config.VoteDurationSeconds;
            _lastDisplayedSec = -1;

            Server.Broadcast(Msg(config.MsgVoteStarted));
            SendReply(initiator, Msg(config.MsgVoteInitiated));

            foreach (var p in BasePlayer.activePlayerList)
                BuildGui(p);

            _voteTimer     = timer.Once(config.VoteDurationSeconds, () => EndVote());
            _voteTickTimer = timer.Every(0.5f, OnVoteTick);
        }

        void CastVote(BasePlayer player, bool yes)
        {
            if (!_voteActive)
            { SendReply(player, Msg(config.MsgNoVoteActive)); return; }

            if (_yesVoters.Contains(player.userID) || _noVoters.Contains(player.userID))
            { SendReply(player, Msg(config.MsgAlreadyVoted)); return; }

            if (yes) { _yesVoters.Add(player.userID); SendReply(player, Msg(config.MsgYouVotedYes)); }
            else     { _noVoters.Add(player.userID);  SendReply(player, Msg(config.MsgYouVotedNo)); }

            RefreshAllGui();
            CheckVoteResult(false);
        }

        void CheckVoteResult(bool forceEnd)
        {
            int total  = BasePlayer.activePlayerList.Count;
            int yes    = _yesVoters.Count;
            int no     = _noVoters.Count;
            int needed = Mathf.CeilToInt(total * config.VotePassPercent);

            bool thresholdReached = yes >= needed;
            bool allVotesCast     = (yes + no) >= total;

            if (thresholdReached || allVotesCast || forceEnd)
                EndVote(thresholdReached);
        }

        void EndVote(bool? forcedResult = null)
        {
            if (!_voteActive) return;

            _voteActive = false;
            _lastVoteEndTime = Time.realtimeSinceStartup;
            _voteTimer?.Destroy();
            _voteTickTimer?.Destroy();
            _voteTickTimer = null;

            int total  = BasePlayer.activePlayerList.Count;
            int yes    = _yesVoters.Count;
            int needed = Mathf.CeilToInt(total * config.VotePassPercent);
            bool passed = forcedResult ?? (yes >= needed);

            foreach (var p in BasePlayer.activePlayerList)
                DestroyGui(p);

            _lastSent.Clear();

            if (passed)
            {
                Server.Broadcast(Msg(config.MsgVotePassed));
                if (TOD_Sky.Instance != null)
                {
                    TOD_Sky.Instance.Cycle.Day++;
                    TOD_Sky.Instance.Cycle.Hour = ParseTime(config.SkipToTime, 7f);
                }
                else
                    ConsoleSystem.Run(ConsoleSystem.Option.Server, $"env.time {ParseTime(config.SkipToTime, 7f)}");
            }
            else
            {
                Server.Broadcast(Msg(config.MsgVoteFailed));
            }
        }

        // ─────────────────────────────────────────────────────────────
        //  Tick
        // ─────────────────────────────────────────────────────────────

        // Runs every 2s always — only checks whether night has started
        void OnNightCheck()
        {
            if (_voteActive) return;

            if (IsNight())
            {
                if (!_nightVoteTriggered)
                {
                    _nightVoteTriggered = true;
                    float cooldownLeft = config.VoteCooldownSeconds - (Time.realtimeSinceStartup - _lastVoteEndTime);
                    if (cooldownLeft <= 0 && BasePlayer.activePlayerList.Count > 0)
                        StartAutoVote();
                }
            }
            else
            {
                _nightVoteTriggered = false;
            }
        }

        // Runs every 0.5s while a vote is active — handles GUI refresh and timeout
        void OnVoteTick()
        {
            if (!_voteActive) return;

            if (Time.realtimeSinceStartup >= _voteEndTime)
            {
                EndVote();
                return;
            }

            // Only refresh if a new whole second has been crossed
            int currentSec = Mathf.FloorToInt(_voteEndTime - Time.realtimeSinceStartup);
            if (currentSec == _lastDisplayedSec) return;
            _lastDisplayedSec = currentSec;

            RefreshAllGui();
        }

        void RefreshAllGui()
        {
            foreach (var p in BasePlayer.activePlayerList)
                if (_guiOpen.Contains(p.userID))
                    UpdateGui(p);
        }

        // ─────────────────────────────────────────────────────────────
        //  Helpers
        // ─────────────────────────────────────────────────────────────
        bool IsNight()
        {
            float current = TOD_Sky.Instance?.Cycle.Hour ?? 12f;
            float start   = ParseTime(config.NightStartTime, 20f);
            float end     = ParseTime(config.NightEndTime,    6f);
            return current >= start || current < end;
        }

        static float ParseTime(string t, float fallback)
        {
            if (string.IsNullOrEmpty(t)) return fallback;
            var parts = t.Split(':');
            if (parts.Length != 2) return fallback;
            if (!int.TryParse(parts[0], out int h) || !int.TryParse(parts[1], out int m))
                return fallback;
            return Mathf.Clamp(h, 0, 23) + Mathf.Clamp(m, 0, 59) / 60f;
        }

        // ─────────────────────────────────────────────────────────────
        //  CUI
        // ─────────────────────────────────────────────────────────────
        void BuildGui(BasePlayer player)
        {
            DestroyGui(player);
            _guiOpen.Add(player.userID);

            int total      = BasePlayer.activePlayerList.Count;
            int yes        = _yesVoters.Count;
            int no         = _noVoters.Count;
            int needed     = Mathf.CeilToInt(total * config.VotePassPercent);
            int secsLeft   = Mathf.FloorToInt(Mathf.Max(0, _voteEndTime - Time.realtimeSinceStartup));
            float fillRatio = total > 0 ? Mathf.Clamp01((float)yes / needed) : 0f;

            var c = new CuiElementContainer();

            // ── Root: 200px wide, 75px tall, 8px from right, 8px from top ──
            c.Add(new CuiPanel
            {
                Image         = { Color = "0 0 0 0" },
                RectTransform = {
                    AnchorMin = "1 1", AnchorMax = "1 1",
                    OffsetMin = "-408 -83", OffsetMax = "-208 -8"
                },
                CursorEnabled = false
            }, "Hud.Menu", UI_OVERLAY);

            // ── Blue top accent bar ───────────────────────────────────
            c.Add(new CuiPanel
            {
                Image         = { Color = "0.23 0.49 0.85 1" },
                RectTransform = { AnchorMin = "0 0.945", AnchorMax = "1 1" }
            }, UI_OVERLAY);

            // ── Dark body ─────────────────────────────────────────────
            c.Add(new CuiPanel
            {
                Image         = { Color = "0.04 0.055 0.086 0.96" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 0.945" }
            }, UI_OVERLAY, "SkipNight_Body");

            // ── Title (left) ──────────────────────────────────────────
            c.Add(new CuiLabel
            {
                Text          = { Text = "Skip Night", FontSize = 11,
                                  Align = TextAnchor.MiddleLeft,
                                  Color = "0.78 0.85 0.95 1" },
                RectTransform = { AnchorMin = "0.03 0.68", AnchorMax = "0.50 1.0" }
            }, "SkipNight_Body");

            // ── Countdown (right) — brighter so it's visible ──────────
            c.Add(new CuiLabel
            {
                Text          = { Text = $"{secsLeft}s remaining", FontSize = 12,
                                  Align = TextAnchor.MiddleRight,
                                  Color = "0.78 0.85 0.95 1" },
                RectTransform = { AnchorMin = "0.30 0.68", AnchorMax = "0.97 1.0" }
            }, "SkipNight_Body", "SkipNight_Countdown");

            // ── SKIP button ───────────────────────────────────────────
            c.Add(new CuiButton
            {
                Button        = { Command = "skipnight.vote yes", Color = "0.12 0.39 0.22 1" },
                RectTransform = { AnchorMin = "0.02 0.38", AnchorMax = "0.49 0.67" },
                Text          = { Text = "SKIP", FontSize = 11,
                                  Align = TextAnchor.MiddleCenter,
                                  Color = "0.56 0.91 0.66 1" }
            }, "SkipNight_Body");

            // ── NO button ─────────────────────────────────────────────
            c.Add(new CuiButton
            {
                Button        = { Command = "skipnight.vote no", Color = "0.43 0.12 0.12 1" },
                RectTransform = { AnchorMin = "0.51 0.38", AnchorMax = "0.98 0.67" },
                Text          = { Text = "NO", FontSize = 11,
                                  Align = TextAnchor.MiddleCenter,
                                  Color = "0.94 0.63 0.63 1" }
            }, "SkipNight_Body");

            // ── Needed label ──────────────────────────────────────────
            c.Add(new CuiLabel
            {
                Text          = { Text = $"{yes} of {needed} needed", FontSize = 10,
                                  Align = TextAnchor.MiddleRight,
                                  Color = "0.78 0.85 0.95 1" },
                RectTransform = { AnchorMin = "0.02 0.22", AnchorMax = "0.98 0.38" }
            }, "SkipNight_Body", "SkipNight_Tally");

            // ── Progress bar bg (half height) ─────────────────────────
            c.Add(new CuiPanel
            {
                Image         = { Color = "0.18 0.22 0.30 1" },
                RectTransform = { AnchorMin = "0.02 0.10", AnchorMax = "0.98 0.20" }
            }, "SkipNight_Body", "SkipNight_BarBg");

            // ── Progress bar fill ─────────────────────────────────────
            c.Add(new CuiPanel
            {
                Image         = { Color = "0.23 0.49 0.85 1" },
                RectTransform = { AnchorMin = "0 0", AnchorMax = $"{fillRatio:F2} 1" }
            }, "SkipNight_BarBg", "SkipNight_BarFill");

            CuiHelper.AddUi(player, c);
        }

        void UpdateGui(BasePlayer player)
        {
            if (!_guiOpen.Contains(player.userID)) return;

            int total      = BasePlayer.activePlayerList.Count;
            int yes        = _yesVoters.Count;
            int no         = _noVoters.Count;
            int needed     = Mathf.CeilToInt(total * config.VotePassPercent);
            int secsLeft   = Mathf.FloorToInt(Mathf.Max(0, _voteEndTime - Time.realtimeSinceStartup));
            float fillRatio = total > 0 ? Mathf.Clamp01((float)yes / needed) : 0f;

            _lastSent.TryGetValue(player.userID, out var last);
            bool yesChanged  = last.yes  != yes;
            bool secsChanged = last.secs != secsLeft;

            if (!yesChanged && !secsChanged) return;

            _lastSent[player.userID] = (yes, secsLeft);

            var c = new CuiElementContainer();

            // Redraw buttons, bar and tally only when vote count changes
            if (yesChanged)
            {
                CuiHelper.DestroyUi(player, "SkipNight_BarFill");
                CuiHelper.DestroyUi(player, "SkipNight_Tally");

                c.Add(new CuiPanel
                {
                    Image         = { Color = "0.23 0.49 0.85 1" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = $"{fillRatio:F2} 1" }
                }, "SkipNight_BarBg", "SkipNight_BarFill");

                c.Add(new CuiLabel
                {
                    Text          = { Text = $"{yes} of {needed} needed",
                                      FontSize = 10, Align = TextAnchor.MiddleRight,
                                      Color = "0.78 0.85 0.95 1" },
                    RectTransform = { AnchorMin = "0.02 0.22", AnchorMax = "0.98 0.38" }
                }, "SkipNight_Body", "SkipNight_Tally");
            }

            if (secsChanged)
            {
                CuiHelper.DestroyUi(player, "SkipNight_Countdown");

                c.Add(new CuiLabel
                {
                    Text          = { Text = $"{secsLeft}s remaining",
                                      FontSize = 12, Align = TextAnchor.MiddleRight,
                                      Color = secsLeft < 10 ? "0.95 0.45 0.30 1" : "0.78 0.85 0.95 1" },
                    RectTransform = { AnchorMin = "0.30 0.68", AnchorMax = "0.97 1.0" }
                }, "SkipNight_Body", "SkipNight_Countdown");
            }

            if (c.Count > 0)
                CuiHelper.AddUi(player, c);
        }

        void DestroyGui(BasePlayer player)
        {
            _guiOpen.Remove(player.userID);
            CuiHelper.DestroyUi(player, UI_OVERLAY);
            // Clean up any stale child panels from previous versions
            CuiHelper.DestroyUi(player, "SkipNight_Body");
            CuiHelper.DestroyUi(player, "SkipNight_BarBg");
            CuiHelper.DestroyUi(player, "SkipNight_BarFill");
            CuiHelper.DestroyUi(player, "SkipNight_Tally");
            CuiHelper.DestroyUi(player, "SkipNight_Countdown");
        }
    }
}
