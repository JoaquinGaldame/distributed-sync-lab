using System.ComponentModel.DataAnnotations;
using AcademicPms.Api.Mappers;
using AcademicPms.Api.Models;
using AcademicPms.Api.Validation;
using AcademicPms.Application;
using AcademicPms.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AcademicPms.Api.Controllers;

[ApiController]
[Route("properties")]
public sealed class PropertiesController( PropertyService service, PmsDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ReadPageResponse<PropertyListItem>> List(
        CancellationToken ct,
        [FromQuery, StringLength(255)] string? search = null,
        [FromQuery, StringLength(50)] string? after = null,
        [FromQuery, Range(1, ReadPage.MaxLimit)] int limit = ReadPage.DefaultLimit)
    {
        var query = db.Properties.AsNoTracking();
        if (search is not null)
        {
            var escaped = search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            var pattern = $"%{escaped}%";
            query = query.Where(x => x.Id == search || EF.Functions.ILike(x.Name, pattern, "\\"));
        }

        if (after is not null)
            query = query.Where(x => string.Compare(x.Id, after) > 0);

        return await ReadPage.ReadAsync(query.OrderBy(x => x.Id)
            .Select(x => new PropertyListItem(x.Id, x.Name, x.Neighbourhood, x.RoomType)),
            limit, x => x.Id, ct);
    }

    [HttpPost]
    public async Task<ActionResult<PropertyResponse>> Create([FromBody] PropertyInput input, CancellationToken ct)
    {
        if (!PropertyRequestValidator.ValidId(input.Id)
            || !PropertyRequestValidator.ValidSourceListingId(
                input.SourceListingId))
        {
            return BadRequest("Id o sourceListingId inválidos.");
        }

        var state = PropertyMapper.ToState(input);

        if (!PropertyRequestValidator.ValidState(state))
            return BadRequest("Estado de propiedad inválido.");

        var property = await service.CreateAsync(
            input.Id,
            input.SourceListingId,
            state,
            ct);

        if (property is null)
            return Conflict("La propiedad ya existe.");

        return CreatedAtAction(
            nameof(GetById),
            new { id = property.Id },
            PropertyMapper.ToResponse(property));
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<PropertyResponse>> GetById(string id, CancellationToken ct)
    {
        var property = await db.Properties
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (property is null)
            return NotFound();

        return Ok(PropertyMapper.ToResponse(property));
    }

    [HttpPut("{id}")]
    public async Task<ActionResult<PropertyResponse>> Update(string id, [FromBody] PropertyUpdate input, CancellationToken ct)
    {
        var state = PropertyMapper.ToState(input);

        if (!PropertyRequestValidator.ValidState(state))
            return BadRequest("Estado de propiedad inválido.");

        try
        {
            var property = await service.UpdateAsync(id, state, ct);

            if (property is null)
                return NotFound();

            return Ok(PropertyMapper.ToResponse(property));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(
                "La propiedad cambió durante la actualización.");
        }
    }
}
