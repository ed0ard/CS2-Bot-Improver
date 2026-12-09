using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.IO.Compression;
using System.Security.Cryptography;

void Check(bool value, string msg)
{
    if (!value)
        throw new Exception(msg);
    Console.WriteLine("PASS " + msg);
}

HashSet<string> Refs(MetadataReader m) => m.MemberReferences.Select(h => m.GetString(m.GetMemberReference(h).Name)).ToHashSet();
foreach (var dir in new[]
{
    "v147",
    "v1410"
}

)
{
    using var file = File.OpenRead(Path.Combine(args[0], "bin", dir, "FairPractice.dll"));
    using var pe = new PEReader(file);
    var md = pe.GetMetadataReader();
    var refs = Refs(md);
    Check(md.AssemblyReferences.All(h => md.GetString(md.GetAssemblyReference(h).Name) != "System.Net.Http"), dir + " no HTTP client assembly reference");
    var req = new[]
    {
        "StartUsercmdSuppression",
        "CancelUsercmdSuppression",
        "StartUsercmdMovement",
        "CancelUsercmdMovement",
        "get_IsEnemyVisible",
        "get_MyWeapons",
        "get_PinPulled",
        "get_BlindUntilTime",
        "get_IsBot",
        "get_HasBeenControlledByPlayerThisRound"
    };
    Check(req.All(refs.Contains), dir + " compiled IL uses expected NPC-only senses and veto API");
    var forbid = new[]
    {
        "Teleport",
        "DispatchSpawn",
        "CreateEntityByName",
        "GiveNamedItem",
        "InjectUsercmd",
        "SetReplayPawn",
        "StartReplay",
        "SetBotProfile",
        "ExecuteCommand",
        "PrintToCenter",
        "WriteProcessMemory",
        "VirtualProtect",
        "SetStateChanged",
        "StartRecord",
        "SwitchBotWeapon",
        "LoadReplay"
    };
    Check(!forbid.Any(refs.Contains), dir + " no spawn, item grant, aim actuator, synthetic input, memory patch or shell command APIs in compiled plugin");
    var hasNative = md.MethodDefinitions.Any(h => (md.GetMethodDefinition(h).Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0);
    Check(!hasNative, dir + " no P/Invoke");
}

foreach (var archive in args.Skip(1))
{
    using var z = ZipFile.OpenRead(archive);
    var modes = new[]
    {
        ("BotState", "OnBombPlanted"),
        ("NadeSystem", "SpawnProjectile")
    };
    foreach (var(mod, method)in modes)
    {
        using var mem = new MemoryStream();
        using (var st = z.GetEntry($"addons/counterstrikesharp/plugins/{mod}/{mod}.dll")!.Open())
            st.CopyTo(mem);
        mem.Position = 0;
        using var pe = new PEReader(mem);
        var md = pe.GetMetadataReader();
        var m = md.MethodDefinitions.Select(h => md.GetMethodDefinition(h)).First(x => md.GetString(x.Name) == method);
        var body = pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes()!;
        Check(body.Length > 0, Path.GetFileName(archive) + " shipped " + mod + " contains " + method);
        if (mod == "BotState")
        {
            byte[] op =
            {
                0x22,
                0,
                0,
                0x20,
                0x42
            }; // ldc.r4 40.0. Check a sample plus the tagged public source.
            Check(Enumerable.Range(0, body.Length - 4).Any(i => body.AsSpan(i, 5).SequenceEqual(op)), Path.GetFileName(archive) + " OnBombPlanted IL contains the 40.0f constant");
        }
    }
}
