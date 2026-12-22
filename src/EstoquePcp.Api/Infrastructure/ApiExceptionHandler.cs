using EstoquePcp.Api.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace EstoquePcp.Api.Infrastructure;

/// <summary>Converte as exceções de domínio em respostas ProblemDetails (RFC 9457).</summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        ProblemDetails? problem = exception switch
        {
            RequestValidationException e => new HttpValidationProblemDetails(e.Errors)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Invalid request"
            },
            NotFoundException e => new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "Not found",
                Detail = e.Message
            },
            ConflictException e => new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Conflict",
                Detail = e.Message
            },
            BusinessRuleException e => BusinessRuleProblem(e),
            PreconditionFailedException e => new ProblemDetails
            {
                Status = StatusCodes.Status412PreconditionFailed,
                Title = "Precondition failed",
                Detail = e.Message,
                Extensions = { ["currentVersion"] = e.CurrentVersion }
            },
            // JSON malformado ou parâmetro que não converte (quando o binding lança, como em Development)
            BadHttpRequestException e => new ProblemDetails
            {
                Status = e.StatusCode,
                Title = "Invalid request",
                Detail = e.Message
            },
            _ => null
        };

        if (problem is null)
            return false; // erro inesperado: o handler padrão responde 500

        context.Response.StatusCode = problem.Status!.Value;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = problem,
            Exception = exception
        });
    }

    private static ProblemDetails BusinessRuleProblem(BusinessRuleException exception)
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status422UnprocessableEntity,
            Title = "Business rule violated",
            Detail = exception.Message
        };
        if (exception.Details is not null)
            problem.Extensions["details"] = exception.Details;
        return problem;
    }
}
