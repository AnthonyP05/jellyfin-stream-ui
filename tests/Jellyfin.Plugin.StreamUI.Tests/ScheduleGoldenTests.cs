using System.Runtime.CompilerServices;
using System.Text;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>
/// Pins the line-up of an invented library for one broadcast day and its 6 AM rollover. A failure means
/// viewers would see a different schedule. After an intended change, run the tests once with
/// UPDATE_SCHEDULE_GOLDEN=1 to rewrite ScheduleGoldenData.cs, and commit the difference with the change.
/// </summary>
[Collection("Schedule")]
public class ScheduleGoldenTests
{
    private static readonly DateTime From = new(2026, 3, 10, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 3, 11, 8, 0, 0, DateTimeKind.Utc);

    private static readonly (string ChannelId, bool Commercials)[] PinnedDays =
        [("ch-2", true), ("ch-501", true), ("ch-601", true), ("ch-601", false)];

    [Fact]
    public void LineupIsPinned()
    {
        // Trailers give the breaks something to play
        var library = ScheduleTestLibrary.CreateDefault();
        for (var i = 0; i < 30; i++)
        {
            library.AddTrailer(library.Movies[i], TimeSpan.FromSeconds(25 + (i * 17 % 120)));
        }

        var config = new PluginConfiguration { LiveTvTimeZone = "UTC" };
        var service = new BroadcastScheduleService(library.Manager, NullLogger<BroadcastScheduleService>.Instance, () => config);

        var days = PinnedDays.ToDictionary(d => d, d => Describe(service, d.ChannelId, d.Commercials));
        var lineups = new[] { true, false }.ToDictionary(ads => ads, ads => string.Join(
            '\n',
            ScheduleWalk.ChannelIds(service, From).Select(id => $"{id} {ScheduleWalk.Hash(Describe(service, id, ads))}")));

        if (Environment.GetEnvironmentVariable("UPDATE_SCHEDULE_GOLDEN") == "1")
        {
            WriteData(days, lineups);
            return;
        }

        foreach (var (key, day) in days)
        {
            Assert.Equal(ScheduleGoldenData.Days[key], day);
        }

        foreach (var (ads, lineup) in lineups)
        {
            Assert.Equal(ScheduleGoldenData.Lineups[ads], lineup);
        }
    }

    private static string Describe(BroadcastScheduleService service, string channelId, bool commercials)
        => ScheduleWalk.Describe(ScheduleWalk.Channel(service, channelId, From, To, commercials));

    private static void WriteData(
        Dictionary<(string ChannelId, bool Commercials), string> days, Dictionary<bool, string> lineups, [CallerFilePath] string thisFile = "")
    {
        var code = new StringBuilder("""
            namespace Jellyfin.Plugin.StreamUI.Tests;

            // Written by ScheduleGoldenTests. Days: start, title, then act lengths and breaks in seconds
            // (f = ad clip, t = trailer, b = station card). Lineups: a hash of every channel's day.
            internal static class ScheduleGoldenData
            {
                public static readonly Dictionary<(string ChannelId, bool Commercials), string> Days = new()
                {

            """);
        foreach (var ((id, ads), day) in days)
        {
            Append($"(\"{id}\", {(ads ? "true" : "false")})", day);
        }

        code.Append("    };\n\n    public static readonly Dictionary<bool, string> Lineups = new()\n    {\n");
        foreach (var (ads, lineup) in lineups)
        {
            Append(ads ? "true" : "false", lineup);
        }

        code.Append("    };\n}\n");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(thisFile)!, "ScheduleGoldenData.cs"), code.ToString());

        void Append(string key, string text)
            => code.Append($"        [{key}] = string.Join('\\n',\n        [\n")
                .AppendJoin(",\n", text.Split('\n').Select(line => $"            \"{line}\""))
                .Append("\n        ]),\n");
    }
}
