# SkipNight
**Version:** 1.3.0  
**Author:** JMdriver/AI  
**Framework:** Oxide / uMod  
**Game:** Rust

A Rust server plugin that lets players vote to skip nighttime. When enough votes are cast the server advances to the next in-game day at dawn. Votes start automatically when night falls, or manually by players with the appropriate permission. All online players see a compact HUD panel in the upper-right corner of the screen showing vote status, SKIP/NO buttons, a progress bar, and a live countdown.

---

## Installation

1. Copy `SkipNight.cs` into your `oxide/plugins/` folder.
2. The plugin compiles and loads automatically.
3. A config file is generated at `oxide/config/SkipNight.json` on first load.
4. Grant permissions as needed (see below).

To force a clean config after updating:
```
del oxide/config/SkipNight.json
o.reload SkipNight
```

---

## Features

- Automatically starts a vote when night begins
- Compact HUD panel in the upper-right corner with clickable SKIP and NO buttons
- Live progress bar filling as yes votes accumulate
- Countdown timer that turns orange under 10 seconds
- Vote ends immediately when the threshold is reached or all players have voted
- Required vote count updates in real time when players connect or disconnect mid-vote
- Advances to the next in-game day at dawn — does not reset the current day
- Cooldown between votes to prevent spam
- All chat messages fully configurable in the config file

---

## Permissions

| Permission | Description |
|---|---|
| `skipnight.vote` | Start a vote with `/skipnight`. Night only, respects cooldown. |
| `skipnight.force` | Start a vote with `/forceskip` at any time. Bypasses night check and cooldown. |

**Grant examples:**
```
oxide.grant group default skipnight.vote
oxide.grant group admin skipnight.force
```

---

## Commands

| Command | Permission | Description |
|---|---|---|
| `/skipnight` | `skipnight.vote` | Start a skip night vote. Only works at night and respects the cooldown. |
| `/forceskip` | `skipnight.force` | Force start a vote at any time. Bypasses night check and cooldown. Useful for testing. |
| `/y` | None | Vote YES on the active vote. |
| `/n` | None | Vote NO on the active vote. |

Players can also click the **SKIP** and **NO** buttons directly on the HUD panel.

---

## Configuration

Located at `oxide/config/SkipNight.json`. Run `o.reload SkipNight` after saving changes.

### Timing

| Field | Default | Description |
|---|---|---|
| `NightStartTime` | `"20:00"` | Time night begins and auto-vote triggers (24hr HH:mm format) |
| `NightEndTime` | `"06:00"` | Time night ends (24hr HH:mm format) |
| `SkipToTime` | `"07:00"` | Time set on the next day when the vote passes (24hr HH:mm format) |
| `VoteDurationSeconds` | `300` | How long the vote lasts in seconds |
| `VoteCooldownSeconds` | `300` | Minimum seconds between votes |
| `VotePassPercent` | `0.51` | Fraction of online players needed to pass (0.51 = 51%) |

### Chat

| Field | Default | Description |
|---|---|---|
| `ChatPrefix` | `"<color=#e8c97e>[SkipNight]</color>"` | Prefix shown before all plugin messages. Supports Rust rich text tags. |

### Messages

All messages support the `{prefix}` placeholder which is replaced at runtime with the value of `ChatPrefix`. The `MsgCooldown` message also supports `{seconds}`, replaced with the remaining cooldown time.

| Field | Default |
|---|---|
| `MsgVoteStarted` | `{prefix} Vote to skip night started! Type /y or /n.` |
| `MsgVotePassed` | `{prefix} Vote passed! Skipping to dawn...` |
| `MsgVoteFailed` | `{prefix} Vote failed. Endure the night.` |
| `MsgAlreadyVoted` | `{prefix} You have already voted.` |
| `MsgNoVoteActive` | `{prefix} No vote is currently active.` |
| `MsgNotNight` | `{prefix} It is not night time.` |
| `MsgCooldown` | `{prefix} Please wait {seconds}s before starting another vote.` |
| `MsgVoteAlreadyActive` | `{prefix} A vote is already in progress.` |
| `MsgVoteInitiated` | `{prefix} You started a skip-night vote!` |
| `MsgYouVotedYes` | `{prefix} You voted YES.` |
| `MsgYouVotedNo` | `{prefix} You voted NO.` |
| `MsgNoPermission` | `{prefix} You don't have permission.` |

---

## How It Works

1. The plugin checks every 2 seconds whether it is night based on `NightStartTime` and `NightEndTime`.
2. When night begins a vote is automatically started and the HUD panel opens for all online players.
3. Players click SKIP or NO on the panel, or type `/y` or `/n` in chat.
4. The required votes threshold is recalculated live — if a player joins or leaves mid-vote the needed count updates immediately for all players.
5. The vote ends early if the required threshold of SKIP votes is reached, or if all players have voted.
6. If the vote passes the server increments the in-game day and sets the time to `SkipToTime`.
7. If the vote fails or the timer expires a failure message is broadcast and the panel closes.
8. A cooldown (`VoteCooldownSeconds`) prevents another auto-vote from triggering immediately the following night.

---

## Notes

- The plugin uses `TOD_Sky` to advance time. If `TOD_Sky` is unavailable it falls back to the `env.time` console command.
- The HUD panel is parented to `Hud.Menu` for reliable visibility across all game states.
- The countdown timer updates every second. Minor visual jitter is a known Rust CUI limitation and does not affect vote accuracy.
- Only one vote can be active at a time.
- The panel is non-blocking — players can move, fight, and interact normally while it is visible.
