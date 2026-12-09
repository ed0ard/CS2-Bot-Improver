// SPDX-License-Identifier: MIT. Decisions for private CS2 NPCs. No target coordinates.
namespace FairPractice;
public readonly record struct P3(float X, float Y, float Z)
{
    public float Dist2D(P3 b) => MathF.Sqrt((X - b.X) * (X - b.X) + (Y - b.Y) * (Y - b.Y));
    public static float Outward(P3 p, P3 origin, P3 velocity)
    {
        var d = p.Dist2D(origin);
        return d < 1 ? 0 : ((p.X - origin.X) * velocity.X + (p.Y - origin.Y) * velocity.Y) / d;
    }
}

public readonly record struct Mate(int Slot, P3 Pos, bool Bot = true);
public static class Ang
{
    public static float Delta(float to, float from) => ((to - from + 540) % 360 + 360) % 360 - 180;
}

public sealed class SightGate
{
    public const float LimitDegPerSec = 225, AccelDegPerSec2 = 1100, AimTolerance = 4.0f;
    float last = -1, yaw, pitch, yawV, pitchV, prevEye;
    uint lastId;
    bool seen;
    public float AcquiredAt { get; private set; }
    public float ReadyAt { get; private set; }
    public float LastTurn { get; private set; }
    public bool Seen => seen;

    // Triangular encounter-time jitter. Never computes an aim point or writes a view angle.
    public static float Reaction(float a, float b) => 0.20f + 0.14f * (Math.Clamp(a, 0, 1) + Math.Clamp(b, 0, 1)) / 2f;
    // Only local view + opaque visible target ID are provided, never hidden enemies.
    public bool ShouldBlock(float t, float eyeYaw, float eyePitch, bool visible, uint id, float randomA, float randomB)
    {
        if (!float.IsFinite(t) || !float.IsFinite(eyeYaw) || !float.IsFinite(eyePitch))
        {
            last = -1;
            seen = false;
            return true;
        }

        if (last < 0 || t < last || t - last > 0.2f)
        {
            last = t;
            yaw = eyeYaw;
            pitch = eyePitch;
            prevEye = eyeYaw;
            yawV = pitchV = 0;
            seen = false;
            lastId = 0;
        }

        float dt = Math.Clamp(t - last, 0, 0.05f);
        last = t;
        LastTurn = MathF.Abs(Ang.Delta(eyeYaw, prevEye));
        prevEye = eyeYaw;
        float dy = Ang.Delta(eyeYaw, yaw), dp = eyePitch - pitch;
        // Use a 2-D velocity/acceleration envelope. Independent horizontal and vertical
        // caps would accidentally permit sqrt(2) times the advertised diagonal speed.
        float mag = MathF.Sqrt(dy * dy + dp * dp);
        float speed = Math.Min(LimitDegPerSec, MathF.Sqrt(2 * AccelDegPerSec2 * mag));
        float vy = mag > 1e-5f ? speed * dy / mag : 0, vp = mag > 1e-5f ? speed * dp / mag : 0;
        float ey = vy - yawV, ep = vp - pitchV, dv = MathF.Sqrt(ey * ey + ep * ep);
        float gain = dv > 1e-5f ? MathF.Min(1, AccelDegPerSec2 * dt / dv) : 1;
        yawV += ey * gain;
        pitchV += ep * gain;
        // The virtual camera is not networked or written to a pawn. A pass through the
        // target at high speed must settle before firing, rather than snapping velocity.
        yaw += yawV * dt;
        pitch += pitchV * dt;
        // Never request a shot. With no native visual contact even native wall-spam is vetoed.
        if (!visible || id == 0)
        {
            seen = false;
            lastId = 0;
            return true;
        }

        if (!seen || id != lastId)
        {
            seen = true;
            lastId = id;
            AcquiredAt = t;
            ReadyAt = t + Reaction(randomA, randomB);
        }

        dy = Ang.Delta(eyeYaw, yaw);
        dp = eyePitch - pitch;
        return t < ReadyAt || dy * dy + dp * dp > AimTolerance * AimTolerance || yawV * yawV + pitchV * pitchV > 155f * 155f;
    }
}

public sealed class SiteSquad
{
    public const float Select = 345, Outer = 430, Edge = 270, Vertical = 115, Spread = 115, Escape = 9;
    public P3? Center { get; private set; }
    public bool Planted { get; private set; }
    public float Expires { get; private set; }
    public Dictionary<int, P3> Anchors { get; } = new();

    public void Clear()
    {
        Center = null;
        Planted = false;
        Expires = 0;
        Anchors.Clear();
    }

    public void Start(P3 plant, float t, float seconds, bool planted)
    {
        if (!planted && Planted)
            return;
        if (Center is null || plant.Dist2D(Center.Value) > 200 || MathF.Abs(plant.Z - Center.Value.Z) > Vertical)
            Anchors.Clear();
        Center = plant;
        Planted = planted;
        Expires = t + Math.Max(0, seconds);
    }

    static bool SameFloor(P3 a, P3 b) => MathF.Abs(a.Z - b.Z) <= Vertical;
    public void SelectAnchors(float now, IReadOnlyList<Mate> team)
    {
        if (Center is not P3 c)
            return;
        if (now >= (Planted ? Expires - Escape : Expires))
        {
            Clear();
            return;
        }

        var valid = team.Where(p => p.Bot && SameFloor(p.Pos, c) && p.Pos.Dist2D(c) <= Outer).ToDictionary(p => p.Slot);
        foreach (int slot in Anchors.Keys.ToArray())
            if (!valid.ContainsKey(slot))
                Anchors.Remove(slot);
        int wanted = Math.Min(2, (team.Count + 1) / 2);
        while (Anchors.Count > wanted)
            Anchors.Remove(Anchors.Keys.Last());
        while (Anchors.Count < wanted)
        {
            var candidates = valid.Values.Where(p => !Anchors.ContainsKey(p.Slot) && p.Pos.Dist2D(c) <= Select);
            if (Anchors.Count > 0)
                candidates = candidates.Where(p => Anchors.Values.All(a => a.Dist2D(p.Pos) >= Spread));
            var order = candidates.OrderBy(p => Anchors.Count == 0 ? p.Pos.Dist2D(c) : -Anchors.Values.Min(a => a.Dist2D(p.Pos))).ThenBy(p => p.Slot).ToArray();
            if (order.Length == 0)
                break;
            Anchors.Add(order[0].Slot, order[0].Pos);
        }
    }

    public bool SaveFootstep(int slot, P3 p) => Center is P3 c && Anchors.TryGetValue(slot, out var a) && SameFloor(p, c) && p.Dist2D(c) < Edge - 10 && p.Dist2D(a) < 120;
    // At the edge, back up only along a SHORT, RECENT, same-floor step already taken
    // by this bot. Otherwise brake. This is not a straight-line path to the planted C4.
    public static (float f, float l) WalkBack(P3 here, P3? crumb, float age, float yaw)
    {
        if (crumb is not P3 q || age < 0 || age > 2f || MathF.Abs(q.Z - here.Z) > 20)
            return (0, 0);
        float d = q.Dist2D(here);
        if (d < 8 || d > 72)
            return (0, 0);
        float dx = (q.X - here.X) / d, dy = (q.Y - here.Y) / d, a = yaw * MathF.PI / 180;
        return (.38f * (dx * MathF.Cos(a) + dy * MathF.Sin(a)), .38f * (-dx * MathF.Sin(a) + dy * MathF.Cos(a)));
    }

    // Only brakes an outbound native walking decision. It never teleports, commands an
    // unseen angle, or draws a straight line through a wall. Non-anchors follow native nav.
    public bool Brake(int slot, P3 p, P3 v, bool danger, bool wasBraking)
    {
        if (danger || Center is not P3 c || !Anchors.TryGetValue(slot, out P3 a) || !SameFloor(p, c))
            return false;
        float d = p.Dist2D(c), travel = p.Dist2D(a), radial = P3.Outward(p, c, v), away = P3.Outward(p, a, v);
        if (d > Outer)
            return false;
        return (d >= Edge && radial > 12) || (d >= 125 && travel >= 130 && away > 12 && radial > 0) || (wasBraking && (d >= Edge - 5 || (d >= 125 && travel >= 125 && radial >= -5)));
    }
}

public enum Nade
{
    None,
    Smoke,
    Flash,
    HE,
    Fire,
    Decoy
}

public static class Gear
{
    public static Nade Kind(string w) => w.Replace("weapon_", "", StringComparison.Ordinal).ToLowerInvariant() switch
    {
        "smokegrenade" => Nade.Smoke,
        "flashbang" => Nade.Flash,
        "hegrenade" => Nade.HE,
        "molotov" or "incgrenade" => Nade.Fire,
        "decoy" => Nade.Decoy,
        _ => Nade.None
    };
    // Scope and mode switches should remain native. Only this sidearm fires on secondary.
    public static bool HasAlternateFire(string name) => name == "weapon_revolver";
    public static bool IsGun(string s) => s.StartsWith("weapon_", StringComparison.Ordinal) && Kind(s) == Nade.None && !s.Contains("knife", StringComparison.Ordinal) && s is not "weapon_bayonet" and not "weapon_c4" and not "weapon_healthshot" and not "weapon_shield";
}

public sealed class UtilityTeam
{
    readonly List<(int team, Nade kind, P3 from, float heading, float t)> throws = new();
    readonly List<(int team, int slot, Nade kind, P3 from, float heading, float at)> reservations = new();
    readonly Dictionary<(int team, int slot), float> lastBid = new();
    public void Clear()
    {
        throws.Clear();
        reservations.Clear();
        lastBid.Clear();
    }

    public void Confirm(int team, Nade kind, P3 from, float heading, float t)
    {
        if (kind == Nade.None)
            return;
        throws.RemoveAll(x => t - x.t > 4 || x.t > t);
        throws.Add((team, kind, from, heading, t));
    }

    // A veto before the engine pulls the pin, never an instruction to throw.
    // No real owned grenade, no action. Once primed let engine finish its physical throw.
    public bool Veto(int team, int slot, P3 own, float yaw, Nade kind, bool inInventory, bool primed, float t, IReadOnlyList<Mate> friends)
    {
        if (kind == Nade.None)
            return false;
        if (!inInventory)
            return true;
        if (primed)
            return false;
        float rad = yaw * MathF.PI / 180f, dx = MathF.Cos(rad), dy = MathF.Sin(rad);
        bool unsafeFriend = kind != Nade.Smoke && kind != Nade.Decoy && friends.Any(f =>
        {
            float x = f.Pos.X - own.X, y = f.Pos.Y - own.Y, along = x * dx + y * dy, side = MathF.Abs(x * dy - y * dx);
            return f.Slot != slot && MathF.Abs(f.Pos.Z - own.Z) < 76 && along >= 0 && along < 140 && side < 36 + along * .20f;
        });
        if (unsafeFriend)
            return true;
        float delay = kind == Nade.Smoke ? 3.5f : kind == Nade.Fire ? 2f : 0.7f;
        if (throws.Any(x => x.team == team && x.kind == kind && t >= x.t && t - x.t < delay && x.from.Dist2D(own) < 125 && MathF.Abs(x.from.Z - own.Z) < 76 && MathF.Abs(Ang.Delta(yaw, x.heading)) < 25))
            return true;
        reservations.RemoveAll(x => x.at > t || t - x.at >= .65f);
        bool overlaps(int qteam, Nade qkind, P3 qfrom, float qheading) => qteam == team && qkind == kind && qfrom.Dist2D(own) < 125 && MathF.Abs(qfrom.Z - own.Z) < 76 && MathF.Abs(Ang.Delta(qheading, yaw)) < 25;
        if (reservations.Any(x => x.slot != slot && overlaps(x.team, x.kind, x.from, x.heading)))
            return true;
        var key = (team, slot);
        if (!reservations.Any(x => x.team == team && x.slot == slot) && (!lastBid.TryGetValue(key, out var prev) || t - prev >= 2.5f || t < prev))
        {
            reservations.Add((team, slot, kind, own, yaw, t));
            lastBid[key] = t;
        }

        return false;
    }
}

public sealed class ThrowAudit
{
    record Obs(uint Pawn, Nade Kind, float When);
    readonly List<Obs> ev = new(), obj = new();
    public int Pairs { get; private set; }
    public int OrphanProjectiles { get; private set; }
    public int OrphanEvents { get; private set; }
    public int Pending => obj.Count + ev.Count;

    public void Clear()
    {
        ev.Clear();
        obj.Clear();
        Pairs = OrphanProjectiles = OrphanEvents = 0;
    }

    public void Age(float t)
    {
        OrphanProjectiles += obj.RemoveAll(x => t - x.When > .9f);
        OrphanEvents += ev.RemoveAll(x => t - x.When > .9f);
    }

    public void Note(uint pawn, Nade k, float t, bool projectile)
    {
        if (pawn == 0 || pawn == uint.MaxValue || k == Nade.None)
            return;
        Age(t);
        var match = projectile ? ev : obj;
        var own = projectile ? obj : ev;
        int i = match.FindIndex(x => x.Pawn == pawn && x.Kind == k && MathF.Abs(t - x.When) <= .65f);
        if (i >= 0)
        {
            match.RemoveAt(i);
            Pairs++;
        }
        else
            own.Add(new(pawn, k, t));
    }

    public static Nade ProjectileKind(string name) => name switch
    {
        "smokegrenade_projectile" => Nade.Smoke,
        "flashbang_projectile" => Nade.Flash,
        "hegrenade_projectile" => Nade.HE,
        "molotov_projectile" or "incgrenade_projectile" => Nade.Fire,
        "decoy_projectile" => Nade.Decoy,
        _ => Nade.None
    };
}
