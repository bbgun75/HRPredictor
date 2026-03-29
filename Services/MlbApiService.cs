using System.Text.Json;
using HRPredictor.Models;

namespace HRPredictor.Services;

public class MlbApiService
{
    private readonly HttpClient _http;
    private readonly ILogger<MlbApiService> _logger;
    private const string MLB = "https://statsapi.mlb.com/api/v1";

    public MlbApiService(HttpClient http, ILogger<MlbApiService> logger)
    {
        _http   = http;
        _logger = logger;
    }

    // Look up player directly by MLBAM ID — used when we have ID from Statcast CSV
    public async Task<PlayerProfile?> GetPlayerByIdAsync(int mlbId, bool isPitcher)
    {
        _logger.LogInformation("Fetching player ID: {Id}", mlbId);
        try
        {
            var personJson = await _http.GetStringAsync($"{MLB}/people/{mlbId}");
            var personDoc  = JsonDocument.Parse(personJson);
            var personData = personDoc.RootElement.GetProperty("people")[0];

            string fullName  = personData.TryGetProperty("fullName", out var fn) ? fn.GetString() ?? "" : "";
            string position  = "Unknown";
            if (personData.TryGetProperty("primaryPosition", out var pos) &&
                pos.TryGetProperty("abbreviation", out var posAbbr))
                position = posAbbr.GetString() ?? "Unknown";

            string batHand = "R", throwHand = "R";
            if (personData.TryGetProperty("batSide",   out var bat)   && bat.TryGetProperty("code",   out var bc)) batHand   = bc.GetString() ?? "R";
            if (personData.TryGetProperty("pitchHand", out var pitch) && pitch.TryGetProperty("code", out var pc)) throwHand = pc.GetString() ?? "R";

            var profile = new PlayerProfile
            {
                MlbId     = mlbId,
                Name      = fullName,
                Position  = position,
                BatHand   = batHand,
                ThrowHand = throwHand,
            };

            if (isPitcher)
                await FetchPitchingStatsAsync(profile);
            else
                await FetchBattingStatsAsync(profile);

            return profile;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("GetPlayerByIdAsync failed for ID {Id}: {Err}", mlbId, ex.Message);
            return null;
        }
    }

    public async Task<PlayerProfile?> SearchPlayerAsync(string name)
    {
        _logger.LogInformation("Searching MLB API for: {Name}", name);
        try
        {
            // Search by name
            var searchJson = await _http.GetStringAsync(
                $"{MLB}/people/search?names={Uri.EscapeDataString(name)}&sportId=1");
            var searchDoc = JsonDocument.Parse(searchJson);
            var people    = searchDoc.RootElement.GetProperty("people");
            if (people.GetArrayLength() == 0)
            {
                _logger.LogWarning("No player found for: {Name}", name);
                return null;
            }

            var person   = people[0];
            int mlbId    = person.GetProperty("id").GetInt32();
            string fullName = person.TryGetProperty("fullName", out var fn)
                ? fn.GetString() ?? name : name;
            string position = "Unknown";
            if (person.TryGetProperty("primaryPosition", out var pos) &&
                pos.TryGetProperty("abbreviation", out var posAbbr))
                position = posAbbr.GetString() ?? "Unknown";

            _logger.LogInformation("Found {Name} (ID: {Id}, Pos: {Pos})",
                fullName, mlbId, position);

            // Get handedness
            var personJson = await _http.GetStringAsync($"{MLB}/people/{mlbId}");
            var personDoc  = JsonDocument.Parse(personJson);
            var personData = personDoc.RootElement.GetProperty("people")[0];

            string batHand = "R", throwHand = "R";
            if (personData.TryGetProperty("batSide",  out var bat)   && bat.TryGetProperty("code",   out var bc)) batHand   = bc.GetString() ?? "R";
            if (personData.TryGetProperty("pitchHand", out var pitch) && pitch.TryGetProperty("code", out var pc)) throwHand = pc.GetString() ?? "R";

            var profile = new PlayerProfile
            {
                MlbId     = mlbId,
                Name      = fullName,
                Position  = position,
                BatHand   = batHand,
                ThrowHand = throwHand,
            };

            // Fetch real career stats
            bool isPitcher = position == "P" || position == "SP" || position == "RP";
            if (isPitcher)
                await FetchPitchingStatsAsync(profile);
            else
                await FetchBattingStatsAsync(profile);

            return profile;
        }
        catch (Exception ex)
        {
            _logger.LogError("Failed to fetch {Name}: {Err}", name, ex.Message);
            return null;
        }
    }

    private async Task FetchBattingStatsAsync(PlayerProfile profile)
    {
        try
        {
            var json   = await _http.GetStringAsync(
                $"{MLB}/people/{profile.MlbId}/stats?stats=career&group=hitting");
            var doc    = JsonDocument.Parse(json);
            var splits = doc.RootElement.GetProperty("stats")[0].GetProperty("splits");
            if (splits.GetArrayLength() == 0) return;

            var s = splits[0].GetProperty("stat");
            profile.CareerAvg = ParseFloat(s, "avg");
            profile.CareerSlg = ParseFloat(s, "slg");
            profile.CareerObp = ParseFloat(s, "obp");
            profile.CareerOps = ParseFloat(s, "ops");
            profile.CareerHr  = ParseInt(s, "homeRuns");
            profile.CareerAb  = ParseInt(s, "atBats");
            profile.HrRate    = profile.CareerAb > 0
                ? profile.CareerHr / (float)profile.CareerAb : 0f;
            profile.HasBattingStats = true;

            _logger.LogInformation("{Name}: {HR} HR, {Avg} AVG, {OPS} OPS, {Rate:P1} HR/AB",
                profile.Name, profile.CareerHr,
                profile.CareerAvg.ToString("F3"),
                profile.CareerOps.ToString("F3"),
                profile.HrRate);
        }
        catch (Exception ex)
        {
            _logger.LogError("Batting stats failed for {Name}: {Err}", profile.Name, ex.Message);
        }
    }

    private async Task FetchPitchingStatsAsync(PlayerProfile profile)
    {
        try
        {
            var json   = await _http.GetStringAsync(
                $"{MLB}/people/{profile.MlbId}/stats?stats=career&group=pitching");
            var doc    = JsonDocument.Parse(json);
            var splits = doc.RootElement.GetProperty("stats")[0].GetProperty("splits");
            if (splits.GetArrayLength() == 0) return;

            var s = splits[0].GetProperty("stat");
            profile.CareerEra    = ParseFloat(s, "era");
            profile.CareerWhip   = ParseFloat(s, "whip");
            profile.CareerHrPer9 = ParseFloat(s, "homeRunsPer9");
            profile.HasPitchingStats = true;

            _logger.LogInformation("{Name}: {ERA} ERA, {WHIP} WHIP, {HR9} HR/9",
                profile.Name,
                profile.CareerEra.ToString("F2"),
                profile.CareerWhip.ToString("F2"),
                profile.CareerHrPer9.ToString("F2"));
        }
        catch (Exception ex)
        {
            _logger.LogError("Pitching stats failed for {Name}: {Err}", profile.Name, ex.Message);
        }
    }

    private static float ParseFloat(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return 0f;
        return v.ValueKind == JsonValueKind.String
            ? float.TryParse(v.GetString(), out var f) ? f : 0f
            : (float)v.GetDouble();
    }

    private static int ParseInt(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return 0;
        return v.ValueKind == JsonValueKind.String
            ? int.TryParse(v.GetString(), out var i) ? i : 0
            : v.GetInt32();
    }

    // Leaderboard methods for ModelTrainingService
    public async Task<List<PlayerProfile>> GetTopBattersAsync(CancellationToken ct = default)
    {
        var result = new List<PlayerProfile>();
        try
        {
            var json    = await _http.GetStringAsync(
                $"{MLB}/stats/leaders?leaderCategories=homeRuns&season=2024&limit=150&sportId=1", ct);
            var doc     = JsonDocument.Parse(json);
            var leaders = doc.RootElement.GetProperty("leagueLeaders")[0].GetProperty("leaders");

            _logger.LogInformation("Fetching stats for {Count} batters...", leaders.GetArrayLength());

            foreach (var leader in leaders.EnumerateArray())
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var nm = leader.GetProperty("person").GetProperty("fullName").GetString() ?? "";
                    var p  = await SearchPlayerAsync(nm);
                    if (p?.HasBattingStats == true) result.Add(p);
                    await Task.Delay(80, ct);
                }
                catch { }
            }

            // Also get AVG leaders for contact hitters (low HR rate players)
            var json2    = await _http.GetStringAsync(
                $"{MLB}/stats/leaders?leaderCategories=battingAverage&season=2024&limit=100&sportId=1", ct);
            var doc2     = JsonDocument.Parse(json2);
            var leaders2 = doc2.RootElement.GetProperty("leagueLeaders")[0].GetProperty("leaders");

            foreach (var leader in leaders2.EnumerateArray())
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var nm = leader.GetProperty("person").GetProperty("fullName").GetString() ?? "";
                    if (result.Any(r => r.Name == nm)) continue;
                    var p  = await SearchPlayerAsync(nm);
                    if (p?.HasBattingStats == true) result.Add(p);
                    await Task.Delay(80, ct);
                }
                catch { }
            }

            _logger.LogInformation("Loaded {Count} batter profiles", result.Count);
        }
        catch (Exception ex) { _logger.LogWarning("GetTopBattersAsync failed: {Err}", ex.Message); }
        return result;
    }

    public async Task<List<PlayerProfile>> GetTopPitchersAsync(CancellationToken ct = default)
    {
        var result = new List<PlayerProfile>();
        try
        {
            var json    = await _http.GetStringAsync(
                $"{MLB}/stats/leaders?leaderCategories=earnedRunAverage&season=2024&limit=80&sportId=1", ct);
            var doc     = JsonDocument.Parse(json);
            var leaders = doc.RootElement.GetProperty("leagueLeaders")[0].GetProperty("leaders");

            _logger.LogInformation("Fetching stats for {Count} pitchers...", leaders.GetArrayLength());

            foreach (var leader in leaders.EnumerateArray())
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var nm = leader.GetProperty("person").GetProperty("fullName").GetString() ?? "";
                    var p  = await SearchPlayerAsync(nm);
                    if (p?.HasPitchingStats == true) result.Add(p);
                    await Task.Delay(80, ct);
                }
                catch { }
            }

            // Also get HR/9 leaders (pitchers who allow most HRs — like Irvin)
            var json2    = await _http.GetStringAsync(
                $"{MLB}/stats/leaders?leaderCategories=homeRunsPer9Inn&season=2024&limit=50&sportId=1", ct);
            var doc2     = JsonDocument.Parse(json2);
            var leaders2 = doc2.RootElement.GetProperty("leagueLeaders")[0].GetProperty("leaders");

            foreach (var leader in leaders2.EnumerateArray())
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var nm = leader.GetProperty("person").GetProperty("fullName").GetString() ?? "";
                    if (result.Any(r => r.Name == nm)) continue;
                    var p  = await SearchPlayerAsync(nm);
                    if (p?.HasPitchingStats == true) result.Add(p);
                    await Task.Delay(80, ct);
                }
                catch { }
            }

            _logger.LogInformation("Loaded {Count} pitcher profiles", result.Count);
        }
        catch (Exception ex) { _logger.LogWarning("GetTopPitchersAsync failed: {Err}", ex.Message); }
        return result;
    }
}
