# HR Scout — MLB Home Run Predictor
### ASP.NET 8 + ML.NET | Random Forest Classifier

---

## What This Is
A live ASP.NET Web API that trains an ML.NET model at startup and predicts
the probability of a home run for any batter vs pitcher matchup.

**The AI model lives in C# — no Python needed.**

---

## Project Structure

```
HRPredictor/
├── Program.cs                  ← ASP.NET startup + DI registration
├── HRPredictor.csproj          ← NuGet packages (ML.NET)
│
├── Models/
│   └── Models.cs               ← Input/Output DTOs for the ML model
│
├── Data/
│   └── PlayerDatabase.cs       ← Player profiles (replaces a real DB)
│
├── Services/
│   └── HrModelService.cs       ← THE AI MODEL — trains + predicts
│
├── Controllers/
│   └── PredictController.cs    ← ASP.NET API endpoints
│
└── wwwroot/
    └── index.html              ← Frontend (calls the API via fetch)
```

---

## How to Run

### Prerequisites
- .NET 8 SDK → https://dotnet.microsoft.com/download

### Steps
```bash
# 1. Navigate to project folder
cd HRPredictor

# 2. Restore NuGet packages (ML.NET downloads here)
dotnet restore

# 3. Run the app
dotnet run

# 4. Open your browser
# Frontend:  http://localhost:5000
# Swagger:   http://localhost:5000/swagger
# API:       http://localhost:5000/api/predict
```

### First Run
On startup, the app automatically trains the ML model (~2-3 seconds).
You'll see in the console:
```
info: Generated 8000 training records. HR rate: 0.79%
info: Model trained. AUC: 0.688 | Accuracy: 99.2% | F1: 0.000
info: HR Predictor API ready at http://localhost:5000
```

---

## API Endpoints

### POST /api/predict
Predict HR probability for a matchup.
```json
// Request
{
  "batter":      "Aaron Judge",
  "pitcher":     "Blake Snell",
  "park":        "Yankee Stadium",
  "count":       "3-1",
  "temperature": 78,
  "inning":      7
}

// Response
{
  "batter":           "Aaron Judge",
  "pitcher":          "Blake Snell",
  "hrProbability":    0.32,
  "hrProbabilityPct": 32.1,
  "riskLevel":        "High",
  "keyFactors":       ["Platoon advantage (R vs L)", "Yankee Stadium favors hitters (+15%)"],
  "platoonAdvantage": true
}
```

### GET /api/predict/players
Returns all available batters, pitchers, parks, and counts.

### GET /api/predict/metrics
Returns model performance stats (AUC, Accuracy, F1).

### GET /api/predict/heatmap
Returns all batter × pitcher combinations pre-computed.

---

## Upgrading to Real Data

Replace `GenerateTrainingData()` in `HrModelService.cs` with:

```csharp
// Option 1: Load from CSV (Statcast export from baseballsavant.mlb.com)
IDataView dataView = _ml.Data.LoadFromTextFile<MatchupInput>(
    "statcast_data.csv", hasHeader: true, separatorChar: ',');

// Option 2: Load from SQL Server via EF Core
var dbRecords = await _db.PlateAppearances
    .Select(p => new MatchupInput { ... })
    .ToListAsync();
IDataView dataView = _ml.Data.LoadFromEnumerable(dbRecords);
```

Replace `PlayerDatabase.cs` with EF Core:
```csharp
var batter = await _db.Batters.FindAsync(name);
```

---

## Understanding the ML Pipeline

```
Training data (8,000 plate appearances)
    ↓
Concatenate features into one vector
    ↓
FastForest (Random Forest) — 300 trees
    ↓
Trained model (lives in memory)
    ↓
PredictionEngine.Predict(input) → probability
```

This is identical conceptually to:
```
SQL data → EF Core → Service layer → Controller → JSON response
```

Except instead of querying a database, you're asking a trained model.
