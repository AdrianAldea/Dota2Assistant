using System.Text.RegularExpressions;

namespace Dota2Assistant.Core.Detection;

/// <summary>
/// Reads Dota 2's game/dota/server_log.txt. When you join a match, Dota appends a line like
///   12/13/2026 - 17:00:00: =[A:1:3254711300:24345] (Lobby 2753... DOTA_GAMEMODE_ALL_DRAFT 0:[U:1:111] 1:[U:1:222] ...)
/// The =[A:1:account:instance] part identifies the game server, which Valve's realtime stats API takes as server_steam_id.
/// Local bot games show "loopback" instead and have no server id.
/// </summary>
public static partial class ServerLog
{
    [GeneratedRegex(@"=\[A:1:(?<account>\d+):(?<instance>\d+)\]")]
    private static partial Regex ServerIdPattern();

    /// <summary>The server of the most recent match in the log, as a 64-bit Steam id.</summary>
    public static ulong? LatestServerSteamId(string logText)
    {
        var matches = ServerIdPattern().Matches(logText);
        if (matches.Count == 0)
            return null;

        var last = matches[^1];
        return ToSteamId64(uint.Parse(last.Groups["account"].Value), uint.Parse(last.Groups["instance"].Value));
    }

    /// <summary>
    /// Converts [A:1:account:instance] (an anonymous game server in the public universe) to the 64-bit form:
    /// universe (8 bits) | account type (4 bits) | instance (20 bits) | account id (32 bits).
    /// </summary>
    public static ulong ToSteamId64(uint accountId, uint instance)
    {
        const ulong PublicUniverse = 1, AnonGameServer = 4;
        return (PublicUniverse << 56) | (AnonGameServer << 52) | ((ulong)(instance & 0xFFFFF) << 32) | accountId;
    }

    /// <summary>Reads the end of the log without locking it (Dota keeps it open).</summary>
    public static string ReadTail(string path, int maxBytes = 64 * 1024)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > maxBytes)
            stream.Seek(-maxBytes, SeekOrigin.End);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
