using System.Net;
using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging;

namespace BotPreaim;

[MinimumApiVersion(380)]
public sealed class BotPreaimPlugin : BasePlugin
{
    public override string ModuleName => "Bot Preaim";
    public override string ModuleAuthor => "unicbm";
    public override string ModuleVersion => "1.0.0";
    public override string ModuleDescription => "Brief native glances at openings along a bot's route";

    private readonly Dictionary<int, TravelMemory> memories = new();
    private NativeLook? look;
    private RouteBook? book;
    private CCSGameRules? rules;
    private bool enabled = true;
    private string map = "";
    private string state = "waiting for a map";
    private int matched, cover, observed;

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnMapStart>(LoadMap);
        RegisterListener<Listeners.OnMapEnd>(ClearMap);
        RegisterListener<Listeners.OnTick>(OnTick);
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            memories.Clear();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerSpawn>((spawn, _) =>
        {
            if (spawn.Userid is { IsValid: true } player)
                memories.Remove(player.Slot);
            return HookResult.Continue;
        });
        if (hotReload || !string.IsNullOrEmpty(Server.MapName))
            LoadMap(Server.MapName);
    }

    private void ClearMap()
    {
        book = null;
        rules = null;
        memories.Clear();
        map = "";
        matched = cover = observed = 0;
        state = "waiting for a map";
    }

    private void LoadMap(string name)
    {
        ClearMap();
        map = name;
        if (!enabled)
            return;
        if (!OperatingSystem.IsWindows())
        {
            state = "Windows only";
            return;
        }

        try
        {
            string path = Path.Combine(ModuleDirectory, "maps", name + ".json.gz");
            if (Path.GetFileName(name) != name || !File.Exists(path))
            {
                state = "no map data";
                return;
            }
            look ??= new NativeLook(ModuleDirectory);
            book = new RouteBook(path, name);
            state = "on";
            Logger.LogInformation("Loaded {Count} preaim routes on {Map}", book.RouteCount, map);
        }
        catch (Exception ex)
        {
            DisableForMap(ex);
        }
    }

    private void DisableForMap(Exception error)
    {
        book = null;
        memories.Clear();
        state = "unavailable (see server log)";
        Logger.LogError(error, "Disabling preaim on {Map}", map);
    }

    [ConsoleCommand("css_bot_preaim", "Route preaim: on | off | status")]
    public void PreaimCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (caller != null && !IsHost(caller) && !AdminManager.PlayerHasPermissions(caller, "@css/root"))
            return;

        switch (command.GetArg(1).ToLowerInvariant())
        {
            case "on":
                enabled = true;
                if (book == null)
                    LoadMap(Server.MapName);
                break;
            case "off":
                enabled = false;
                memories.Clear();
                book = null;
                break;
            case "":
            case "status":
                break;
            default:
                command.ReplyToCommand("css_bot_preaim on | off | status");
                return;
        }
        command.ReplyToCommand($"[BotPreaim] {(enabled ? state : "off")} map={map} routes={book?.RouteCount ?? 0} " +
            $"matches={matched} cover={cover} observed={observed}");
    }

    private static bool IsHost(CCSPlayerController player)
    {
        string? address = player.IpAddress;
        return address is "loopback" or "loopback:0" or "loopback:1"
            || IPAddress.TryParse(address, out var ip) && IPAddress.IsLoopback(ip)
            || address != null && IPEndPoint.TryParse(address, out var ep) && IPAddress.IsLoopback(ep.Address);
    }

    private void OnTick()
    {
        if (book == null || look == null)
            return;

        try
        {
            rules ??= Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules;
            if (rules == null || rules.FreezePeriod || rules.RoundWinStatus != 0)
                return;

            float now = Server.CurrentTime;
            float elapsed = now - rules.RoundStartTime;
            // Each slot runs at 8 Hz on a 64-tick server. Stagger the lookups
            // so a full team doesn't have to query the map on the same tick.
            int slots = Server.MaxPlayers;
            for (int slot = Server.TickCount % 8; slot < slots; slot += 8)
                UpdateBot(slot, now, elapsed, book, look);
        }
        catch (Exception ex)
        {
            DisableForMap(ex);
        }
    }

    private void UpdateBot(int slot, float now, float elapsed, RouteBook routes, NativeLook native)
    {
        var controller = Utilities.GetPlayerFromSlot(slot);
        if (controller is not { IsValid: true, IsBot: true, IsHLTV: false, PawnIsAlive: true,
                ControllingBot: false, HasBeenControlledByPlayerThisRound: false, TeamNum: 2 or 3 }
            || controller.PlayerPawn.Value is not { IsValid: true, LifeState: 0, Health: > 0,
                Bot: { } bot, AbsOrigin: { } origin } pawn)
            return;

        if (pawn.MoveType != MoveType_t.MOVETYPE_WALK || pawn.IsDefusing || pawn.IsGrabbingHostage
            || pawn.BlindUntilTime > now || bot.IsAttacking || bot.IsAimingAtEnemy || bot.IsEnemyVisible
            || bot.IsStuck || bot.IsStopping || bot.IsOpeningDoor || bot.IsWaitingBehindFriend
            || (bot.ForwardSpeed == 0 && bot.LeftSpeed == 0)
            || bot.IsFriendInTheWay || bot.IsCrouching || bot.IsFollowing || bot.IsSleeping
            || bot.InhibitLookAroundTimestamp > now || elapsed < bot.SafeTime
            || bot.TossGrenadeTimer.Timestamp > now || bot.IsAvoidingGrenade.Timestamp > now
            || now - bot.LastSawEnemyTimestamp < 1 || now - bot.NoiseTimestamp < 0.5f
            || (bot.ButtonFlags & (1UL | 2 | 4 | 32 | 2048)) != 0)
            return;

        var velocity = pawn.AbsVelocity;
        var heading = new Vector2(velocity.X, velocity.Y);
        if (heading.LengthSquared() < 60 * 60 || !pawn.GroundEntity.IsValid)
            return;

        var feet = (Vector3)origin;
        var route = routes.Match(feet, Vector2.Normalize(heading), out float progress);
        if (route == null)
            return;

        var weapon = pawn.WeaponServices?.ActiveWeapon.Value;
        if (weapon is not { IsValid: true } || weapon.As<CCSWeaponBase>().VData is not { } data
            || data.WeaponType is CSWeaponType.WEAPONTYPE_GRENADE or CSWeaponType.WEAPONTYPE_C4)
            return;

        matched++;
        uint handle = pawn.EntityHandle.Raw;
        if (!memories.TryGetValue(slot, out var memory) || memory.Pawn != handle)
            memories[slot] = memory = new TravelMemory(handle);

        int id = memory.TryGlance(routes, route, progress, feet, pawn, bot, native, now, elapsed, controller.PawnBotDifficulty);
        if (id < 0)
            return;
        if (id < routes.CoverCount)
            cover++;
        else
            observed++;
    }
}
