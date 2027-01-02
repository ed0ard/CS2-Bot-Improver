using System.Numerics;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsVector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace BotPreaim;

internal sealed class TravelMemory(uint pawn)
{
    private static readonly TraceOptions Sight = new() { InteractsWith = Contents.Solid | Contents.Window };
    private readonly (int Id, float Time)[] recent = new (int, float)[64];
    private readonly CsVector traceStart = new();
    private readonly CsVector traceEnd = new();
    private int stored;
    private int next;
    private float nextGlance;
    internal uint Pawn { get; } = pawn;

    private void Remember(int id, float now)
    {
        recent[next] = (id, now);
        next = (next + 1) % recent.Length;
        stored = Math.Min(stored + 1, recent.Length);
    }

    private bool Checked(int id, float now)
    {
        for (int i = 0; i < stored; i++)
        {
            if (recent[i].Id == id && now - recent[i].Time <= 10)
                return true;
        }
        return false;
    }

    internal int TryGlance(RouteBook book, Route route, float progress, Vector3 feet, CCSPlayerPawn player,
        CCSBot bot, NativeLook look, float now, float elapsed, int difficulty)
    {
        if (now < nextGlance || look.Busy(bot))
            return -1;

        var eye = feet + new Vector3(0, 0, player.ViewOffset.Z);
        var forward = (Vector3)bot.ViewForward;
        // Reserve the most recent openings in each group. A long lane can have
        // many more measured positions than cover points.
        Span<int> cover = stackalloc int[16];
        Span<int> observed = stackalloc int[16];
        int coverCount = 0, observedCount = 0;
        foreach (var opening in route.Openings)
        {
            if (opening.Distance > progress + 50)
                break;
            int id = opening.Spot;
            var spot = book.Spots[id];
            float earliest = player.TeamNum == 2 ? spot.CtTime : spot.TerroristTime;
            if (earliest > elapsed || Checked(id, now))
                continue;

            var offset = spot.Position - eye;
            float distance = offset.Length();
            if (distance < 48 || Vector2.Dot(route.Direction, new Vector2(offset.X, offset.Y)) < -0.35f * distance)
                continue;

            if (id < book.CoverCount)
                cover[coverCount++ % cover.Length] = id;
            else
                observed[observedCount++ % observed.Length] = id;
        }

        // Test only a bounded sample. A point already in plain view does not
        // need another turn. An occluded opening can be anticipated as it nears.
        var candidates = coverCount > 0 ? cover : observed;
        int count = Math.Min(candidates.Length, coverCount > 0 ? coverCount : observedCount);
        for (int attempt = 0; count > 0 && attempt < 4; attempt++)
        {
            int choice = Random.Shared.Next(count);
            int id = candidates[choice];
            candidates[choice] = candidates[--count];
            var target = book.Spots[id].Position;
            if (Vector3.Dot(forward, Vector3.Normalize(target - eye)) > 0.7071f)
            {
                (traceStart.X, traceStart.Y, traceStart.Z) = (eye.X, eye.Y, eye.Z);
                (traceEnd.X, traceEnd.Y, traceEnd.Z) = (target.X, target.Y, target.Z);
                var trace = Trace.TraceEndShape(traceStart, traceEnd, player, Sight);
                if (!trace.IsAllSolid && trace.Fraction >= 0.999f)
                {
                    Remember(id, now);
                    continue;
                }
            }

            if (!look.Request(bot, target))
                return -1;
            Remember(id, now);
            // Use the public difficulty tier so a profile layout change cannot
            // turn a harmless glance into an unsafe profile pointer read.
            float lack = (3 - Math.Clamp(difficulty, 0, 3)) * 0.2f;
            nextGlance = now + 0.3f + (10 + 20 * Random.Shared.NextSingle()) * lack * lack * lack * lack;
            return id;
        }
        return -1;
    }
}
