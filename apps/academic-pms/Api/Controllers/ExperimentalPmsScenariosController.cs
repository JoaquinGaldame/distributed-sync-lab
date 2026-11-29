using System.ComponentModel.DataAnnotations;
using AcademicPms.Application;
using Microsoft.AspNetCore.Mvc;

namespace AcademicPms.Api.Controllers;

[ApiController]
[Route("experimental-scenarios/pms-v1")]
public sealed class ExperimentalPmsScenariosController(
    ExperimentalPmsScenarioService scenarios) : ControllerBase
{
    [HttpGet("status")]
    public Task<ExperimentalScenarioStatus> GetStatus(CancellationToken ct) => scenarios.GetStatusAsync(ct);

    /// <summary>
    /// Processes pending properties from the imported snapshot in configurable batches.
    /// </summary>
    [HttpPost("initialize")]
    [ProducesResponseType<ExperimentalScenarioResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ExperimentalScenarioResult>> Initialize(
        CancellationToken ct,
        [FromQuery, Range(1, int.MaxValue)] int batchSize = ExperimentalPmsScenarioService.DefaultBatchSize,
        [FromQuery, Range(1, int.MaxValue)] int? maxProperties = null)
    {
        try
        {
            return Ok(await scenarios.InitializeAsync(batchSize, maxProperties, ct));
        }
        catch (ExperimentalScenarioConflictException ex)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "No se pudo inicializar el escenario PMS.",
                Detail = ex.Message
            });
        }
    }
}
