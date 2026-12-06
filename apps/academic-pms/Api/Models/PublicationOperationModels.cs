using System.ComponentModel.DataAnnotations;
using AcademicPms.Domain;

namespace AcademicPms.Api.Models;

public sealed record RequestPublicationOperation(
    [Required]
    [RegularExpression("^(Publish|Close|Open|Remove)$")]
    string Operation,
    bool IfUnrequested = false);

public sealed record CompletePublicationOperation(
    [Required]
    [RegularExpression("^(Succeeded|Failed|OutcomeUnknown)$")]
    string Status,
    [RegularExpression("^(Absent|Published|Closed|Removed)$")]
    string? ObservedState,
    [StringLength(100)]
    string? ExternalPropertyId,
    [StringLength(100)]
    string? ResultCode,
    [StringLength(2000)]
    string? ResultMessage);

public sealed record PublicationOperationResponse(
    Guid OperationId,
    long Sequence,
    string Operation,
    string Status,
    string? ObservedState,
    string? ExternalPropertyId,
    string? ResultCode,
    string? ResultMessage,
    DateTime RequestedAt,
    DateTime? CompletedAt)
{
    public static PublicationOperationResponse From(PublicationOperation operation) => new(
        operation.OperationId,
        operation.Sequence,
        operation.Operation,
        operation.Status,
        operation.ObservedState,
        operation.ExternalPropertyId,
        operation.ResultCode,
        operation.ResultMessage,
        operation.RequestedAt,
        operation.CompletedAt);
}

public sealed record PublicationOperationCompletionResponse(
    PublicationOperationResponse Operation,
    bool IsCurrentOperation);
