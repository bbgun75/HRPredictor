using HRPredictor.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddSingleton<HrModelService>();

builder.Services.AddHttpClient<MlbApiService>(c =>
{
    c.DefaultRequestHeaders.Add("User-Agent", "HRPredictor/1.0");
    c.Timeout = TimeSpan.FromSeconds(30);
});

// Real Statcast CSV training — reads statcast_2023/2024/2025.csv from Data folder
builder.Services.AddHostedService<StatcastSyncService>();

// Simulated training as fallback while real data loads
builder.Services.AddHostedService<ModelTrainingService>();

builder.Services.AddCors(o =>
    o.AddDefaultPolicy(p =>
        p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();

// Build initial model from simulation so app is usable immediately
// StatcastSyncService will retrain on real data in the background
var modelService = app.Services.GetRequiredService<HrModelService>();

app.Logger.LogInformation("Building initial model...");

var rng = new Random(42);
var simData = new List<HRPredictor.Models.MatchupInput>();
for (int i = 0; i < 50000; i++)
{
    float hrRate    = (float)(rng.NextDouble() * 0.10);
    float hrPer9    = (float)(rng.NextDouble() * 2.0);
    float ev        = (float)(80 + rng.NextDouble() * 35);
    float la        = (float)(-10 + rng.NextDouble() * 55);
    float countF    = HrModelService.CountFactors.Values.ElementAt(rng.Next(12));
    float parkF     = 0.82f + (float)(rng.NextDouble() * 0.40f);
    float handF     = rng.NextDouble() > 0.5 ? 1.05f : 0.95f;

    float pitcherHrPerPa = hrPer9 / 38f;
    float baseProb       = (hrRate + pitcherHrPerPa) / 2f;

    float barrel = ev >= 98f && la >= 26f && la <= 32f ? 1.4f
                 : ev >= 94f && la >= 22f && la <= 38f ? 1.2f
                 : ev >= 90f && la >= 18f && la <= 42f ? 1.05f
                 : ev <  80f || la <   5f || la >  50f ? 0.6f
                 : 1.0f;

    float finalProb = Math.Clamp(baseProb * barrel, 0f, 0.15f);

    simData.Add(new HRPredictor.Models.MatchupInput
    {
        BatterExitVelo    = ev,
        BatterLaunchAngle = la,
        BatterHrRate      = hrRate,
        BatterIsoSlg      = hrRate * 3f,
        PitcherHrPer9     = hrPer9,
        PitcherEra        = 2.5f + (float)(rng.NextDouble() * 3.5),
        PitcherFbVelo     = 92f,
        PitcherSpinRate   = 2300f,
        HandFactor        = handF,
        CountFactor       = countF,
        ParkFactor        = parkF,
        Inning            = rng.Next(1, 10),
        Label             = rng.NextDouble() < finalProb
    });
}

await modelService.TrainOnSimulatedDataAsync(simData);
app.Logger.LogInformation("Initial model ready — real Statcast training starting in background...");

app.Run();
