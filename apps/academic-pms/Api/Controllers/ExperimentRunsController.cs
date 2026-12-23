using AcademicPms.Application.Experiments;
using AcademicPms.Infrastructure.Experiments;
using Microsoft.AspNetCore.Mvc;

namespace AcademicPms.Api.Controllers;

[ApiController]
[Route("experiments/runs")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ExperimentRunsController(ExperimentResultsReader reader,
    ILogger<ExperimentRunsController> logger, ExperimentQueryService queries) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> List(CancellationToken ct, [FromQuery] int page = 1, [FromQuery] int limit = 50) =>
        Execute(async () => Ok(await reader.ListAsync(page, limit, ct)));

    [HttpGet("{runKey}/summary")]
    public Task<IActionResult> Summary(string runKey, CancellationToken ct) => Execute(async () => Ok(await queries.SummaryAsync(runKey, ct)));

    [HttpGet("{runKey}/sample")]
    [HttpGet("{runKey}/phases")]
    [HttpGet("{runKey}/operations")]
    [HttpGet("{runKey}/faults")]
    [HttpGet("{runKey}/journalOutcomes")]
    public Task<IActionResult> Collection(string runKey, [FromQuery] ExperimentCollectionQuery query, CancellationToken ct) =>
        Execute(async () => Ok(await queries.PageAsync(runKey, Request.Path.Value!.Split('/').Last(), 0, query, ct)));

    [HttpGet("{runKey}/phases/{phase:int}/mutations")]
    [HttpGet("{runKey}/phases/{phase:int}/expected")]
    public Task<IActionResult> PhaseCollection(string runKey, int phase, [FromQuery] ExperimentCollectionQuery query, CancellationToken ct) =>
        Execute(async () => phase < 1 ? BadRequest() : Ok(await queries.PageAsync(runKey, Request.Path.Value!.Split('/').Last(), phase, query, ct)));

    [HttpGet("{runKey}")]
    public Task<IActionResult> Detail(string runKey, CancellationToken ct) =>
        Execute(async () => Ok(await reader.GetAsync(runKey, ct)));

    [HttpGet("{runKey}/observations")]
    public Task<IActionResult> Observations(string runKey, CancellationToken ct, [FromQuery] long afterLine = 0,
        [FromQuery] int limit = 50, [FromQuery] int? phase = null, [FromQuery] string? destination = null,
        [FromQuery] string? revision = null, [FromQuery] string? projection = null,
        [FromQuery] string? propertyId = null, [FromQuery] string state = "all",
        [FromQuery] bool changesOnly = false, [FromQuery] string? context = null) => Execute(async () =>
            projection is null ? Ok(await reader.ReadLinesAsync(runKey, "observations.jsonl", afterLine, limit, phase, destination, false, revision, ct)) :
            Ok(await reader.ReadObservationsAsync(runKey, new(afterLine, limit, phase, destination, propertyId, state, projection, changesOnly, revision, context), ct)));

    [HttpGet("{runKey}/observations/{line:long}")]
    public Task<IActionResult> ObservationLine(string runKey, long line, CancellationToken ct,
        [FromQuery] string? revision = null, [FromQuery] int? phase = null,
        [FromQuery] string? propertyId = null, [FromQuery] string? destination = null,
        [FromQuery] string state = "all", [FromQuery] int targetAfter = 0,
        [FromQuery] int targetLimit = 50, [FromQuery] bool raw = false) => Execute(async () =>
        Ok(await reader.ReadObservationLineAsync(runKey, line, new(Phase: phase, Destination: destination,
            PropertyId: propertyId, State: state, Revision: revision), targetAfter, targetLimit, raw, ct)));

    [HttpGet("{runKey}/traffic")]
    public Task<IActionResult> Traffic(string runKey, [FromQuery] TrafficQuery query, CancellationToken ct) => Execute(async () =>
        query.Projection is null ? Ok(await reader.ReadLinesAsync(runKey, "traffic.jsonl", query.AfterLine, query.Limit,
            null, query.Destination, query.FaultsOnly, query.Revision, ct)) : Ok(await reader.ReadTrafficAsync(runKey, query, ct)));

    [HttpGet("{runKey}/traffic/requests")]
    public Task<IActionResult> TrafficRequest(string runKey, [FromQuery] string requestId, CancellationToken ct,
        [FromQuery] string? revision = null, [FromQuery] int offset = 0, [FromQuery] int limit = 50) => Execute(async () =>
        Ok(await reader.ReadTrafficRequestAsync(runKey, requestId, revision, offset, limit, ct)));

    [HttpGet("{runKey}/traffic/lines/{line:long}")]
    public Task<IActionResult> TrafficLine(string runKey, long line, [FromQuery] TrafficQuery query, CancellationToken ct) => Execute(async () =>
        Ok(await reader.ReadTrafficLineAsync(runKey, line, query with { Projection = query.Projection ?? "events" }, ct)));

    [HttpGet("{runKey}/files/{fileName}")]
    public Task<IActionResult> Download(string runKey, string fileName) => Execute(() => Task.FromResult<IActionResult>(
        File(reader.OpenEvidence(runKey, fileName), "application/octet-stream", fileName)));

    private async Task<IActionResult> Execute(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch (ExperimentResultsException error) { return Failure(error.Status, error.Code, error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "No se pudieron consultar los resultados experimentales");
            return Failure(503, "experiment_results_unavailable", "Los resultados del laboratorio no están disponibles. Reintentá la consulta.");
        }
        catch (Exception error)
        {
            logger.LogError(error, "Error consultando los resultados experimentales");
            return Failure(500, "experiment_results_error", "No se pudieron consultar los resultados experimentales.");
        }
    }
    private ObjectResult Failure(int status, string code, string title) => new(new ProblemDetails
    { Status = status, Title = title, Extensions = { ["code"] = code } }) { StatusCode = status };
}
