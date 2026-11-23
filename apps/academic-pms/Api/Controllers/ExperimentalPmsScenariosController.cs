using AcademicPms.Application;
using Microsoft.AspNetCore.Mvc;

namespace AcademicPms.Api.Controllers;

[ApiController]
[Route("experimental-scenarios/pms-v1")]
public sealed class ExperimentalPmsScenariosController(
    ExperimentalPmsScenarioService scenarios) : ControllerBase
{
    /// <summary>
    /// Generates the documented deterministic PMS fixture from existing DB
    /// rows. Repeating the request does not create duplicate scenario records.
    /// </summary>
    [HttpPost("initialize")]
    [ProducesResponseType<ExperimentalScenarioResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ExperimentalScenarioResult>> Initialize(
        CancellationToken ct)
    {
        try
        {
            return Ok(await scenarios.InitializeAsync(ct));
        }
        catch (InvalidOperationException ex)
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
