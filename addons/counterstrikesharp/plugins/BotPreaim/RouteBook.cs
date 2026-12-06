using System.IO.Compression;
using System.Numerics;
using System.Text.Json;

namespace BotPreaim;

internal readonly record struct Spot(Vector3 Position, float TerroristTime, float CtTime);
internal readonly record struct Opening(float Distance, int Spot);
internal sealed record Route(Vector3 Start, Vector3 Delta, float Length, Vector2 Direction, Opening[] Openings);

internal sealed class RouteBook
{
    private const float Radius = 72;
    private readonly Dictionary<(int X, int Y), List<Route>> cells = new();
    internal Spot[] Spots { get; }
    internal int CoverCount { get; }
    internal int RouteCount { get; }

    internal RouteBook(string path, string map)
    {
        using var stream = File.OpenRead(path);
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var json = JsonDocument.Parse(gzip);
        var root = json.RootElement;
        if (root.GetProperty("version").GetInt32() != 1 || root.GetProperty("map").GetString() != map)
            throw new InvalidDataException("Unexpected route format or map");

        CoverCount = root.GetProperty("coverCount").GetInt32();
        var spots = root.GetProperty("spots");
        Spots = new Spot[spots.GetArrayLength()];
        if (Spots.Length == 0 || CoverCount < 0 || CoverCount > Spots.Length)
            throw new InvalidDataException("Invalid cover point count");

        int index = 0;
        foreach (var row in spots.EnumerateArray())
        {
            var spot = new Spot(Point(row, 0), row[3].GetSingle(), row[4].GetSingle());
            if (spot.TerroristTime < 0 || spot.CtTime < 0 || !float.IsFinite(spot.TerroristTime + spot.CtTime))
                throw new InvalidDataException("Invalid arrival time");
            Spots[index++] = spot;
        }

        foreach (var row in root.GetProperty("routes").EnumerateArray())
        {
            var start = Point(row, 0);
            var end = Point(row, 3);
            var delta = end - start;
            var flat = new Vector2(delta.X, delta.Y);
            float length = delta.Length();
            if (flat.LengthSquared() < 1 || length > 4096)
                throw new InvalidDataException("Invalid travel segment");

            var entries = row[6];
            var openings = new Opening[entries.GetArrayLength()];
            if (openings.Length == 0)
                throw new InvalidDataException("Route has no openings");
            float previous = 0;
            int i = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                var opening = new Opening(entry[0].GetSingle(), entry[1].GetInt32());
                if ((uint)opening.Spot >= Spots.Length || opening.Distance < previous || opening.Distance > length + 0.1f)
                    throw new InvalidDataException("Invalid opening order or point index");
                openings[i++] = opening;
                previous = opening.Distance;
            }

            var route = new Route(start, delta, length, Vector2.Normalize(flat), openings);
            for (int x = Cell(Math.Min(start.X, end.X) - Radius); x <= Cell(Math.Max(start.X, end.X) + Radius); x++)
            for (int y = Cell(Math.Min(start.Y, end.Y) - Radius); y <= Cell(Math.Max(start.Y, end.Y) + Radius); y++)
            {
                if (!cells.TryGetValue((x, y), out var routes))
                    cells[(x, y)] = routes = new List<Route>();
                routes.Add(route);
            }
            RouteCount++;
        }
        if (RouteCount == 0)
            throw new InvalidDataException("Empty route book");
    }

    private static int Cell(float coordinate) => (int)MathF.Floor(coordinate / 128);

    private static Vector3 Point(JsonElement row, int offset)
    {
        var position = new Vector3(row[offset].GetSingle(), row[offset + 1].GetSingle(), row[offset + 2].GetSingle());
        if (!(position.LengthSquared() < 100_000f * 100_000f))
            throw new InvalidDataException("Invalid map coordinate");
        return position;
    }

    // Match motion, not view yaw: the bot may already be looking to one side.
    // The vertical test keeps the two floors of a site from sharing a route.
    internal Route? Match(Vector3 feet, Vector2 heading, out float progress)
    {
        progress = 0;
        if (!cells.TryGetValue((Cell(feet.X), Cell(feet.Y)), out var nearby))
            return null;

        Route? best = null;
        float bestScore = float.MaxValue;
        foreach (var route in nearby)
        {
            float alignment = Vector2.Dot(heading, route.Direction);
            if (alignment < 0.7f)
                continue;
            var offset = feet - route.Start;
            float along = offset.X * route.Direction.X + offset.Y * route.Direction.Y;
            float flatLength = route.Delta.X * route.Direction.X + route.Delta.Y * route.Direction.Y;
            if (along < -32 || along > flatLength + 12)
                continue;

            float fraction = Math.Clamp(along / flatLength, 0, 1);
            var error = offset - fraction * route.Delta;
            if (Math.Abs(error.Z) > 24 || error.LengthSquared() > Radius * Radius)
                continue;

            float score = error.LengthSquared() + 4096 * (1 - alignment);
            if (score < bestScore)
            {
                best = route;
                bestScore = score;
                progress = fraction * route.Length;
            }
        }
        return best;
    }
}
