// SPDX-License-Identifier: MIT. Server plugin for local/private, conventional competitive CS2.
// Only suppresses/holds inputs of engine NPCs; never synthesizes aim, shots, projectiles or items.
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using FairPractice;

namespace FairPracticeServer;
public sealed class FairPracticePlugin : BasePlugin
{
    public override string ModuleName => "FairPractice";
    public override string ModuleVersion => "0.1.0";
    public override string ModuleAuthor => "FairPractice contributors";

    sealed class BotData
    {
        public uint Pawn;
        public SightGate Sight = new();
        public long ShotToken, BrakeToken;
        public ulong VetoMask;
        public float DamageUntil, LastGearT = -20, BrakeSince, RoamUntil, FootAt = -99, Fwd, Left;
        public P3? Foot;
        public Nade LastGear;
        public float LastAngle;
        public P3 LastPos;
        public int Team;
    }

    IBotControllerApi? api;
    readonly Dictionary<int, BotData> bots = new();
    readonly List<(P3 pos, float until)> fire = new();
    readonly SiteSquad site = new();
    readonly UtilityTeam utility = new();
    readonly HashSet<int> shotsSeen = new();
    readonly List<float> firstShots = new();
    readonly ThrowAudit audit = new();
    int unknownThrower, siteSamples, emptySite, epoch;
    int rnd, shots, headKills, kills, vetoLeaks, throws, unpaired, brakes, takes, missedApi;
    float nextSelect, highestTurn, lastPlant = -1;
    bool wasArmed;
    static bool Valid(CCSPlayerController? p) => p != null && p.IsValid && p.PawnIsAlive && !p.IsHLTV;
    static bool Bot(CCSPlayerController? p) => Valid(p) && p!.IsBot && !p.HasBeenControlledByPlayerThisRound;
    static bool PrivateCompetitive() => ConVar.Find("sv_lan")?.GetPrimitiveValue<bool>() == true && ConVar.Find("game_type")?.GetPrimitiveValue<int>() == 0 && ConVar.Find("game_mode")?.GetPrimitiveValue<int>() == 1;
    static P3 Pos(Vector v) => new(v.X, v.Y, v.Z);
    static float Time => Server.CurrentTime;

    static (string name, bool owned, CBasePlayerWeapon? active) Weapon(CCSPlayerPawn pawn)
    {
        var w = pawn.WeaponServices;
        var a = w?.ActiveWeapon.Value;
        if (w == null || a == null || !a.IsValid)
            return ("", false, null);
        uint id = w.ActiveWeapon.Raw;
        return (a.DesignerName, w.MyWeapons.Any(h => h.Raw == id), a);
    }

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnTick>(Tick);
        // Attribution is filled after spawn; recheck the complete entity handle to avoid
        // pairing a recycled index. A projectile is evidence, never created or changed.
        RegisterListener<Listeners.OnEntitySpawned>(e =>
        {
            if (!wasArmed || !e.IsValid)
                return;
            var kind = ThrowAudit.ProjectileKind(e.DesignerName);
            if (kind == Nade.None)
                return;
            var ix = (int)e.Index;
            uint handle = e.EntityHandle.Raw;
            int ep = epoch;
            Server.NextFrame(() =>
            {
                if (!wasArmed || epoch != ep)
                    return;
                var pr = Utilities.GetEntityFromIndex<CBaseCSGrenadeProjectile>(ix);
                if (pr is null || !pr.IsValid || pr.EntityHandle.Raw != handle)
                {
                    unknownThrower++;
                    return;
                }

                uint pawn = pr.Thrower.Raw;
                if (pawn == uint.MaxValue || pawn == 0)
                {
                    unknownThrower++;
                    return;
                }

                if (bots.Values.Any(b => b.Pawn == pawn))
                    audit.Note(pawn, kind, Time, true);
            });
        });
        RegisterListener<Listeners.OnMapStart>(_ => ResetAll());
        RegisterListener<Listeners.OnMapEnd>(ResetAll);
        RegisterListener<Listeners.OnClientDisconnect>(slot => Forget(slot));
        RegisterEventHandler<EventRoundStart>((e, i) =>
        {
            ResetAll();
            rnd++;
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundEnd>((e, i) =>
        {
            if (wasArmed)
                Report();
            ResetAll();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventBotTakeover>((e, i) =>
        {
            foreach (int s in bots.Keys.ToArray())
                Forget(s);
            takes++;
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventBombPlanted>((e, i) =>
        {
            if (PrivateCompetitive() && e.Userid is { IsValid: true } p && p.TeamNum == 2 && p.PlayerPawn.Value?.AbsOrigin is { } x)
            {
                lastPlant = Time;
                site.Start(Pos(x), Time, ConVar.Find("mp_c4timer")?.GetPrimitiveValue<int>() ?? 40, true);
            }

            return HookResult.Continue;
        });
        RegisterEventHandler<EventBombDefused>((e, i) =>
        {
            site.Clear();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventBombExploded>((e, i) =>
        {
            site.Clear();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventInfernoStartburn>((e, i) =>
        {
            if (PrivateCompetitive())
                fire.Add((new(e.X, e.Y, e.Z), Time + 8));
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerHurt>((e, i) =>
        {
            if (Bot(e.Userid) && bots.TryGetValue(e.Userid!.Slot, out var s))
                s.DamageUntil = Time + 1.6f;
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerDeath>((e, i) =>
        {
            if (wasArmed && e.Attacker is { IsValid: true } a && a.IsBot && !a.HasBeenControlledByPlayerThisRound && e.Userid is { IsValid: true } v && v.TeamNum != a.TeamNum)
            {
                kills++;
                if (e.Headshot)
                    headKills++;
            }

            if (e.Userid is { IsValid: true } p)
                Forget(p.Slot);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventGrenadeThrown>((e, i) =>
        {
            if (!wasArmed || !Bot(e.Userid) || !bots.TryGetValue(e.Userid!.Slot, out var s))
                return HookResult.Continue;
            var k = Gear.Kind(e.Weapon);
            if (k == Nade.None)
                return HookResult.Continue;
            audit.Note(s.Pawn, k, Time, false);
            throws++;
            if (s.LastGear != k || Time - s.LastGearT > 1f)
                unpaired++;
            utility.Confirm(s.Team, k, s.LastPos, s.LastAngle, Time);
            s.LastGear = Nade.None;
            return HookResult.Continue;
        });
        RegisterEventHandler<EventWeaponFire>((e, i) =>
        {
            if (!wasArmed || !Bot(e.Userid) || !bots.TryGetValue(e.Userid!.Slot, out var s))
                return HookResult.Continue;
            var weapon = "weapon_" + e.Weapon.Replace("weapon_", "", StringComparison.Ordinal);
            if (!Gear.IsGun(weapon))
                return HookResult.Continue;
            shots++;
            if (s.ShotToken > 0)
                vetoLeaks++;
            if (s.Sight.Seen && shotsSeen.Add(e.Userid!.Slot))
                firstShots.Add(1000 * (Time - s.Sight.AcquiredAt));
            return HookResult.Continue;
        });
        AddCommand("fp_status", "Read-only private practice status", (p, c) =>
        {
            if (p == null)
                Report();
            else
                c.ReplyToCommand("[FairPractice] Read the private server console for status.");
        });
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        try
        {
            api = new PluginCapability<IBotControllerApi>("botcontroller:api").Get();
        }
        catch (Exception ex)
        {
            Server.PrintToConsole("[FairPractice] Missing botcontroller:api: " + ex.Message);
        }

        Server.PrintToConsole("[FairPractice] Loaded. Active ONLY for sv_lan=1, game_type 0, game_mode 1 and unpossessed bots. fp_status reports evidence.");
    }

    public override void Unload(bool hotReload) => ResetAll();
    void Report()
    {
        var a = firstShots.Order().ToArray();
        string pct(double f) => a.Length > 0 ? a[(int)Math.Ceiling(f * (a.Length - 1))].ToString("F0") : "n/a";
        var line = $"[FairPractice] round={rnd} private={PrivateCompetitive()} api={(api != null)} armed={wasArmed} anchors=[{string.Join(",", site.Anchors.Keys)}] brakes={brakes} gunshots={shots} shotsWhileVeto={vetoLeaks} botEnemyKills={kills} headKills={headKills} firstShotVisible_n={a.Length} firstShot_ms_min/p50/p95={pct(0)}/{pct(.5)}/{pct(.95)} maxObservedYawTick={highestTurn:F1} nativeThrows={throws} throwsWithoutRecentOwnedGear={unpaired} pairedProjectiles={audit.Pairs} unmatchedBotProjectile={audit.OrphanProjectiles} unmatchedThrowEvent={audit.OrphanEvents} pendingAudit={audit.Pending} unknownThrower={unknownThrower} emptySiteSamples={emptySite}/{siteSamples} takeoverResets={takes} apiFailures={missedApi}";
        Server.PrintToConsole(line);
    }

    void Forget(int slot)
    {
        if (!bots.Remove(slot, out var s))
            return;
        if (s.ShotToken > 0)
            api?.CancelUsercmdSuppression(slot, s.ShotToken);
        if (s.BrakeToken > 0)
            api?.CancelUsercmdMovement(slot, s.BrakeToken);
        shotsSeen.Remove(slot);
        site.Anchors.Remove(slot);
    }

    void ResetAll()
    {
        foreach (int slot in bots.Keys.ToArray())
            Forget(slot);
        site.Clear();
        utility.Clear();
        audit.Clear();
        unknownThrower = siteSamples = emptySite = 0;
        epoch++;
        lastPlant = -1;
        fire.Clear();
        shotsSeen.Clear();
        firstShots.Clear();
        nextSelect = 0;
        shots = headKills = kills = vetoLeaks = throws = unpaired = brakes = takes = missedApi = 0;
        highestTurn = 0;
        wasArmed = false;
    }

    void Mask(int slot, BotData s, ulong desired)
    {
        if (s.VetoMask == desired)
            return;
        if (s.ShotToken > 0)
        {
            if (!api!.CancelUsercmdSuppression(slot, s.ShotToken))
            {
                missedApi++;
                return;
            }

            s.ShotToken = 0;
        }

        s.VetoMask = 0;
        if (desired != 0)
        {
            s.ShotToken = api!.StartUsercmdSuppression(slot, desired);
            if (s.ShotToken <= 0)
            {
                missedApi++;
                return;
            }

            s.VetoMask = desired;
        }
    }

    void Brake(int slot, BotData s, bool brake, float t, (float f, float l) move)
    {
        if (brake && s.BrakeToken <= 0)
        {
            s.BrakeToken = api!.StartUsercmdMovement(slot, move.f, move.l);
            if (s.BrakeToken > 0)
            {
                s.BrakeSince = t;
                s.Fwd = move.f;
                s.Left = move.l;
                brakes++;
            }
            else
                missedApi++;
        }
        else if (brake && s.BrakeToken > 0 && (MathF.Abs(move.f - s.Fwd) > .015f || MathF.Abs(move.l - s.Left) > .015f))
        {
            if (api!.UpdateUsercmdMovement(slot, s.BrakeToken, move.f, move.l))
            {
                s.Fwd = move.f;
                s.Left = move.l;
            }
            else
                missedApi++;
        }
        else if (!brake && s.BrakeToken > 0)
        {
            if (api!.CancelUsercmdMovement(slot, s.BrakeToken))
                s.BrakeToken = 0;
            else
                missedApi++;
        }
    }

    void Tick()
    {
        if (api == null || !PrivateCompetitive())
        {
            if (wasArmed)
                ResetAll();
            return;
        }

        wasArmed = true;
        float t = Time;
        audit.Age(t);
        fire.RemoveAll(x => x.until < t);
        // Only same-team positions are exposed to a bot's planner. No enemy positions, voices,
        // defuse broadcasts or radar data ever enter its policy. Use the engine's visibility bit.
        var players = Utilities.GetPlayers().Where(p => Valid(p) && (p.TeamNum == 2 || p.TeamNum == 3)).ToArray();
        var mine = players.Where(Bot).OrderBy(p => p.Slot).ToArray();
        foreach (int s in bots.Keys.ToArray())
            if (!mine.Any(p => p.Slot == s))
                Forget(s);
        var byTeam = new Dictionary<int, List<Mate>>
        {
            {
                2,
                new()
            },
            {
                3,
                new()
            }
        };
        foreach (var p in players)
        {
            var paw = p.PlayerPawn.Value;
            if (paw?.AbsOrigin is not { } v)
                continue;
            byTeam[p.TeamNum].Add(new(p.Slot, Pos(v), Bot(p)));
            // Concealed enemy state is not a site signal. The T side only knows its own
            // carrier is in the plant zone. A short grace expires if the carrier leaves.
            if (p.TeamNum == 2 && lastPlant < 0 && paw.InBombZone && paw.WeaponServices?.MyWeapons.Any(h => h.Value is { IsValid: true, DesignerName: "weapon_c4" }) == true)
                site.Start(Pos(v), t, 1.25f, false);
        }

        if (t >= nextSelect)
        {
            site.SelectAnchors(t, byTeam[2]);
            nextSelect = t + .20f;
            if (site.Planted && site.Center is P3 point && byTeam[2].Any(x => x.Bot))
            {
                siteSamples++;
                if (!byTeam[2].Any(x => x.Pos.Dist2D(point) <= SiteSquad.Outer && MathF.Abs(x.Pos.Z - point.Z) <= SiteSquad.Vertical))
                    emptySite++;
            }
        }

        foreach (var p in mine)
        {
            var pawn = p.PlayerPawn.Value;
            var native = pawn?.Bot;
            if (native == null || pawn!.AbsOrigin is not { } pos)
            {
                Forget(p.Slot);
                continue;
            }

            int slot = p.Slot;
            uint id = p.PlayerPawn.Raw;
            if (!bots.TryGetValue(slot, out var s) || s.Pawn != id)
            {
                Forget(slot);
                bots[slot] = s = new()
                {
                    Pawn = id
                };
            }

            if (api.IsLocked(slot, LockKind.All) || api.IsLocked(slot, LockKind.Aim) || api.IsReplaying(slot))
            {
                Forget(slot);
                continue;
            }

            var own = Pos(pos);
            float yaw = pawn.EyeAngles.Y;
            s.Team = p.TeamNum;
            s.LastPos = own;
            s.LastAngle = yaw;
            var(w, owned, active) = Weapon(pawn);
            var k = Gear.Kind(w);
            bool see = native.IsEnemyVisible && pawn.BlindUntilTime <= t;
            uint target = see ? native.Enemy.Raw : 0;
            if (target == uint.MaxValue)
                target = 0;
            float previousAcquire = s.Sight.AcquiredAt;
            bool veto = s.Sight.ShouldBlock(t, yaw, pawn.EyeAngles.X, see, target, Random.Shared.NextSingle(), Random.Shared.NextSingle());
            if (!see || s.Sight.AcquiredAt != previousAcquire)
                shotsSeen.Remove(slot);
            highestTurn = Math.Max(highestTurn, s.Sight.LastTurn);
            bool hazard = s.DamageUntil > t || fire.Any(f => MathF.Abs(f.pos.Z - own.Z) < 110 && f.pos.Dist2D(own) < 260) || pawn.MoveType == MoveType_t.MOVETYPE_LADDER || pawn.GroundEntity is not { IsValid: true };
            ulong buttons = 0;
            if (owned && Gear.IsGun(w) && veto)
            {
                buttons = (ulong)PlayerButtons.Attack;
                if (Gear.HasAlternateFire(w))
                    buttons |= (ulong)PlayerButtons.Attack2;
            }

            if (!owned && k != Nade.None)
                buttons = (ulong)(PlayerButtons.Attack | PlayerButtons.Attack2);
            if (owned && k != Nade.None && active != null)
            {
                s.LastGear = k;
                s.LastGearT = t;
                var g = active.As<CBaseCSGrenade>();
                bool primed = g.PinPulled || g.ThrowTime > 0;
                if (utility.Veto(s.Team, slot, own, yaw, k, owned, primed, t, byTeam[s.Team]))
                    buttons = (ulong)(PlayerButtons.Attack | PlayerButtons.Attack2);
            }

            Mask(slot, s, buttons);
            if (s.Team == 2 && site.SaveFootstep(slot, own) && !hazard)
            {
                s.Foot = own;
                s.FootAt = t;
            }

            // Seeing a CT is NOT a release condition: an anchor may shoot, strafe, back
            // off or use real utility on site without following a chase out of the site.
            bool brake = p.TeamNum == 2 && site.Brake(slot, own, Pos(pawn.AbsVelocity), hazard || w == "weapon_c4" || t < s.RoamUntil, s.BrakeToken > 0);
            var move = SiteSquad.WalkBack(own, s.Foot, t - s.FootAt, yaw);
            // If standing still rather than backtracking, allow a short native path probe
            // while still inside the outer buffer. Damage, floor changes and C4 escape
            // always release immediately; no view, shooting or equipment lock is used.
            if (brake && move == (0, 0) && s.BrakeToken > 0 && t - s.BrakeSince > 1.6f && site.Center is P3 cc && own.Dist2D(cc) < SiteSquad.Edge + 25)
            {
                brake = false;
                s.RoamUntil = t + .045f;
            }

            Brake(slot, s, brake, t, move);
        }
    }
}
