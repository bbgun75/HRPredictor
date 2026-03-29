using HRPredictor.Models;

namespace HRPredictor.Services;

public class ModelTrainingService : BackgroundService
{
    private readonly ILogger<ModelTrainingService> _logger;
    private readonly HrModelService _model;
    private readonly MlbApiService  _mlbApi;

    private const int PAS_PER_MATCHUP = 200;

    public ModelTrainingService(
        ILogger<ModelTrainingService> logger,
        HrModelService model,
        MlbApiService mlbApi)
    {
        _logger  = logger;
        _model   = model;
        _mlbApi  = mlbApi;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await BuildAndTrainAsync(ct); }
            catch (Exception ex) { _logger.LogError(ex, "Training failed"); }
            await Task.Delay(TimeSpan.FromHours(24), ct);
        }
    }

    private async Task BuildAndTrainAsync(CancellationToken ct)
    {
        _logger.LogInformation("Fetching real MLB stats for model training...");

        var batters  = await _mlbApi.GetTopBattersAsync(ct);
        var pitchers = await _mlbApi.GetTopPitchersAsync(ct);

        if (batters.Count == 0 || pitchers.Count == 0)
        {
            _logger.LogWarning("Could not fetch player stats — skipping training");
            return;
        }

        _logger.LogInformation("Fetched {B} batters and {P} pitchers from MLB API",
            batters.Count, pitchers.Count);

        var trainingData = SimulatePlateAppearances(batters, pitchers);

        var hrCount = trainingData.Count(r => r.Label);
        _logger.LogInformation(
            "Generated {Total} simulated PAs | HRs: {HRs} = {Rate:P1}",
            trainingData.Count, hrCount, hrCount / (float)trainingData.Count);

        await _model.TrainAsync(trainingData);
    }

    private List<MatchupInput> SimulatePlateAppearances(
        List<PlayerProfile> batters,
        List<PlayerProfile> pitchers)
    {
        var rng     = new Random(42);
        var records = new List<MatchupInput>();

        var parks = new List<ParkProfile>
        {
            new() { Name="Neutral Park",   Factor=1.00f },
            new() { Name="Coors Field",    Factor=1.22f },
            new() { Name="Yankee Stadium", Factor=1.15f },
            new() { Name="Dodger Stadium", Factor=0.95f },
            new() { Name="Oracle Park",    Factor=0.82f },
        };

        var counts = HrModelService.CountFactors.ToList();

        foreach (var batter in batters)
        {
            foreach (var pitcher in pitchers)
            {
                float pitcherHrPerPa = pitcher.CareerHrPer9 / 38f;
                float baseHrProb     = (batter.HrRate + pitcherHrPerPa) / 2f;
                float handF          = HrModelService.GetHandFactor(batter.BatHand, pitcher.ThrowHand);

                for (int i = 0; i < PAS_PER_MATCHUP; i++)
                {
                    var park  = parks[rng.Next(parks.Count)];
                    var count = counts[rng.Next(counts.Count)];

                    float ev = Math.Clamp(
                        batter.AvgExitVelo > 0
                            ? batter.AvgExitVelo + Gaussian(rng, 0, 4)
                            : 85f + batter.HrRate * 200f + Gaussian(rng, 0, 5),
                        60f, 120f);

                    float la = Math.Clamp(
                        batter.AvgLaunchAngle != 0
                            ? batter.AvgLaunchAngle + Gaussian(rng, 0, 8)
                            : 10f + batter.HrRate * 80f + Gaussian(rng, 0, 8),
                        -30f, 55f);

                    float barrel = ev >= 98f && la >= 26f && la <= 32f ? 1.4f
                                 : ev >= 94f && la >= 22f && la <= 38f ? 1.2f
                                 : ev >= 90f && la >= 18f && la <= 42f ? 1.05f
                                 : ev <  80f || la <   5f || la >  50f ? 0.6f
                                 : 1.0f;

                    float finalProb = Math.Clamp(baseHrProb * barrel, 0f, 0.15f);

                    records.Add(new MatchupInput
                    {
                        BatterHrRate      = batter.HrRate,
                        BatterIsoSlg      = batter.CareerSlg - batter.CareerAvg,
                        PitcherHrPer9     = pitcher.CareerHrPer9,
                        PitcherEra        = pitcher.CareerEra,
                        BatterExitVelo    = ev,
                        BatterLaunchAngle = la,
                        PitcherFbVelo     = 92f,
                        PitcherSpinRate   = 2300f,
                        HandFactor        = handF,
                        CountFactor       = count.Value,
                        ParkFactor        = park.Factor,
                        Inning            = rng.Next(1, 10),
                        Label             = rng.NextDouble() < finalProb
                    });
                }
            }
        }

        return records;
    }

    private static float Gaussian(Random r, float mean, float sd)
    {
        double u1 = 1.0 - r.NextDouble();
        double u2 = 1.0 - r.NextDouble();
        return (float)(mean + sd * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2));
    }
}
