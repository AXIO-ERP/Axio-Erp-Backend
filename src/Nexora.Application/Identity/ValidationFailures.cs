using FluentValidation;
using FluentValidation.Results;

using Nexora.Application.Identity.Abstractions;

namespace Nexora.Application.Identity;

internal static class ValidationFailures
{
    /// <summary>Turns Identity's field errors into the same 400 + details response a FluentValidation failure produces.</summary>
    public static ValidationException From(IEnumerable<FieldError> errors) =>
        new(errors.Select(e => new ValidationFailure(e.Field, e.Message)));

    public static ValidationException Single(string field, string message) =>
        new([new ValidationFailure(field, message)]);
}