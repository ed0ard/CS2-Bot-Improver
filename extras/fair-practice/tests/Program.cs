using FairPractice;

var passed = 0;
void Check(bool b, string m)
{
    if (!b)
        throw new Exception(m);
    Console.WriteLine("PASS " + m);
    passed++;
}

float First(float hz, float target, float pitch = 0)
{
    var g = new SightGate();
    float dt = 1 / hz;
    g.ShouldBlock(0, 0, 0, false, 0, .5f, .5f);
    for (int i = 1; i <= 2 * hz; i++)
    {
        float t = i * dt;
        if (!g.ShouldBlock(t, target, pitch, true, 5, .5f, .5f))
            return t;
    }

    return 99;
}

var timings = new List<string>();
foreach (int hz in new[]
{
    32,
    64,
    128
}

)
{
    float a = First(hz, 90);
    float b = First(hz, 0);
    float diag = First(hz, 70, 56.56f);
    timings.Add($"{hz}Hz: centered={b * 1000:F0}ms 90deg={a * 1000:F0}ms diagonal={diag * 1000:F0}ms");
    Check(a >= .40 && a < 1.1, $"90deg no immediate shot / can eventually fire at {hz}Hz");
    Check(b >= .27 && b < .32, $"already centered still waits at {hz}Hz");
    Check(Math.Abs(a - diag) < .1, $"diagonal cannot bypass combined angular cap at {hz}Hz");
}

var g = new SightGate();
for (int i = 0; i < 80; i++)
    CheckNoOutput(g.ShouldBlock(i / 64f, 60, 0, false, 0, .5f, .5f));
Check(true, "no native visual evidence: no shot despite 80 ticks of looking");
void CheckNoOutput(bool b)
{
    if (!b)
        throw new Exception("visibility bypass");
}

float t0 = 2;
for (int i = 0; i < 60; i++)
    g.ShouldBlock(t0 + i / 64f, 60, 0, true, 7, .4f, .6f);
Check(!g.ShouldBlock(2.95f, 60, 0, true, 7, .5f, .5f), "unoccluded stable native target can fire");
Check(g.ShouldBlock(2.96f, 60, 0, true, 9, 0, 0), "visible target switch resets reaction");
Check(g.ShouldBlock(2.98f, 60, 0, false, 0, 0, 0) && g.ShouldBlock(3, 60, 0, true, 9, .5f, .5f), "losing and regaining sight reacquires");
Check(g.ShouldBlock(3.01f, float.NaN, 0, true, 9, 0, 0), "non-finite angle fails closed");
Check(MathF.Abs(Ang.Delta(-179, 179) - 2) < .01, "yaw wraps across 180 degrees");
var u = new Random(42);
float[] samples = Enumerable.Range(0, 10000).Select(_ => SightGate.Reaction(u.NextSingle(), u.NextSingle())).Order().ToArray();
Check(samples[0] >= .2 && samples[^1] <= .34 && samples[1000] < .24 && samples[9000] > .3, "10k seeded encounter latencies bounded and dispersed");
var q = new SiteSquad();
P3 c = new(0, 0, 0);
var team = new[]
{
    new Mate(1, new(-130, 0, 0)),
    new Mate(2, new(160, 0, 0)),
    new Mate(3, new(180, 30, 0)),
    new Mate(4, new(15, 0, 240)),
    new Mate(5, new(0, 0, 0), false)
};
q.Start(c, 0, 40, true);
q.SelectAnchors(0, team);
Check(q.Anchors.Count == 2 && q.Anchors.ContainsKey(1) && !q.Anchors.ContainsKey(4) && !q.Anchors.ContainsKey(5), "two separated human-free same-floor anchors");
int first = q.Anchors.Keys.First(), other = team.First(m => !q.Anchors.ContainsKey(m.Slot) && m.Bot && m.Pos.Z == 0).Slot;
Check(q.Brake(first, new(-290, 0, 0), new(-160, 0, 0), false, false), "outgoing anchor held at site");
Check(!q.Brake(first, new(-290, 0, 0), new(160, 0, 0), false, false), "inward reposition permitted");
Check(!q.Brake(first, new(-290, 0, 0), new(-160, 0, 0), true, true), "combat/fire/hazard releases hold");
Check(!q.Brake(other, new(-290, 0, 0), new(-160, 0, 0), false, false), "support free to rotate");
var surviving = team.Where(m => m.Slot != first).ToArray();
q.SelectAnchors(1, surviving);
Check(!q.Anchors.ContainsKey(first), "dead anchor replaced only by living teammate");
q.SelectAnchors(31, team);
Check(q.Center == null && !q.Brake(first, c, new(-99, 0, 0), false, true), "near expiry: release for native escape");
q.Start(c, 0, 1.25f, false);
q.SelectAnchors(1.26f, team);
Check(q.Center == null, "carrier left zone before plant: no stale site");
q.Start(c, 0, 40, true);
q.Start(new(500, 0, 0), 1, 1, false);
Check(q.Center == c && q.Planted, "carrier cannot override actual plant");
q.Clear();
q.Start(c, 0, 40, true);
q.SelectAnchors(0, new[] { new Mate(1, c), new Mate(2, new(10, 0, 0)), new Mate(3, new(20, 0, 0)) });
Check(q.Anchors.Count == 1, "no duplicate stacked anchor when a second spot unavailable");
var ut = new UtilityTeam();
var mates = new[]
{
    new Mate(2, new(60, 0, 0)),
    new Mate(1, c)
};
Check(ut.Veto(2, 1, c, 0, Nade.HE, true, false, 0, mates), "mate in forward corridor: withhold HE before pin");
Check(!ut.Veto(2, 1, c, 180, Nade.HE, true, false, 0, mates), "teammate behind is no veto");
Check(!ut.Veto(2, 1, c, 0, Nade.HE, true, true, 0, mates), "pin already pulled: never cancel or synthesize release");
Check(!ut.Veto(2, 1, c, 0, Nade.Smoke, true, false, 0, mates), "safe teammate smoke isn't treated as damage");
ut.Confirm(2, Nade.Smoke, c, 15, 1);
Check(ut.Veto(2, 1, c, 20, Nade.Smoke, true, false, 3, mates), "same team duplicate smoke nearby deferred");
Check(!ut.Veto(3, 3, c, 20, Nade.Smoke, true, false, 3, mates) && !ut.Veto(2, 1, c, 80, Nade.Smoke, true, false, 3, mates), "enemy or different-direction throws don't suppress");
Check(!ut.Veto(2, 1, c, 20, Nade.Smoke, true, false, 4.51f, mates), "utility cooldown expires");
ut.Clear();
Check(!ut.Veto(2, 1, c, 20, Nade.Smoke, true, false, 1, mates), "round reset clears utility cooldown");
Check(Gear.Kind("weapon_incgrenade") == Nade.Fire && Gear.Kind("flashbang") == Nade.Flash && !Gear.IsGun("weapon_smokegrenade") && !Gear.IsGun("weapon_c4") && Gear.IsGun("weapon_ak47"), "fire gate excludes C4, knives and grenade release");
Check(Gear.HasAlternateFire("weapon_revolver") && !Gear.HasAlternateFire("weapon_awp"), "secondary shot is gated without blocking a scoped rifle’s zoom");
Check(ut.Veto(2, 1, c, 90, Nade.HE, false, false, 3, mates), "no owned utility: never permit starting a throw");
var intent = new UtilityTeam();
var none = Array.Empty<Mate>();
Check(!intent.Veto(2, 1, c, 0, Nade.Smoke, true, false, 0, none) && intent.Veto(2, 2, c, 2, Nade.Smoke, true, false, .02f, none), "same-frame equipped smoke intent has one leader, not two");
Check(!intent.Veto(2, 2, c, 2, Nade.Smoke, true, true, .03f, none), "already primed second grenade never suppressed");
Check(!intent.Veto(2, 2, c, 2, Nade.Smoke, true, false, .67f, none), "abandoned intent expires even without a throw event");
Check(!intent.Veto(2, 3, c, 92, Nade.Smoke, true, false, .7f, none), "independent angle can use utility in parallel");
var audit = new ThrowAudit();
audit.Note(1, Nade.HE, 0, false);
audit.Note(1, Nade.HE, .04f, true);
Check(audit.Pairs == 1 && audit.Pending == 0, "native event before physical projectile pairs one-to-one");
audit.Note(1, Nade.Flash, 1, true);
audit.Note(1, Nade.Flash, 1.06f, false);
Check(audit.Pairs == 2 && audit.Pending == 0, "projectile arriving first also pairs");
audit.Note(1, Nade.Smoke, 2, true);
audit.Note(1, Nade.Smoke, 2.02f, true);
audit.Note(1, Nade.Smoke, 2.03f, false);
audit.Age(3);
Check(audit.Pairs == 3 && audit.OrphanProjectiles == 1, "two projectiles for one throw flag one unmatched projectile");
audit.Note(3, Nade.HE, 4, true);
audit.Note(4, Nade.HE, 4, false);
audit.Age(5);
Check(audit.OrphanProjectiles == 2 && audit.OrphanEvents == 1, "different owner/pawn cannot pair or duplicate an event");
audit.Clear();
Check(audit.Pairs == 0 && audit.Pending == 0 && audit.OrphanProjectiles == 0, "new round isolates audit");
var guard = new SiteSquad();
guard.Start(c, 0, 50, true);
float px = 210, vel = 225, dt = 1f / 64, furthest = px;
P3? crumb = null;
float footT = -99;
bool held = false;
guard.SelectAnchors(0, new[] { new Mate(1, new(px, 0, 0)), new Mate(2, new(-140, 0, 0)), new Mate(3, new(10, 0, 0)), new Mate(4, new(100, 0, 0)) });
// Use the right-side latched slot chosen by the policy, not merely membership at index 1.
int east = guard.Anchors.Keys.First(x => guard.Anchors[x].X > 150);
for (int i = 0; i < 64 * 30; i++)
{
    float now = i * dt;
    var here = new P3(px, 0, 0);
    if (guard.SaveFootstep(east, here))
    {
        crumb = here;
        footT = now;
    }

    held = guard.Brake(east, here, new(vel, 0, 0), false, held);
    var cmd = SiteSquad.WalkBack(here, crumb, now - footT, 0);
    vel = held ? 225 * cmd.f : 225;
    px += vel * dt;
    furthest = Math.Max(furthest, px);
}

Console.WriteLine("max attempted-chase radius=" + furthest);
Check(furthest < SiteSquad.Edge + 12, "30s persistent outward chase stays inside site (simulated 64Hz, no walls)");
Check(SiteSquad.WalkBack(c, new P3(200, 0, 0), 0, 0) == (0, 0) && SiteSquad.WalkBack(c, new P3(20, 0, 30), 0, 0) == (0, 0), "no straight-line return from distant or different-floor position");
Check(SiteSquad.WalkBack(c, new P3(20, 0, 0), 3, 0) == (0, 0) && SiteSquad.WalkBack(c, new P3(20, 0, 0), .2f, 0).f > 0, "only a recent actually visited footstep is eligible for backtracking");
Console.WriteLine("site chase max distance=" + furthest.ToString("F1") + " (simulation units; guard edge 270)");
Console.WriteLine("policy assertions=" + passed);
Console.WriteLine(string.Join(Environment.NewLine, timings));
Console.WriteLine($"10k sampled delay ms: min={samples[0] * 1000:F1} p50={samples[5000] * 1000:F1} p95={samples[9500] * 1000:F1} max={samples[^1] * 1000:F1}");
