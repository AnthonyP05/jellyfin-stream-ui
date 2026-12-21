using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.StreamUI.Services;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>One segment as a viewer tuned to the channel would get it.</summary>
public sealed record AiredSegment(
    DateTime StartUtc,
    DateTime EndUtc,
    bool IsCommercial,
    string Kind,
    string Title,
    string EpisodeCode,
    double OffsetSec,
    DateTime ProgramStartUtc,
    DateTime ProgramEndUtc,
    JsonNode Raw)
{
    public double Seconds => (EndUtc - StartUtc).TotalSeconds;
}

public sealed record GuideProgram(string Title, string EpisodeCode, DateTime StartUtc, DateTime ClampedStartUtc, DateTime ClampedEndUtc);

/// <summary>
/// Reads schedules the way clients do, through the guide and tune responses only, so these tests keep
/// working however the scheduler is built inside.
/// </summary>
public static class ScheduleWalk
{
    public static JsonNode Guide(BroadcastScheduleService service, DateTime utc, int hours = 4, bool? commercials = null)
        => JsonSerializer.SerializeToNode(service.GetGuideResponse(utc, hours, commercials))!;

    public static JsonNode? Tune(BroadcastScheduleService service, string channelId, DateTime utc, bool? commercials = null)
    {
        var response = service.TuneChannel(
            channelId,
            utc,
            index => (index, "signed"),
            commercials,
            (id, ads, key) => ($"{id}|{(ads ? 1 : 0)}|{key}", null));
        return response is null ? null : JsonSerializer.SerializeToNode(response);
    }

    public static List<string> ChannelIds(BroadcastScheduleService service, DateTime utc)
        => Guide(service, utc)["channels"]!.AsArray().Select(c => (string)c!["id"]!).ToList();

    /// <summary>Follows a channel from segment to segment, like a client that re-tunes whenever a segment ends.</summary>
    public static List<AiredSegment> Channel(
        BroadcastScheduleService service, string channelId, DateTime fromUtc, DateTime toUtc, bool? commercials = null)
    {
        var aired = new List<AiredSegment>();
        var at = fromUtc;
        while (at < toUtc)
        {
            var tune = Tune(service, channelId, at, commercials)
                ?? throw new InvalidOperationException($"{channelId} has nothing on at {at:O}");
            var segment = ToSegment(tune, at);
            aired.Add(segment);
            if (segment.EndUtc <= at)
            {
                throw new InvalidOperationException($"{channelId} is stuck at {at:O}");
            }

            at = segment.EndUtc;
        }

        return aired;
    }

    public static AiredSegment ToSegment(JsonNode tune, DateTime at)
    {
        var current = tune["current"]!;
        var isCommercial = (bool)current["isCommercial"]!;
        var playback = current["playback"];
        return new AiredSegment(
            at,
            Time(current["endUtc"]!),
            isCommercial,
            isCommercial ? (string)playback!["kind"]! : "program",
            (string)current["title"]!,
            (string)current["episodeCode"]!,
            (double?)playback?["offsetSec"] ?? 0,
            Time(current["programStartUtc"]!),
            Time(current["programEndUtc"]!),
            tune);
    }

    public static List<GuideProgram> Programs(JsonNode guide, string channelId)
        => guide["channels"]!.AsArray()
            .Single(c => (string)c!["id"]! == channelId)!["programs"]!.AsArray()
            .Select(p => new GuideProgram(
                (string)p!["title"]!,
                (string)p["episodeCode"]!,
                Time(p["startUtc"]!),
                Time(p["clampedStartUtc"]!),
                Time(p["clampedEndUtc"]!)))
            .ToList();

    /// <summary>One line per programme: start, title, then act and break lengths in seconds.</summary>
    public static string Describe(IEnumerable<AiredSegment> segments)
    {
        var text = new StringBuilder();
        DateTime? programStart = null;
        foreach (var s in segments)
        {
            if (s.ProgramStartUtc != programStart)
            {
                programStart = s.ProgramStartUtc;
                if (text.Length > 0)
                {
                    text.Append('\n');
                }

                text.Append(s.ProgramStartUtc.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture))
                    .Append(' ').Append(s.IsCommercial ? "(break)" : s.Title);
                if (!s.IsCommercial && s.EpisodeCode.Length > 0)
                {
                    text.Append(' ').Append(s.EpisodeCode);
                }

                text.Append(':');
            }

            text.Append(' ').Append(s.IsCommercial ? s.Kind[..1] : string.Empty)
                .Append(s.Seconds.ToString("0.#", CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    public static string Hash(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    private static DateTime Time(JsonNode node)
        => DateTime.Parse((string)node!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
