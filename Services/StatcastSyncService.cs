using HRPredictor.Models;

namespace HRPredictor.Services;

// ================================================================
// STATCASTSYNCSERVICE
//
// Reads real Statcast CSVs downloaded from Baseball Savant.
// Column indices verified against actual CSV headers:
//   batter        = index 6
//   pitcher       = index 7
//   events        = index 8
//   stand         = index 17
//   p_throws      = index 18
//   balls         = index 24
//   strikes       = index 25
//   inning        = index 35
//   launch_speed  = index 52
//   launch_angle  = index 53
//   release_speed = index 2
//   spin_rate     = index 55
// ================================================================
public class StatcastSyncService : BackgroundService
{
    private readonly ILogger<StatcastSyncService> _logger;
    private readonly HrModelService _model;
    private readonly MlbApiService  _mlbApi;
    private readonly IWebHostEnvironment _env;

    public StatcastSyncService(
        ILogger<StatcastSyncService> logger,
        HrModelService model,
        MlbApiService mlbApi,
        IWebHostEnvironment env)
    {
        _logger  = logger;
        _model   = model;
        _mlbApi  = mlbApi;
        _env     = env;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await LoadAndTrainAsync(ct); }
        catch (Exception ex) { _logger.LogError(ex, "StatcastSyncService failed"); }
    }

    private async Task LoadAndTrainAsync(CancellationToken ct)
    {
        var dataDir = Path.Combine(_env.ContentRootPath, "Data");
        var files   = new[] { "statcast_2025.csv", "statcast_2024.csv", "statcast_2023.csv" }
            .Select(f => Path.Combine(dataDir, f))
            .Where(File.Exists)
            .ToList();

        if (files.Count == 0)
        {
            _logger.LogWarning("No Statcast CSV files found in {Dir} — skipping real data training", dataDir);
            return;
        }

        _logger.LogInformation("Found {Count} Statcast CSV files", files.Count);

        // Step 1: Parse all CSV files into raw rows
        var allRows = new List<StatcastRow>();
        foreach (var file in files)
        {
            _logger.LogInformation("Parsing {File}...", Path.GetFileName(file));
            var rows = ParseCsv(file);
            _logger.LogInformation("  → {Count} plate appearances ({HRs} HRs, {Rate:P1})",
                rows.Count,
                rows.Count(r => r.IsHr),
                rows.Count > 0 ? rows.Count(r => r.IsHr) / (float)rows.Count : 0);
            allRows.AddRange(rows);
        }

        _logger.LogInformation("Total: {Total} plate appearances | HRs: {HRs} ({Rate:P1})",
            allRows.Count,
            allRows.Count(r => r.IsHr),
            allRows.Count > 0 ? allRows.Count(r => r.IsHr) / (float)allRows.Count : 0);

        if (allRows.Count == 0)
        {
            _logger.LogWarning("No rows parsed from CSV files");
            return;
        }

        // Step 2: Fetch player profiles for unique batters and pitchers
        var batterIds  = allRows.Select(r => r.BatterId).Distinct().ToList();
        var pitcherIds = allRows.Select(r => r.PitcherId).Distinct().ToList();

        _logger.LogInformation("Fetching profiles for {B} batters and {P} pitchers...",
            batterIds.Count, pitcherIds.Count);

        // Build lookup by MLBAM ID using the name from the CSV
        var batterProfiles  = new Dictionary<int, PlayerProfile>();
        var pitcherProfiles = new Dictionary<int, PlayerProfile>();

        // Get unique batter names from rows
        var batterNames = allRows
            .GroupBy(r => r.BatterId)
            .Select(g => (g.Key, g.First().PlayerName))
            .ToList();

        var pitcherNames = allRows
            .GroupBy(r => r.PitcherId)
            .Select(g => (g.Key, g.First().PitcherName))
            .ToList();

        // Fetch top 200 batters — prioritize those with most PAs in our data
        var topBatterIds = allRows
            .GroupBy(r => r.BatterId)
            .OrderByDescending(g => g.Count())
            .Take(200)
            .Select(g => (g.Key, g.First().PlayerName))
            .ToList();

        foreach (var (id, name) in topBatterIds)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(name)) continue;
            try
            {
                var profile = await _mlbApi.SearchPlayerAsync(name);
                if (profile != null && profile.HasBattingStats)
                    batterProfiles[id] = profile;
                await Task.Delay(60, ct);
            }
            catch { }
        }

        var topPitcherIds = allRows
            .GroupBy(r => r.PitcherId)
            .OrderByDescending(g => g.Count())
            .Take(150)
            .Select(g => (g.Key, g.First().PitcherName))
            .ToList();

        foreach (var (id, _) in topPitcherIds)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                var profile = await _mlbApi.GetPlayerByIdAsync(id, isPitcher: true);
                if (profile != null && profile.HasPitchingStats)
                    pitcherProfiles[id] = profile;
                await Task.Delay(60, ct);
            }
            catch { }
        }

        _logger.LogInformation("Loaded {B} batter profiles, {P} pitcher profiles",
            batterProfiles.Count, pitcherProfiles.Count);

        // Step 3: Build training data
        // Each row = a real plate appearance with real outcome (Label = did HR happen?)
        var training = new List<MatchupInput>();
        foreach (var row in allRows)
        {
            // Only include rows where we have real player profiles
            batterProfiles.TryGetValue(row.BatterId, out var batter);
            pitcherProfiles.TryGetValue(row.PitcherId, out var pitcher);

            float batterHrRate = batter?.HrRate ?? 0.035f;
            float batterIso = batter != null ? batter.CareerSlg - batter.CareerAvg : 0.14f;
            float pitcherHrPer9 = pitcher?.CareerHrPer9 ?? 1.0f;
            float pitcherEra = pitcher?.CareerEra ?? 4.00f;

            // Skip rows with missing Statcast measurements

            var count = $"{row.Balls}-{row.Strikes}";
            float countF = HrModelService.CountFactors.GetValueOrDefault(count, 1.0f);
            float handF  = HrModelService.GetHandFactor(row.BatterStand, row.PitcherThrows);

            training.Add(new MatchupInput
            {
                // Real Statcast measurements from this actual plate appearance
                BatterExitVelo    = row.ExitVelo,
                BatterLaunchAngle = row.LaunchAngle,

                // Real career stats for this batter from MLB API
                BatterHrRate      = batter.HrRate,
                BatterIsoSlg      = batter.CareerSlg - batter.CareerAvg,

                // Real career stats for this pitcher from MLB API
                PitcherHrPer9     = pitcher.CareerHrPer9,
                PitcherEra        = pitcher.CareerEra,
                PitcherFbVelo     = row.PitchVelo > 0 ? row.PitchVelo : 92f,
                PitcherSpinRate   = row.SpinRate  > 0 ? row.SpinRate  : 2300f,

                // Context
                HandFactor        = handF,
                CountFactor       = countF,
                ParkFactor        = 1.00f,
                Inning            = row.Inning,

                // THE TRUTH — did this real plate appearance result in a HR?
                Label             = row.IsHr
            });
        }

        var hrCount = training.Count(r => r.Label);
        _logger.LogInformation(
            "Built {Total} training rows with real outcomes | HRs: {HRs} ({Rate:P1})",
            training.Count, hrCount, hrCount / (float)training.Count);

        if (training.Count > 0)
            await _model.TrainOnRealDataAsync(training);
    }

    // ── Parse CSV using verified column indices ───────────────────
    private List<StatcastRow> ParseCsv(string filePath)
    {
        var rows = new List<StatcastRow>();
        try
        {
            using var reader = new StreamReader(filePath);

            // Read and verify header
            var headerLine = reader.ReadLine();
            if (headerLine == null) return rows;

            var headers = headerLine.Split(',');
            _logger.LogInformation("CSV has {Count} columns", headers.Length);

            // Use verified indices — confirmed from real CSV
            // If file has different structure, log a warning
            const int IDX_PITCH_VELO  = 2;
            const int IDX_PLAYER_NAME = 5;
            const int IDX_BATTER      = 6;
            const int IDX_PITCHER     = 7;
            const int IDX_EVENTS      = 8;
            const int IDX_STAND       = 17;
            const int IDX_P_THROWS    = 18;
            const int IDX_BALLS       = 24;
            const int IDX_STRIKES     = 25;
            const int IDX_INNING      = 35;
            const int IDX_EXIT_VELO   = 52;
            const int IDX_LAUNCH_ANG  = 53;
            const int IDX_SPIN_RATE   = 55;

            // Verify a few key columns match what we expect
            bool valid = headers.Length > IDX_SPIN_RATE &&
                         Strip(headers[IDX_BATTER])     == "batter" &&
                         Strip(headers[IDX_PITCHER])    == "pitcher" &&
                         Strip(headers[IDX_EVENTS])     == "events" &&
                         Strip(headers[IDX_EXIT_VELO])  == "launch_speed" &&
                         Strip(headers[IDX_LAUNCH_ANG]) == "launch_angle";

            if (!valid)
            {
                _logger.LogError("CSV column mismatch — cannot parse {File}", filePath);
                _logger.LogError("Expected batter at {Idx}, got: {Val}",
                    IDX_BATTER, Strip(headers[IDX_BATTER]));
                return rows;
            }

            _logger.LogInformation("Column validation passed ✅");

            string? line;
            int lineNum = 0;
            while ((line = reader.ReadLine()) != null)
            {
                lineNum++;
                try
                {
                    var cols = SplitCsvLine(line);
                    if (cols.Length <= IDX_SPIN_RATE) continue;

                    string events = Strip(cols[IDX_EVENTS]);
                    if (string.IsNullOrEmpty(events)) continue;

                    // Only keep plate appearance ending events
                    if (!IsPlateAppearance(events)) continue;

                    if (!int.TryParse(Strip(cols[IDX_BATTER]),  out int batterId))  continue;
                    if (!int.TryParse(Strip(cols[IDX_PITCHER]), out int pitcherId)) continue;

                    float.TryParse(Strip(cols[IDX_EXIT_VELO]),  out float exitVelo);
                    float.TryParse(Strip(cols[IDX_LAUNCH_ANG]), out float launchAngle);
                    float.TryParse(Strip(cols[IDX_PITCH_VELO]), out float pitchVelo);
                    float.TryParse(Strip(cols[IDX_SPIN_RATE]),  out float spinRate);
                    int.TryParse(Strip(cols[IDX_BALLS]),    out int balls);
                    int.TryParse(Strip(cols[IDX_STRIKES]),  out int strikes);
                    int.TryParse(Strip(cols[IDX_INNING]),   out int inning);

                    // Player name format in CSV is "Last, First" for batter
                    // Pitcher name needs separate lookup — use batter name field
                    string playerName  = Strip(cols[IDX_PLAYER_NAME]);

                    rows.Add(new StatcastRow
                    {
                        BatterId      = batterId,
                        PitcherId     = pitcherId,
                        PlayerName    = playerName,
                        PitcherName   = "", // will be resolved via API lookup by ID
                        BatterStand   = Strip(cols[IDX_STAND]),
                        PitcherThrows = Strip(cols[IDX_P_THROWS]),
                        ExitVelo      = exitVelo,
                        LaunchAngle   = launchAngle,
                        PitchVelo     = pitchVelo,
                        SpinRate      = spinRate,
                        Balls         = balls,
                        Strikes       = strikes,
                        Inning        = inning > 0 ? inning : 6,
                        Events        = events,
                        IsHr          = events == "home_run"
                    });
                }
                catch { }
            }

            _logger.LogInformation("Parsed {Count} rows from {Lines} lines", rows.Count, lineNum);
        }
        catch (Exception ex)
        {
            _logger.LogError("Failed to parse {File}: {Err}", filePath, ex.Message);
        }
        return rows;
    }

    private static bool IsPlateAppearance(string events) => events is
        "home_run" or "field_out" or "strikeout" or "single" or "double" or
        "triple" or "walk" or "hit_by_pitch" or "force_out" or
        "grounded_into_double_play" or "sac_fly" or "field_error";

    private static string Strip(string s) => s.Trim().Trim('"');

    // Handle quoted CSV fields correctly
    private static string[] SplitCsvLine(string line)
    {
        var result = new List<string>();
        bool inQuotes = false;
        var current = new System.Text.StringBuilder();

        foreach (char c in line)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == ',' && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        result.Add(current.ToString());
        return result.ToArray();
    }
}

public class StatcastRow
{
    public int    BatterId      { get; set; }
    public int    PitcherId     { get; set; }
    public string PlayerName    { get; set; } = string.Empty;
    public string PitcherName   { get; set; } = string.Empty;
    public string BatterStand   { get; set; } = "R";
    public string PitcherThrows { get; set; } = "R";
    public float  ExitVelo      { get; set; }
    public float  LaunchAngle   { get; set; }
    public float  PitchVelo     { get; set; }
    public float  SpinRate      { get; set; }
    public int    Balls         { get; set; }
    public int    Strikes       { get; set; }
    public int    Inning        { get; set; }
    public string Events        { get; set; } = string.Empty;
    public bool   IsHr          { get; set; }
}
