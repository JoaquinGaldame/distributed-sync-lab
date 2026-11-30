using AcademicPms.Api.Models;
using AcademicPms.Api.Validation;
using AcademicPms.Application;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AcademicPms.Api.Controllers;

[ApiController]
[Route("properties/{propertyId}/publications/{channelId:long}/operations")]
public sealed class PublicationOperationsController(
    PublicationOperationService service) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<PublicationOperationResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<PublicationOperationResponse>>> GetAll(
        string propertyId,
        long channelId,
        CancellationToken ct)
    {
        if (!PropertyRequestValidator.ValidId(propertyId) || channelId <= 0)
            return BadRequest("PropertyId o ChannelId inválidos.");

        var operations = await service.GetAsync(propertyId, channelId, ct);
        if (operations is null)
            return NotFound("La propiedad o el canal no existen.");

        return Ok(operations.Select(PublicationOperationResponse.From));
    }

    [HttpPost]
    [ProducesResponseType<PublicationOperationResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PublicationOperationResponse>> Request(
        string propertyId,
        long channelId,
        [FromBody] RequestPublicationOperation request,
        CancellationToken ct)
    {
        if (!PropertyRequestValidator.ValidId(propertyId) || channelId <= 0)
            return BadRequest("PropertyId o ChannelId inválidos.");

        if (request.IfUnrequested && request.Operation != "Publish")
            return BadRequest("IfUnrequested solo corresponde a Publish.");

        var result = await service.RequestAsync(propertyId, channelId, request.Operation, ct, request.IfUnrequested);
        if (result is null)
            return NotFound("La propiedad o el canal no existen.");

        var response = PublicationOperationResponse.From(result.Operation);
        return AcceptedAtAction(
            nameof(GetAll),
            new { propertyId, channelId },
            response);
    }

    [HttpPut("{operationId:guid}/result")]
    [ProducesResponseType<PublicationOperationCompletionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PublicationOperationCompletionResponse>> Complete(
        string propertyId,
        long channelId,
        Guid operationId,
        [FromBody] CompletePublicationOperation request,
        CancellationToken ct)
    {
        if (!PropertyRequestValidator.ValidId(propertyId) || channelId <= 0)
            return BadRequest("PropertyId o ChannelId inválidos.");

        var externalPropertyId = request.ExternalPropertyId?.Trim();
        if (request.ExternalPropertyId is not null && string.IsNullOrWhiteSpace(externalPropertyId))
            return BadRequest("ExternalPropertyId no puede estar vacío.");

        try
        {
            var result = await service.CompleteAsync(
                propertyId,
                channelId,
                operationId,
                request.Status,
                request.ObservedState,
                externalPropertyId,
                request.ResultCode,
                request.ResultMessage,
                ct);

            if (result is null)
                return NotFound("La operación no existe.");

            return Ok(new PublicationOperationCompletionResponse(
                PublicationOperationResponse.From(result.Operation),
                result.IsCurrentOperation));
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "La operación ya fue completada o su resultado no coincide con el comando.",
                Detail = ex.Message
            });
        }
        catch (DbUpdateException)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "El identificador externo ya está asociado a otra publicación."
            });
        }
    }
}
