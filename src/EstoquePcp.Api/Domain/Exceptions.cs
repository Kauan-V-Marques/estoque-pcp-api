namespace EstoquePcp.Api.Domain;

/// <summary>Recurso não encontrado (HTTP 404).</summary>
public sealed class NotFoundException(string message) : Exception(message);

/// <summary>Conflito com dado existente, como SKU repetido (HTTP 409).</summary>
public sealed class ConflictException(string message) : Exception(message);

/// <summary>Operação válida no formato, mas proibida pela regra de negócio (HTTP 422).</summary>
public sealed class BusinessRuleException(string message, object? details = null) : Exception(message)
{
    public object? Details { get; } = details;
}

/// <summary>
/// A versão enviada em If-Match não é mais a atual: alguém alterou o recurso depois da leitura (HTTP 412).
/// </summary>
public sealed class PreconditionFailedException(string message, int currentVersion) : Exception(message)
{
    public int CurrentVersion { get; } = currentVersion;
}

/// <summary>Campos inválidos na requisição (HTTP 400).</summary>
public sealed class RequestValidationException(IDictionary<string, string[]> errors)
    : Exception("One or more fields are invalid.")
{
    public IDictionary<string, string[]> Errors { get; } = errors;
}

/// <summary>Acumula erros de validação e lança tudo de uma vez.</summary>
public sealed class Validator
{
    private readonly Dictionary<string, List<string>> _errors = new();

    public Validator Check(bool condition, string field, string message)
    {
        if (!condition)
        {
            if (!_errors.TryGetValue(field, out var messages))
                _errors[field] = messages = [];
            messages.Add(message);
        }
        return this;
    }

    public void ThrowIfInvalid()
    {
        if (_errors.Count > 0)
            throw new RequestValidationException(_errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));
    }
}
