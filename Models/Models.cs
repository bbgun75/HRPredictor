using Microsoft.ML.Data;

namespace HRPredictor.Models;

// ── ML model input — every field comes from real data, nothing guessed ──
public class MatchupInput
{
    [ColumnName("BatterExitVelo")]    public float BatterExitVelo    { get; set; } // real Statcast
    [ColumnName("BatterLaunchAngle")] public float BatterLaunchAngle { get; set; } // real Statcast
    [ColumnName("BatterHrRate")]      public float BatterHrRate      { get; set; } // real career HR/AB
    [ColumnName("BatterIsoSlg")]      public float BatterIsoSlg      { get; set; } // real ISO = SLG-AVG
    [ColumnName("PitcherFbVelo")]     public float PitcherFbVelo     { get; set; } // real Statcast
    [ColumnName("PitcherSpinRate")]   public float PitcherSpinRate   { get; set; } // real Statcast
    [ColumnName("PitcherHrPer9")]     public float PitcherHrPer9     { get; set; } // real career HR/9
    [ColumnName("PitcherEra")]        public float PitcherEra        { get; set; } // real career ERA
    [ColumnName("HandFactor")]        public float HandFactor        { get; set; } // L/R matchup
    [ColumnName("CountFactor")]       public float CountFactor       { get; set; } // ball-strike count
    [ColumnName("ParkFactor")]        public float ParkFactor        { get; set; } // real park factor
    [ColumnName("Inning")]            public float Inning            { get; set; } // real from Statcast
    [ColumnName("Label")]             public bool  Label             { get; set; } // did HR happen?
}

public class MatchupPrediction
{
    [ColumnName("PredictedLabel")] public bool  PredictedLabel { get; set; }
    [ColumnName("Probability")]    public float Probability    { get; set; }
    [ColumnName("Score")]          public float Score          { get; set; }
}

// ── Player profile — all real fields, no defaults or estimates ──────────
public class PlayerProfile
{
    // Identity
    public int    MlbId       { get; set; } // official MLBAM ID from MLB API
    public string Name        { get; set; } = string.Empty;
    public string Position    { get; set; } = string.Empty; // P, 1B, SS, etc
    public string BatHand     { get; set; } = string.Empty; // L, R, S
    public string ThrowHand   { get; set; } = string.Empty; // L, R

    // Real batting stats from MLB Stats API (career)
    public float  CareerAvg   { get; set; }
    public float  CareerSlg   { get; set; }
    public float  CareerObp   { get; set; }
    public float  CareerOps   { get; set; }
    public int    CareerHr    { get; set; }
    public int    CareerAb    { get; set; }
    public float  HrRate      { get; set; } // HR/AB — derived from above, not guessed

    // Real pitching stats from MLB Stats API (career)
    public float  CareerEra   { get; set; }
    public float  CareerWhip  { get; set; }
    public float  CareerHrPer9 { get; set; } // real HR/9 innings from API

    // Real Statcast measurements from Baseball Savant
    public float  AvgExitVelo  { get; set; } // actual camera-tracked mph
    public float  AvgLaunchAngle { get; set; } // actual camera-tracked degrees
    public float  BarrelPct    { get; set; } // actual barrel %
    public float  FbVelo       { get; set; } // actual fastball velocity
    public float  SpinRate     { get; set; } // actual spin RPM

    // Flags
    public bool   HasStatcastData { get; set; } // false = Statcast lookup failed
    public bool   HasBattingStats { get; set; }
    public bool   HasPitchingStats { get; set; }
}

// ── API request/response DTOs ─────────────────────────────────────────
public class PredictRequest
{
    public string Batter      { get; set; } = string.Empty;
    public string Pitcher     { get; set; } = string.Empty;
    public string Park        { get; set; } = "Neutral Park";
    public string Count       { get; set; } = "0-0";
    public float  Temperature { get; set; } = 72f;
    public int    Inning      { get; set; } = 6;
}

public class PredictResponse
{
    public string       Batter           { get; set; } = string.Empty;
    public string       Pitcher          { get; set; } = string.Empty;
    public float        HrProbability    { get; set; }
    public float        HrProbabilityPct { get; set; }
    public string       RiskLevel        { get; set; } = string.Empty;
    public List<string> KeyFactors       { get; set; } = new();
    public bool         PlatoonAdvantage { get; set; }
    // Show user what data we actually used
    public string       BatterDataSource { get; set; } = string.Empty;
    public string       PitcherDataSource { get; set; } = string.Empty;
}

public class ParkProfile
{
    public string Name   { get; set; } = string.Empty;
    public float  Factor { get; set; }
}
