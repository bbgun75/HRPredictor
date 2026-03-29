using Microsoft.AspNetCore.Mvc;
using HRPredictor.Models;
using HRPredictor.Services;

namespace HRPredictor.Controllers;

[ApiController]
[Route("api/[controller]")]
public class PredictController : ControllerBase
{
    private readonly HrModelService _model;
    private readonly MlbApiService  _mlbApi;

    public PredictController(HrModelService model, MlbApiService mlbApi)
    {
        _model  = model;
        _mlbApi = mlbApi;
    }

    // ── POST /api/predict ─────────────────────────────────────────
    // Looks up both players dynamically from MLB API — no hardcoding
    [HttpPost]
    public async Task<ActionResult<PredictResponse>> Predict([FromBody] PredictRequest request)
    {
        if (!_model.IsReady)
            return StatusCode(503, "Model still training — try again in a moment.");

        // Fetch real player profiles from MLB API by name
        var batter  = await _mlbApi.SearchPlayerAsync(request.Batter);
        var pitcher = await _mlbApi.SearchPlayerAsync(request.Pitcher);

        if (batter is null)
            return BadRequest(new { error = $"Player not found: '{request.Batter}'" });
        if (pitcher is null)
            return BadRequest(new { error = $"Player not found: '{request.Pitcher}'" });

        // Validate we have enough data to make a meaningful prediction
        if (!batter.HasBattingStats && !batter.HasStatcastData)
            return BadRequest(new { error = $"{batter.Name} has no available stats yet." });
        if (!pitcher.HasPitchingStats && !pitcher.HasStatcastData)
            return BadRequest(new { error = $"{pitcher.Name} has no available pitching stats yet." });

        try
        {
            var result = _model.Predict(request, batter, pitcher);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // ── GET /api/predict/search?q=Aaron+Judge ────────────────────
    // Search for any player by name — used by the frontend dropdowns
    [HttpGet("search")]
    public async Task<ActionResult> SearchPlayer([FromQuery] string q)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length < 2)
            return BadRequest(new { error = "Search query too short." });

        var profile = await _mlbApi.SearchPlayerAsync(q);
        if (profile is null)
            return NotFound(new { error = $"No player found for '{q}'" });

        return Ok(new
        {
            id         = profile.MlbId,
            name       = profile.Name,
            position   = profile.Position,
            batHand    = profile.BatHand,
            throwHand  = profile.ThrowHand,
            // Real stats — shown so user knows what data we have
            careerHr   = profile.CareerHr,
            careerAvg  = profile.CareerAvg.ToString("F3"),
            careerOps  = profile.CareerOps.ToString("F3"),
            careerEra  = profile.CareerEra > 0 ? profile.CareerEra.ToString("F2") : null,
            careerHrPer9 = profile.CareerHrPer9 > 0 ? profile.CareerHrPer9.ToString("F2") : null,
            avgExitVelo  = profile.AvgExitVelo > 0 ? profile.AvgExitVelo : (float?)null,
            avgLaunchAngle = profile.AvgLaunchAngle != 0 ? profile.AvgLaunchAngle : (float?)null,
            fbVelo       = profile.FbVelo > 0 ? profile.FbVelo : (float?)null,
            spinRate     = profile.SpinRate > 0 ? profile.SpinRate : (float?)null,
            hasStatcast  = profile.HasStatcastData,
            dataSource   = profile.HasStatcastData
                ? "MLB API + Baseball Savant Statcast"
                : profile.HasBattingStats || profile.HasPitchingStats
                    ? "MLB API career stats"
                    : "Limited data"
        });
    }

    // ── GET /api/predict/metrics ──────────────────────────────────
    [HttpGet("metrics")]
    public ActionResult GetMetrics()
    {
        if (!_model.IsReady) return StatusCode(503, "Model not ready.");
        return Ok(new
        {
            auc          = _model.Metrics?.Auc,
            accuracy     = _model.Metrics?.Accuracy,
            f1Score      = _model.Metrics?.F1Score,
            dataSource   = _model.DataSource,
            trainingRows = _model.TrainingRows,
            status       = "ready"
        });
    }

    // ── GET /api/predict/parks ────────────────────────────────────
    [HttpGet("parks")]
    public ActionResult GetParks() =>
        Ok(_model.Parks.Select(p => new { p.Name, p.Factor }));

    // ── GET /api/predict/counts ───────────────────────────────────
    [HttpGet("counts")]
    public ActionResult GetCounts() =>
        Ok(HrModelService.CountFactors.Keys.OrderBy(c => c));
}
